namespace AssemblyDesk;

public interface IMenuDriver
{
    /// <summary>Seconds on a clock that never runs backwards.</summary>
    double Now { get; }
    /// <summary>One look at the game. The result may be a menu that isn't recognized or has no readable counters.</summary>
    Menu? Inspect();
    void VerifyRecipient(Pt point);
    void Click(Pt point);
    /// <summary>Rapid clicks on one spot. Calls <paramref name="sent"/> after every click that was posted.</summary>
    void Burst(Pt point, int count, double gap, Action sent);
    void Scroll(int lines, Pt point);
    /// <summary>Where the factory's Build button is right now. Much quicker than reading the menu.</summary>
    BuildPlace? Place(Menu menu) => null;
    void Wait(double seconds);
    /// <summary>Read the same look in other ways, until the counters are acceptable.</summary>
    Storage? Reread(Menu menu, Func<Storage, bool> accept) => null;
    /// <summary>True if other ways of reading the same look give the same counters.</summary>
    bool Agree(Menu menu, Storage storage) => false;
}

/// <summary>The app's own count of the game's queue, for when the screen can't be read.
/// It starts from the last counters we trusted and drops each item once its recorded build
/// time has passed. It runs a little slow on purpose, so it never promises a free slot that isn't there.</summary>
public sealed class Tally
{
    public const double Slack = 1.1;
    private readonly int lines;
    /// <summary>When each queued item should be finished.</summary>
    private readonly List<double> ends = [];

    public Tally(IEnumerable<double> queue, double now, int lines)
    {
        this.lines = lines;
        foreach (var seconds in queue) Add(seconds, now);
    }

    /// <summary>The lines share the queue. The last items to finish are the last on
    /// each line, so a new item starts when the earliest of them is done.</summary>
    public void Add(double seconds, double now)
    {
        ends.RemoveAll(e => e <= now);
        var start = ends.Count < lines ? now : ends.OrderDescending().ElementAt(lines - 1);
        ends.Add(start + seconds * Slack);
    }

    public int Pending(double now) => ends.Count(e => e > now);
    /// <summary>When everything in the queue should be finished.</summary>
    public double Finish => ends.Count == 0 ? 0 : ends.Max();
}

/// <param name="factory">The building this run is for. Null for the old Rocket Works menu.</param>
public sealed class Assembly(IMenuDriver driver, Factory? factory = null)
{
    public static int Capacity => Places.Limit;
    /// <summary>Most clicks between two counter checks.</summary>
    public const int BurstLimit = 31;
    /// <summary>Refill once the queue drains to this level, well before the two lines go idle.</summary>
    public const int RefillLevel = 21;
    /// <summary>On our own count, give the screen longer to come back before refilling.</summary>
    public const int OwnRefillLevel = 8;
    /// <summary>Two builds can finish during any check, so this many free slots still count as full.</summary>
    public const int NearlyFull = 2;
    /// <summary>How long to keep looking once our own count says that everything is built.</summary>
    public const double Patience = 600;
    /// <summary>How long the game may take to show a first click.</summary>
    public const double ReceiptTime = 60;
    /// <summary>Clicks can arrive late when the game lags. Missing ones only count as skipped after this
    /// long, or sooner if the queue is about to run dry. Until then, waiting costs nothing.</summary>
    public const double LateBusy = 30, LateDry = 15;
    /// <summary>How long to look for a button that went missing during a run.</summary>
    public const double SearchTime = 300;
    /// <summary>How long the queue may contradict itself before the game counts as disconnected.</summary>
    public const double FrozenTime = 120;
    /// <summary>Assumed for items whose build time we don't know.</summary>
    public static readonly double Slowest = Catalog.Items.Max(i => i.Seconds);
    /// <summary>Our own count uses the longer times from before the upgrades, so it never expects a free place too early.</summary>
    private static double Time(Ammo item) => item.Seconds > 0 ? item.Seconds : Slowest;

    /// <summary>Ammo that both factories make has the Munitions Factory's places next to the others. Top it up
    /// once this many are free, because that line would run dry long before the whole queue does.</summary>
    public const int TopUp = 10;
    /// <summary>With both kinds of ammo in one order, see to the other kind after this many builds, or after this time.</summary>
    public const int TurnBuilds = 8;
    public const double TurnSeconds = 30;
    /// <summary>The menu has to show an empty queue for this long before it overrules our own count.</summary>
    public const double EmptyTime = 5;
    /// <summary>At this few items the queue may run dry. Its bar then goes away and the Build button moves.</summary>
    public const int NearlyEmpty = 2;
    /// <summary>How long to wait for the Build button to go up. It takes about a quarter of a second.</summary>
    public const double RiseTime = 1.5;

    private readonly int lines = factory?.Lines ?? 2;
    private readonly string place = factory?.Title ?? "Rocket Works";
    /// <summary>Prices seen on the factory's cards, by item id. Only for showing them in the planner.</summary>
    public Dictionary<string, int> Prices { get; } = [];

    public IRunObserver? Observer { get; set; }
    public Action<string, int> Report { get; set; } = (_, _) => { };
    public int Confirmed { get; private set; }
    public Dictionary<string, string> Remaining { get; private set; } = [];
    /// <summary>Clicks sent that the counters haven't confirmed yet. They are always for one type.</summary>
    public Ammo? Unverified { get; private set; }
    public int UnverifiedCount { get; private set; }
    public Ammo? ExtraItem { get; private set; }
    private string stage = "Reading the menu";
    public string Stage
    {
        get => stage;
        private set
        {
            if (stage == value) return;
            stage = value;
            Observer?.Note(NoteKind.Stage, value);
        }
    }
    /// <summary>Estimated time until the queue and everything still unsent is built.</summary>
    public double? SecondsLeft { get; private set; }

    /// <summary>The newest items sent, oldest first.</summary>
    private readonly List<Ammo> queued = [];
    /// <summary>The latest counters that account for every click.</summary>
    private Storage? last;
    /// <summary>False until the counters we count from are proven. Either every way of reading them agrees,
    /// or a build moves an item from pending to stored without changing the total. That takes two
    /// different numbers, so both were read correctly.</summary>
    private bool firm;
    /// <summary>The counters have been proven at least once. Before that, any reading may correct them.</summary>
    private bool anchored;
    /// <summary>The last two readings were the same.</summary>
    private bool steady;
    /// <summary>Evidence that the game skipped clicks. See Settle.</summary>
    private Proof proof = new();
    private Tally tally = new([], 0, factory?.Lines ?? 2);
    private double trustedAt;
    /// <summary>The shortest queue seen since the last clicks were confirmed, and since when.</summary>
    private int fewest = int.MaxValue;
    private double changedAt;
    /// <summary>When the newest click was sent.</summary>
    private double sentAt;
    /// <summary>Readings in a row that don't fit our clicks.</summary>
    private readonly List<Storage> odd = [];
    private double oddSince;
    private double? blindSince;
    private bool blindNoted;
    private string? problem;
    /// <summary>Since when the queue has contradicted itself. Only counters that fit our clicks clear it.</summary>
    private double? frozenSince;
    /// <summary>Looks in a row that showed Roblox's Disconnected message.</summary>
    private int lostLooks;
    /// <summary>The newest clicks went to the Build button's place above a queue. When the queue runs
    /// dry at that moment the button drops, and the clicks hit nothing.</summary>
    private bool clickedAbove;
    /// <summary>Times in a row that this happened.</summary>
    private int misses;
    /// <summary>The menu has said QUEUE FULL since the newest clicks, so the game may have refused them.</summary>
    private bool sawFull;
    /// <summary>Items per press of the newest clicks.</summary>
    private int lastUnits = 1;
    /// <summary>The newest clicks were made without knowing exactly how many places were free for that ammo.</summary>
    private bool roomUnknown;
    /// <summary>Since when the menu shows an empty queue next to an unreadable storage number.</summary>
    private double? emptySince;
    /// <summary>That has lasted long enough to believe it.</summary>
    private bool provenEmpty;

    // MARK: Counting

    private sealed class Proof
    {
        /// <summary>The total being watched, how much was stored when it appeared, and since when.</summary>
        public int Total, Stored;
        public double Since;
        /// <summary>A build has finished without changing the total.</summary>
        public bool Built;
        /// <summary>An earlier total had already held through a build, so a new one needs proof too.</summary>
        public bool Doubtful;
        /// <summary>Looks in a row at this total. Starts again when a build finishes.</summary>
        public int Still;
        /// <summary>The first look at the counters since the clicks.</summary>
        public double? Began;
    }

    /// <summary>Menu is null if it wasn't recognized. Storage holds the screen's counters, or null if they
    /// were unreadable or didn't fit our clicks. Pending is the screen's count if we have it, otherwise our own.</summary>
    private sealed record View(Menu? Menu, Storage? Storage, int Pending);

    /// <summary>A completed build moves one item from pending to stored, so only our own
    /// clicks may raise the total. Anything else is a misread or a real change.</summary>
    private bool Fits(Storage current)
    {
        if (last is not { } old || !anchored && UnverifiedCount == 0) return true;
        // Items taken out of storage look like skipped clicks once new ones have replaced them.
        // The same total with fewer stored was seen before that.
        var taken = odd.Any(o => o.Total == current.Total && o.Stored < old.Stored);
        var more = current.Total - old.Total;
        return !taken && current.Stored >= old.Stored && more >= 0 && more <= UnverifiedCount;
    }

    private bool Agreed(Menu? menu, Storage storage) => menu != null && driver.Agree(menu, storage);

    private View Look()
    {
        var picture = driver.Inspect();
        var menu = picture is { Recognized: true } ? picture : null;
        if (menu != null && menu.Factory?.Factory != factory)
            throw new Halt(factory == null || menu.Factory is not { } open ? $"The game shows a different menu. Open {place}."
                : $"{open.Factory} is open, but the app is set to {factory}. Change the setting at the top of the app, or open the other building.", Cause.Menu);
        var reading = picture?.Reading ?? new Reading();
        var now = driver.Now;
        if (menu?.Factory is { Full: true }) sawFull = true;
        if (last != null && menu is { Factory.Idle: true, Storage: null }) emptySince ??= now; else emptySince = null;
        // The Build button in its low place proves that nothing is queued. Without this, one number
        // that can't be read stays on screen until our own, slower count has run out.
        provenEmpty = now - emptySince >= EmptyTime && now - sentAt >= LateDry;
        if (provenEmpty) tally = new Tally([], now, lines);
        var own = tally.Pending(now);
        var current = menu?.Storage;
        if (factory == null && menu != null && (current is not { } first || !Fits(first)) && driver.Reread(menu, Fits) is { } second)
        {
            // Another way of reading made out numbers that do fit, so the first was a misread digit.
            current = second;
            reading = reading with { Storage = second };
        }
        problem = reading.Problem;
        var trusted = current is { } read && Fits(read);
        Observer?.Look(picture, reading, last == null ? null : own, trusted);

        // One look may be a misread. Nothing is clicked in the meantime.
        lostLooks = reading.Lost ? lostLooks + 1 : 0;
        if (lostLooks >= 2) throw Disconnected();
        if (trusted) frozenSince = null;
        else if (reading.Frozen)
        {
            frozenSince ??= now;
            if (now - frozenSince >= FrozenTime) throw Disconnected();
        }

        if (trusted && current is { } good)
        {
            if (blindNoted && blindSince is { } dark)
                Observer?.Note(NoteKind.Regained, $"The numbers are back after {now - dark:0} s. The app counted {own}, the screen shows {good.Pending}.");
            (blindSince, blindNoted) = (null, false);
            odd.Clear();
            trustedAt = now;
            if (UnverifiedCount == 0)
            {
                if (!firm)
                {
                    // The factory can show the two numbers a moment apart, so one look is never enough there.
                    var held = last?.Total == good.Total;
                    firm = held && last != good || (held || factory == null) && Agreed(menu, good);
                }
                if (firm) anchored = true;
                Adopt(good);
            }
            return new View(menu, good, good.Pending);
        }
        if (last is { } old)
        {
            blindSince ??= now;
            if (!blindNoted && now - blindSince >= 3)
            {
                blindNoted = true;
                Observer?.Note(NoteKind.OwnCount, $"The numbers can’t be used, so the app is keeping count: {own} in the queue.");
            }
            if (current is { } strange)
            {
                if (odd.Count == 0) oddSince = now;
                if (!odd.Contains(strange))
                {
                    odd.Add(strange);
                    Observer?.Note(NoteKind.Doubted, $"Read {strange.Stored} stored and {strange.Pending} queued, but expected at most {old.Total + UnverifiedCount} in all.");
                }
                // A misread goes away with the next build. A real change stays, and every
                // way of reading agrees on it. Nothing is clicked while we wait.
                var lasted = now - oddSince;
                if ((odd.Count >= 3 && lasted >= 5 || lasted >= ReceiptTime) && Agreed(menu, strange)
                    || now > Math.Max(tally.Finish, oddSince) + Patience)
                    throw new Halt("Storage changed unexpectedly. Check the game before continuing.", Cause.Storage);
            }
        }
        return new View(menu, null, own);
    }

    /// <summary>Restart our own count from counters that account for every click.</summary>
    private void Adopt(Storage current)
    {
        var now = driver.Now;
        if (current.Pending < fewest) (fewest, changedAt) = (current.Pending, now);
        steady = last == current;
        last = current;
        var ours = queued.TakeLast(current.Pending).Select(Time).ToList();
        tally = new Tally(Enumerable.Repeat(Slowest, current.Pending - ours.Count).Concat(ours), now, lines);
    }

    /// <summary>The game's own numbers stay behind, so the last ones are what the user can compare with.</summary>
    private Halt Disconnected()
    {
        var text = "Roblox lost its connection to the game server. Rejoin the game and compare storage before you order more.";
        if (last is { } old) text += $" The last count was {old.Stored:N0} stored and {old.Pending} in the queue. Items still in the queue may be lost.";
        return new Halt(text, Cause.Connection);
    }

    private Halt Unusable(bool sawMenu)
    {
        if (problem != null) return new Halt(problem, Cause.Capture);
        if (frozenSince != null) return Disconnected();
        return sawMenu ? new Halt($"Found {place} but couldn’t read the storage number and the queue. Keep both visible.", Cause.Counters)
            : new Halt($"Couldn’t find {place}. Enlarge Roblox and keep the whole menu visible, including its bottom edge.", Cause.Menu);
    }

    /// <summary>The first look. Our own count needs one good reading to start from. An
    /// unreadable number may clear up with the next build. A missing menu won't.</summary>
    private Menu Open()
    {
        var began = driver.Now;
        var sawMenu = false;
        for (var tries = 1; ; tries++)
        {
            var view = Look();
            if (view is { Menu: { } menu, Storage: not null }) return menu;
            if (view.Menu != null) sawMenu = true;
            if (tries >= 5 && !(sawMenu && driver.Now - began < ReceiptTime)) throw Unusable(sawMenu);
            driver.Wait(0.3);
        }
    }

    /// <summary>The menu, whether or not its counters are readable right now.</summary>
    private Menu CurrentMenu()
    {
        if (last == null) return Open();
        while (true)
        {
            var view = Look();
            if (view.Menu != null) return view.Menu;
            Hold(view);
        }
    }

    /// <summary>Pause before the next look. The lines keep building without us, so only
    /// give up if the queue stops moving, or if the screen is still unusable
    /// after our own count has run out.</summary>
    private void Hold(View view, bool allSent = false)
    {
        if (view.Storage != null)
        {
            if (driver.Now - changedAt >= Patience) throw new Halt("No queue space opened. Check assembly progress.", Cause.Stalled);
        }
        else if (driver.Now > Math.Max(tally.Finish, trustedAt) + (allSent ? ReceiptTime : Patience))
        {
            var why = Unusable(view.Menu != null);
            if (!allSent || frozenSince != null) throw why;
            throw new Halt($"Every click was sent, but the last {UnverifiedCount} couldn’t be confirmed on screen. Compare storage in the game before ordering more.", why.Cause);
        }
        driver.Wait(0.8);
    }

    /// <summary>Wait for the counters to account for the clicks we sent, and return how
    /// many the game skipped. Skipped clicks are only believed once a build has
    /// finished and the total still hasn't moved. Until then the game may be
    /// stalled with clicks on their way, or one digit may be misread. Returns null
    /// if the counters can't be read, which leaves the clicks on our own count.
    /// <paramref name="next"/> is a look the caller already had.</summary>
    private int? Settle(View? next = null)
    {
        if (last is not { } start || Unverified is not { } item) return 0;
        var unread = 0;
        while (true)
        {
            var view = next ?? Look();
            next = null;
            var now = driver.Now;
            var began = proof.Began ?? now;
            if (now > Math.Max(tally.Finish, began) + Patience)
                throw new Halt("The storage number doesn’t account for every click. Check the game before continuing.", Cause.Storage);
            // Accepted clicks never go away, so a total that falls after a build has
            // confirmed it was misread.
            if (view.Storage is not { } current || proof.Built && current.Total < proof.Total && !Agreed(view.Menu, current))
            {
                if (++unread >= 6) return null;
                driver.Wait(0.16);
                continue;
            }
            unread = 0;
            if (proof.Began == null || proof.Total != current.Total)
                proof = new Proof { Total = current.Total, Stored = current.Stored, Since = now, Doubtful = proof.Doubtful || proof.Built, Began = began };
            else if (!proof.Built && proof.Stored != current.Stored)
                (proof.Built, proof.Still) = (true, 0);
            else
                proof.Still++;
            var accepted = current.Total - start.Total;
            bool Proven()
            {
                var wait = current.Pending > OwnRefillLevel ? LateBusy : LateDry;
                if (proof.Still < 10 || now - proof.Since < wait) return false;
                var builds = current.Stored - proof.Stored;
                // An empty queue has no more builds to show.
                var idle = current.Pending == 0;
                if (builds <= 0 && !idle) return false;
                if (Agreed(view.Menu, current)) return true;
                // A misread digit can look like skipped clicks until it changes. If we didn't
                // see the clicks arrive, that may be the tens digit, which takes ten builds.
                var late = began - sentAt > 5;
                return builds >= (late ? 11 : 3) || idle && (proof.Built || !late);
            }
            var settled = factory == null || proof.Built || proof.Still > 0;
            var missed = accepted == 0 && (sawFull && misses < 20 || roomUnknown && misses < 6 || clickedAbove && view.Menu is { Factory.Idle: true } && misses < 3);
            // One press of x5 adds as many as fit. If only some went in, the press has arrived and the
            // rest was turned down. The button usually says full then. If not, look a little longer.
            var cut = accepted is > 0 and < 5 && UnverifiedCount == 5 && lastUnits == 5 && roomUnknown && !proof.Doubtful
                && proof.Still >= (sawFull ? 3 : 6) && now - proof.Since >= (sawFull ? 1 : 4) && Agreed(view.Menu, current);
            if (accepted == UnverifiedCount && !proof.Doubtful && settled || cut || (accepted > 0 || missed) && Proven())
            {
                var skipped = UnverifiedCount - accepted;
                misses = accepted == 0 ? misses + 1 : 0;
                if (accepted > 0) Observer?.Note(NoteKind.Accepted, $"The game took {accepted} of {UnverifiedCount} × {item.Name}.", accepted);
                Confirmed += accepted;
                queued.RemoveRange(queued.Count - skipped, skipped);
                Unverified = null;
                UnverifiedCount = 0;
                proof = new Proof();
                // The next clicks are counted from here, so this has to be proven anew.
                firm = Agreed(view.Menu, current);
                fewest = int.MaxValue;
                Adopt(current);
                return skipped;
            }
            if (proof.Still == 10)
            {
                var missing = UnverifiedCount - accepted;
                Report((missing == 0 ? "The game seems to have counted every click now." : $"The game hasn’t counted {missing} {(missing == 1 ? "click" : "clicks")} yet.")
                    + " Waiting to be sure before sending more.", Confirmed);
            }
            // After a blackout, look ten times first. That may prove which clicks were skipped.
            if (now - proof.Since >= ReceiptTime && proof.Still >= 10)
            {
                if (accepted <= 0 && !((sawFull || roomUnknown && misses < 6) && current.Pending > 0)) throw new Halt("The game did not confirm the click. Check your queue and game cash.", Cause.Receipt);
                // An idle queue won't show anything new.
                if (current.Pending <= 0) throw new Halt("The storage number doesn’t account for every click. Check the game before continuing.", Cause.Storage);
            }
            driver.Wait(0.16);
        }
    }

    // MARK: Finding buttons

    public string Check()
    {
        var menu = Open();
        var stock = last!.Value;
        if (factory != null) return CheckFactory(factory, menu, stock);
        if (menu.ExtraItem is { } extra && menu.Button(extra) is { } p && CurrentMenu().ExtraItem == extra)
        {
            driver.VerifyRecipient(p);
            ExtraItem = extra;
            return $"Found {extra.Name} at ${extra.Price:N0}. Check the name and price before adding it. Keep that button visible at Start. No clicks sent.";
        }
        var visible = new List<string>();
        foreach (var item in Catalog.Items)
        {
            if (menu.Button(item) is not { } spot) continue;
            driver.VerifyRecipient(spot);
            visible.Add(item.Name);
        }
        var names = visible.Count == 0 ? "Scroll until an entire Assemble label and price are visible."
            : $"Detected {string.Join(", ", visible)}.";
        return $"Menu found. {stock.Pending} of {Capacity} queued, {stock.Stored} stored. {names} No clicks sent.";
    }

    /// <summary>Reads the prices on the cards twice and keeps those that stay the same.</summary>
    private string CheckFactory(Factory factory, Menu menu, Storage stock)
    {
        driver.Wait(0.2);
        var again = CurrentMenu().Factory!;
        foreach (var item in factory.Items)
            if (menu.Factory!.Card(item.Name)?.Price is { } price && price == again.Card(item.Name)?.Price && price <= FactoryCatalog.Limit(item) * 2 && price * 4L >= item.Price)
                Prices[item.Id] = price;
        if (again.Build is { } build) driver.VerifyRecipient(build);
        var chosen = again is { Selected: { } name, Price: { } cost } ? $"{name} is selected at ${cost:N0}." : "Couldn’t read the Build button, so keep the right side of the menu visible.";
        return $"{factory} found. {stock.Pending} of {Capacity} queued, {stock.Stored:N0} stored. {chosen} No clicks sent.";
    }

    /// <summary>Bring the item's card into view and select it. Only the name on the right side proves the selection.</summary>
    private Menu Choose(Ammo item, Factory factory, Menu menu)
    {
        bool Ready(Menu seen)
        {
            // One look may misread a digit.
            if (seen.OtherPrice(item) is { } price && CurrentMenu().OtherPrice(item) == price)
                throw new Halt($"{item.Name} shows ${price:N0} in the game. That is more than its limit of ${FactoryCatalog.Limit(item):N0}, so it wasn’t clicked.", Cause.Button);
            return seen.Button(item) != null;
        }
        if (factory.Items.All(i => i.Id != item.Id)) throw new Halt($"{factory} doesn’t make {item.Name}.", Cause.Button);
        if (Ready(menu)) return menu;
        var down = false;
        int lines = 3, still = 0, clicked = 0;
        for (var n = 0; n < 120; n++)
        {
            if (menu.Factory?.Selected == item.Name)
            {
                // Without room for this item the game shows no price. It gets its turn later.
                if (menu.Factory.Full) return menu;
                // Selected, but the price or the button wasn't readable in this look.
                driver.Wait(0.3);
                menu = CurrentMenu();
                if (Ready(menu)) return menu;
                if (++still >= 12) break;
                continue;
            }
            if (menu.Factory?.Card(item.Name) is { } card)
            {
                if (clicked >= 4) throw new Halt($"The right side of the menu didn’t switch to {item.Name}. Nothing was ordered.", Cause.Button);
                // Use the spot from a second look, in case the list is still gliding.
                driver.Wait(0.15);
                menu = CurrentMenu();
                if (menu.Factory?.Card(item.Name) is not { } again || Math.Abs(again.Center.Y - card.Center.Y) >= 0.003) continue;
                Stage = $"Selecting {item.Name}";
                driver.VerifyRecipient(again.Center);
                driver.Click(again.Center);
                clicked++;
                driver.Wait(0.3);
                menu = CurrentMenu();
                if (Ready(menu)) return menu;
                continue;
            }
            if (!down && menu.Factory is { AtTop: true }) (down, still, lines) = (true, 0, 2);
            if (down && menu.Factory is { AtBottom: true }) break;
            Stage = $"Scrolling to {item.Name}";
            var before = menu;
            driver.Scroll(down ? -lines : lines * 3, menu.Factory?.Scroll ?? menu.ScrollPoint);
            driver.Wait(0.3);
            menu = CurrentMenu();
            // Mice scroll by different amounts, so adjust to what this step did.
            var moves = (menu.Factory?.Cards ?? []).Select(c => before.Factory?.Card(c.Name) is { } old ? Math.Abs(old.Center.Y - c.Center.Y) / menu.Area.H : (double?)null).OfType<double>().ToList();
            double? moved = moves.Count > 0 ? moves.Max() : null;
            still = moved < 0.004 ? still + 1 : 0;
            if (still >= 3)
            {
                if (down) break;
                (down, still, lines) = (true, 0, 2);
            }
            else if (down)
            {
                // No card in common means the step may have been too long to see everything.
                if (moved is null or > 0.4) lines = Math.Max(1, lines / 2);
                else if (moved < 0.15) lines = Math.Min(lines * 2, 24);
            }
        }
        throw new Halt($"Couldn’t find {item.Name} in {factory}. Scroll to it, select it, and start again.", Cause.Button);
    }

    private Menu Navigate(Ammo item, Menu menu)
    {
        if (factory != null) return Choose(item, factory, menu);
        if (menu.Button(item) != null) return menu;
        if (item.VisibleOnly) throw new Halt($"Show the full Assemble button for {item.Name} before starting.", Cause.Button);

        Menu Select(Pt? point)
        {
            Stage = $"Selecting {item.Group}";
            driver.Click(point ?? throw new Halt($"Couldn’t identify the {item.Group} tab. Open it manually to continue.", Cause.Button));
            driver.Wait(0.32);
            return CurrentMenu();
        }
        Menu Scroll(int lines, Menu current)
        {
            Stage = $"Scrolling to {item.Name}";
            driver.Scroll(lines, current.ScrollPoint);
            driver.Wait(0.23);
            return CurrentMenu();
        }

        if (item.Group == "Defense" || menu.Category(item) == null) menu = Select(menu.Division(item));
        if (item.Group != "Defense") menu = Select(menu.Category(item));
        for (var i = 0; i < 24; i++)
        {
            if (menu.Button(item) != null) return menu;
            if (menu.AtTop) break;
            menu = Scroll(8, menu);
        }
        if (!menu.AtTop) throw new Halt($"Couldn’t find the start of {item.Group}. Bring {item.Name} into view and restart.", Cause.Button);
        if (item.Group == "Ballistic") menu = Select(menu.Standard);

        var previous = "";
        var still = 0;
        int? otherPrice = null;
        for (var i = 0; i < 96; i++)
        {
            if (menu.Button(item) != null) return menu;
            otherPrice = menu.OtherPrice(item) ?? otherPrice;
            var content = string.Join("|", menu.Labels.Where(l => l.Box.MidY is >= 460 and <= 955)
                .Select(l => $"{l.Key}@{Math.Round(l.Box.MidY / 8)}").Order(StringComparer.Ordinal));
            still = content == previous ? still + 1 : 0;
            if (still >= 3) break;
            previous = content;
            menu = Scroll(-1, menu);
        }
        if (otherPrice is { } other)
            throw new Halt($"{item.Name} shows ${other:N0} in the game instead of ${item.Price:N0}, so it wasn’t clicked. Try again when the normal price or a sale price is back.", Cause.Button);
        throw new Halt($"Can’t find {item.Name} at the recorded price. Put its Assemble button in view and verify the price.", Cause.Button);
    }

    /// <summary>Find the button. Once the run is under way, keep trying for a while,
    /// because something may be covering it.</summary>
    private Pt? Find(Ammo item, Menu menu)
    {
        var until = driver.Now + (Confirmed > 0 ? SearchTime : 0);
        while (true)
        {
            try { return Navigate(item, menu).Button(item); }
            catch (Halt halt) when (halt.Cause == Cause.Button && driver.Now < until) { }
            driver.Wait(5);
            menu = CurrentMenu();
        }
    }

    // MARK: Ordering

    /// <summary>One line of the order. Shared if both factories make it.</summary>
    private sealed class Job(Request request, bool shared)
    {
        public readonly Ammo Item = request.Item;
        public readonly int Count = request.Count;
        public readonly bool Shared = shared;
        public int Left = request.Count;
        /// <summary>A click has been confirmed on screen.</summary>
        public bool Tested;
        /// <summary>The game refused five at once, so try one.</summary>
        public bool Single;
        /// <summary>The game took fewer than we thought it had room for, so go five at a time.</summary>
        public bool Step;
    }

    /// <summary>The game builds in order, so our newest requests are the ones pending.
    /// Items queued before this run have unknown types. Use the current type's time.</summary>
    private void UpdateEstimate(int pending, Ammo item, List<Job> jobs)
    {
        var ours = queued.TakeLast(pending).ToList();
        var unsent = jobs.Where(j => j.Left > 0).Select(j => new Request(j.Item, j.Left)).ToList();
        var left = BuildTime.Estimate(unsent, factory, [.. Enumerable.Repeat(item, pending - ours.Count), .. ours]);
        SecondsLeft = factory == null && pending > 0 ? Math.Max(left, item.Seconds) : left;
    }

    private void SetRemaining(Ammo item, int count)
    {
        if (count > 0) Remaining[item.Id] = count.ToString();
        else Remaining.Remove(item.Id);
    }

    public void Run(IReadOnlyList<Request> orders)
    {
        Remaining = orders.ToDictionary(o => o.Item.Id, o => o.Count.ToString());
        var unsent = orders.Sum(o => o.Count);
        // Five at a time needs few clicks, so there is no reason to rush them.
        var gap = factory == null ? 0.012 : 0.05;
        var refilling = true;
        var jobs = orders.Select(o => new Job(o, factory?.Shares(o.Item) == true)).ToList();
        // The two kinds have their own places in the queue, so neither has to wait for the other.
        var mixed = jobs.Any(j => j.Shared) && jobs.Any(j => !j.Shared);
        Job? First(bool shared) => jobs.Find(j => j.Shared == shared && j.Left > 0);
        // How much was stored when we last turned away from each kind, and when the game last
        // turned some of a kind down. The key says whether the kind is shared.
        Dictionary<bool, int> turned = [], cutAt = [];
        var turnBegan = driver.Now;
        var backlog = 0;
        var next = jobs.FirstOrDefault();
        while (next is { } job)
        {
            var (item, shared) = (job.Item, job.Shared);
            Stage = $"Finding {item.Name}";
            Report($"Finding {item.Name}…", Confirmed);
            var start = CurrentMenu();
            if (Confirmed == 0 && UnverifiedCount == 0 && last is { } known) backlog = known.Pending;
            // Shared ammo that was queued before the run doesn't take places from the others either.
            var guided = mixed || !shared && Places.Extra > 0 && backlog >= TopUp;
            var places = Capacity + (shared || guided ? Places.Extra : 0);
            var yielded = false;
            var spot = Find(item, start);
            var ownRefill = false;
            int unstable = 0, searches = 0;
            var found = driver.Now;

            // The game skipped some clicks. Put them back and slow down.
            void Restore(int skipped)
            {
                if (skipped <= 0) return;
                job.Left += skipped;
                unsent += skipped;
                SetRemaining(item, job.Left);
                gap = Math.Min(gap * 3, 0.28);
                Observer?.Note(NoteKind.Slowed, $"The game didn’t take {skipped}. They go back in the order, with {gap * 1000:0} ms between clicks.", skipped);
            }

            while (job.Left > 0 || UnverifiedCount > 0)
            {
                var view = Look();
                var before = spot;
                spot = view.Menu?.Button(item);
                UpdateEstimate(view.Pending, item, jobs);
                var seen = view.Storage != null;
                if (seen && UnverifiedCount > 0)
                {
                    // The counters are back. Account for clicks sent on our own count.
                    Stage = $"Confirming {item.Name}";
                    if (Settle(view) is { } late)
                    {
                        job.Tested = true;
                        Restore(late);
                    }
                    continue;
                }

                var free = places - view.Pending;
                var full = view.Menu is { Factory.Full: true };
                if (seen)
                {
                    var stored = last!.Value.Stored;
                    ownRefill = false;
                    if (free <= NearlyFull) refilling = false;
                    var kin = jobs.Where(j => j.Shared == shared).Sum(j => j.Left);
                    if (view.Pending <= RefillLevel || free >= kin || shared && free >= TopUp || guided && free > NearlyFull) refilling = true;
                    // That kind was full a moment ago. Let a few be built before trying again.
                    if (cutAt.TryGetValue(shared, out var cut) && view.Pending > RefillLevel && stored - cut < TurnBuilds
                        && (job.Step || (shared ? places : Capacity) - view.Pending < 5)) refilling = false;
                    // No room for this kind, or it has had a long turn: see to the other one if something was built
                    // since. Shared ammo also goes into the other places, so at first it only gets its own.
                    if (mixed && firm && UnverifiedCount == 0 && odd.Count == 0 && view.Menu != null && First(!shared) != null
                        && (!turned.TryGetValue(!shared, out var then) || stored - then >= TurnBuilds)
                        && (full || !refilling || driver.Now - turnBegan >= TurnSeconds || shared && !turned.ContainsKey(false) && job.Count - job.Left >= Places.Extra))
                    {
                        yielded = true;
                        break;
                    }
                }
                else
                {
                    if (free <= NearlyFull) ownRefill = false;
                    if (view.Pending <= OwnRefillLevel) ownRefill = true;
                }
                // Each type's test click must be confirmed on screen before more are sent
                // on our own count. Never click while in doubt. Until the counters are
                // proven, only click to start a build that can prove them.
                var sure = firm || view.Pending == 0 && seen && steady;
                // Without the screen, never have more than one full queue of clicks unconfirmed.
                // If the game stopped listening, that's the most that can go astray.
                var room = seen ? free : Math.Min(free, Capacity - UnverifiedCount);
                // The button drops when the queue is empty and goes back up with the first item,
                // so a second click there could land on the queue.
                var idle = view.Menu is { Factory.Idle: true };
                var may = job.Left > 0 && view.Menu != null && !full && !(idle && UnverifiedCount > 0 && !provenEmpty) && odd.Count == 0 && frozenSince == null && sure
                    && (seen ? refilling : job.Tested && ownRefill && room > 0);
                if (!may)
                {
                    if (seen && !firm)
                    {
                        Stage = "Checking the storage number";
                        Report("Waiting for the next item to be finished, to be sure the storage number was read right. Then the queue gets filled.", Confirmed);
                    }
                    else if (seen)
                    {
                        Stage = "Waiting for queue space";
                        Report(full ? $"Building. {view.Pending} in queue, and the game has no room for more {item.Name} yet."
                            : $"Building. {view.Pending}/{places} in queue{(guided ? "" : $", refilling at {Math.Max(RefillLevel, Capacity - unsent)}")}.", Confirmed);
                    }
                    else
                    {
                        Stage = "Keeping count";
                        var trouble = frozenSince != null ? "The game looks frozen" : view.Menu == null ? "Can’t see the menu"
                            : odd.Count == 0 ? "Can’t read the numbers" : "The numbers don’t fit";
                        var plan = frozenSince != null ? "so the app isn’t clicking"
                            : job.Left > 0 && room <= 0 ? "so the app is waiting for them before it adds more" : "so the app is keeping count";
                        Report($"{trouble} right now, {plan}. About {view.Pending}/{places} left in the queue.", Confirmed);
                    }
                    Hold(view, unsent == 0);
                    continue;
                }

                Stage = $"Checking {item.Name}";
                // In the factory the button may move between any two looks. Its place is checked again right before the click.
                if (before is not { } old || spot is not { } target || factory == null && (Math.Abs(old.Y - target.Y) >= 0.003 || Math.Abs(old.X - target.X) >= 0.003))
                {
                    if (unstable == 0 && searches == 0) found = driver.Now;
                    if (++unstable > 5)
                    {
                        // The menu may have scrolled or changed tabs. Find the button again.
                        searches++;
                        if (searches > 2 && !(Confirmed > 0 && driver.Now - found < SearchTime))
                            throw new Halt($"Couldn’t verify the {item.Name} button twice. Keep it still and fully in view.", Cause.Button);
                        Observer?.Note(NoteKind.Searched, $"The {item.Name} button went missing, so the app is looking for it again.");
                        spot = Find(item, view.Menu!);
                        unstable = 0;
                    }
                    else driver.Wait(0.14);
                    continue;
                }
                unstable = 0;
                found = driver.Now;

                // Pending only falls between clicks, so a burst no larger than
                // the free slots can never exceed the limit.
                var five = view.Menu!.Factory?.Five;
                var fives = five == null ? 1 : 5;
                var most = job.Tested && firm ? Math.Min(job.Left, Math.Min(room, five == null ? BurstLimit : Capacity)) : 1;
                if (shared && mixed && !turned.ContainsKey(false)) most = Math.Min(most, Math.Max(1, Places.Extra - (job.Count - job.Left)));
                // The places that are free for sure. There may be more if shared ammo is queued. Then the
                // button tells, and the game takes as many of five as fit.
                if (!shared && guided) most = Math.Min(most, Math.Max(Capacity - view.Pending, fives));
                if (job.Step) most = Math.Min(most, fives);
                if (job.Single) most = 1;
                var units = five != null && most >= 5 ? 5 : 1;
                var presses = most / units;
                var point = units == 5 ? five!.Value : target;
                var spotted = factory == null ? null : driver.Place(view.Menu);
                if (spotted is { } p) point = point with { Y = p.Y };
                // The first item in an empty queue moves the button, so follow it there for the other clicks.
                var low = spotted?.Idle ?? (idle || view.Pending <= NearlyEmpty);
                // With one or two items left, the queue may also run dry during the clicks.
                var shaky = spotted != null && view.Pending <= NearlyEmpty;
                var clicks = factory != null && low || shaky ? 1 : presses;
                Stage = $"Clicking {item.Name}";
                Report($"Adding {presses * units} × {item.Name}…", Confirmed);
                var earlier = UnverifiedCount;
                clickedAbove = factory != null && !(spotted?.Idle ?? idle);
                (sawFull, roomUnknown, lastUnits) = (false, shared || guided, units);
                // What was seen before these clicks proves nothing about them.
                proof = new Proof { Doubtful = proof.Doubtful || proof.Built };
                void Sent()
                {
                    // A click was sent. Hold it out of any future retry even if
                    // the run is interrupted before a receipt appears.
                    Unverified = item;
                    UnverifiedCount += units;
                    sentAt = driver.Now;
                    job.Left -= units;
                    unsent -= units;
                    SetRemaining(item, job.Left);
                    for (var n = 0; n < units; n++)
                    {
                        queued.Add(item);
                        tally.Add(Time(item), driver.Now);
                    }
                }
                try
                {
                    driver.Burst(point, clicks, gap, Sent);
                    if (clicks < presses && spotted != null)
                    {
                        var until = driver.Now + RiseTime;
                        var sent = clicks;
                        var above = !low;
                        while (driver.Now < until)
                        {
                            if (driver.Place(view.Menu) is not { } at) { driver.Wait(0.03); continue; }
                            point = point with { Y = at.Y };
                            if (!at.Idle)
                            {
                                clickedAbove = true;
                                driver.Burst(point, presses - sent, gap, Sent);
                                break;
                            }
                            if (above && presses - sent > 1)
                            {
                                // The button dropped just before the first click, so that one missed. Once more below.
                                above = false;
                                driver.Burst(point, 1, gap, Sent);
                                sent++;
                            }
                            else driver.Wait(0.03);
                        }
                    }
                }
                finally
                {
                    if (UnverifiedCount > earlier)
                        Observer?.Note(NoteKind.Clicked, $"Clicked {UnverifiedCount - earlier} × {item.Name} with {view.Pending} in the queue{(seen ? "" : " by the app’s own count")}.", UnverifiedCount - earlier);
                }
                var needed = Capacity + Places.Extra + UnverifiedCount;
                if (queued.Count > needed + 1000) queued.RemoveRange(0, queued.Count - needed);
                Stage = $"Confirming {item.Name}";
                driver.Wait(0.12);
                var asked = UnverifiedCount;
                if (Settle() is not { } skipped) continue;
                job.Tested = true;
                job.Single = roomUnknown && skipped == asked;
                if (roomUnknown && skipped > 0)
                {
                    cutAt[shared] = last!.Value.Stored;
                    // Five at a time is how the last places are found. Only a bigger miss says that the limit is lower.
                    if (sawFull && asked > 5) job.Step = true;
                }
                searches = 0;
                Restore(skipped);
                var pending = last?.Pending ?? 0;
                UpdateEstimate(pending, item, jobs);
                Report($"{item.Name}  ·  {job.Count - job.Left} of {job.Count} requested  ·  {pending}/{places} in queue", Confirmed);
            }
            turned[shared] = last?.Stored ?? 0;
            next = !mixed ? jobs.Find(j => j.Left > 0) : First(yielded ? !shared : shared) ?? First(!shared);
            if (next?.Shared != shared) turnBegan = driver.Now;
        }
    }
}
