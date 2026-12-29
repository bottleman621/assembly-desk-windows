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
    /// <summary>When each queued item should be finished.</summary>
    private readonly List<double> ends = [];

    public Tally(IEnumerable<double> queue, double now) { foreach (var seconds in queue) Add(seconds, now); }

    /// <summary>Two lines share the queue. The last two items to finish are the last on
    /// each line, so a new item starts when the earlier of them is done.</summary>
    public void Add(double seconds, double now)
    {
        ends.RemoveAll(e => e <= now);
        double last = double.NegativeInfinity, second = double.NegativeInfinity;
        foreach (var e in ends)
        {
            if (e > last) (last, second) = (e, last);
            else if (e > second) second = e;
        }
        ends.Add((ends.Count >= 2 ? second : now) + seconds * Slack);
    }

    public int Pending(double now) => ends.Count(e => e > now);
    /// <summary>When everything in the queue should be finished.</summary>
    public double Finish => ends.Count == 0 ? 0 : ends.Max();
}

public sealed class Assembly(IMenuDriver driver)
{
    public const int Capacity = 63;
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

    /// <summary>Build times of the newest items sent, oldest first.</summary>
    private readonly List<double> queued = [];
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
    private Tally tally = new([], 0);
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

    /// <summary>Menu is null if Rocket Works wasn't recognized. Storage holds the screen's counters, or null if they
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
        var reading = picture?.Reading ?? new Reading();
        var now = driver.Now;
        var own = tally.Pending(now);
        var current = menu?.Storage;
        if (menu != null && (current is not { } first || !Fits(first)) && driver.Reread(menu, Fits) is { } second)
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
                if (!firm) firm = last != good && last?.Total == good.Total || Agreed(menu, good);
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
        var ours = queued.TakeLast(current.Pending).ToList();
        tally = new Tally(Enumerable.Repeat(Slowest, current.Pending - ours.Count).Concat(ours), now);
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
        return sawMenu ? new Halt("Found Rocket Works but couldn’t verify the storage badge and assembly queue. Keep both visible.", Cause.Counters)
            : new Halt("Couldn’t detect Rocket Works. Enlarge Roblox and keep the entire Assembly Control menu and its gold top border visible.", Cause.Menu);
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
            if (accepted == UnverifiedCount && !proof.Doubtful || accepted > 0 && Proven())
            {
                var skipped = UnverifiedCount - accepted;
                Observer?.Note(NoteKind.Accepted, $"The game took {accepted} of {UnverifiedCount} × {item.Name}.", accepted);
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
                if (accepted <= 0) throw new Halt("The game did not confirm the click. Check your queue and game cash.", Cause.Receipt);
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

    private Menu Navigate(Ammo item, Menu menu)
    {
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

    // The game builds in order, so our newest requests are the ones pending.
    // Items queued before this run have unknown types. Use the current type's time.
    private void UpdateEstimate(int pending, Ammo item, int left, IReadOnlyList<Request> later)
    {
        var ours = Math.Min(pending, queued.Count);
        var waiting = (pending - ours) * item.Seconds;
        for (var n = queued.Count - ours; n < queued.Count; n++) waiting += queued[n];
        var unsent = left * item.Seconds + later.Sum(r => r.Count * r.Item.Seconds);
        // One item can't be split between the two lines.
        SecondsLeft = Math.Max((waiting + unsent) / 2, pending + left > 0 ? item.Seconds : 0);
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
        var gap = 0.012;
        var refilling = true;
        for (var index = 0; index < orders.Count; index++)
        {
            var (item, total) = orders[index];
            var later = orders.Skip(index + 1).ToList();
            Stage = $"Finding {item.Name}";
            Report($"Finding {item.Name}…", Confirmed);
            var spot = Find(item, CurrentMenu());
            var left = total;
            bool tested = false, ownRefill = false;
            int unstable = 0, searches = 0;
            var found = driver.Now;

            // The game skipped some clicks. Put them back and slow down.
            void Restore(int skipped)
            {
                if (skipped <= 0) return;
                left += skipped;
                unsent += skipped;
                SetRemaining(item, left);
                gap = Math.Min(gap * 3, 0.28);
                Observer?.Note(NoteKind.Slowed, $"The game skipped {skipped}. They go back in the order, with {gap * 1000:0} ms between clicks.", skipped);
            }

            while (left > 0 || UnverifiedCount > 0)
            {
                var view = Look();
                var before = spot;
                spot = view.Menu?.Button(item);
                UpdateEstimate(view.Pending, item, left, later);
                var seen = view.Storage != null;
                if (seen && UnverifiedCount > 0)
                {
                    // The counters are back. Account for clicks sent on our own count.
                    Stage = $"Confirming {item.Name}";
                    if (Settle(view) is { } late)
                    {
                        tested = true;
                        Restore(late);
                    }
                    continue;
                }

                var free = Capacity - view.Pending;
                if (seen)
                {
                    ownRefill = false;
                    if (free <= NearlyFull) refilling = false;
                    if (view.Pending <= RefillLevel || free >= unsent) refilling = true;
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
                var may = left > 0 && view.Menu != null && odd.Count == 0 && frozenSince == null && sure
                    && (seen ? refilling : tested && ownRefill && room > 0);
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
                        Report($"Both lines building. {view.Pending}/{Capacity} in queue, refilling at {Math.Max(RefillLevel, Capacity - unsent)}.", Confirmed);
                    }
                    else
                    {
                        Stage = "Keeping count";
                        var trouble = frozenSince != null ? "The game looks frozen" : view.Menu == null ? "Can’t see the menu"
                            : odd.Count == 0 ? "Can’t read the numbers" : "The numbers don’t fit";
                        var plan = frozenSince != null ? "so the app isn’t clicking"
                            : left > 0 && room <= 0 ? "so the app is waiting for them before it adds more" : "so the app is keeping count";
                        Report($"{trouble} right now, {plan}. About {view.Pending}/{Capacity} left in the queue.", Confirmed);
                    }
                    Hold(view, unsent == 0);
                    continue;
                }

                Stage = $"Checking {item.Name}";
                if (before is not { } old || spot is not { } target || Math.Abs(old.Y - target.Y) >= 0.003 || Math.Abs(old.X - target.X) >= 0.003)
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
                var clicks = tested && firm ? Math.Min(left, Math.Min(room, BurstLimit)) : 1;
                Stage = $"Clicking {item.Name}";
                Report($"Adding {clicks} × {item.Name}…", Confirmed);
                var earlier = UnverifiedCount;
                // What was seen before these clicks proves nothing about them.
                proof = new Proof { Doubtful = proof.Doubtful || proof.Built };
                try
                {
                    driver.Burst(target, clicks, gap, () =>
                    {
                        // A click was sent. Hold it out of any future retry even if
                        // the run is interrupted before a receipt appears.
                        Unverified = item;
                        UnverifiedCount++;
                        sentAt = driver.Now;
                        left--;
                        unsent--;
                        SetRemaining(item, left);
                        var seconds = item.Seconds > 0 ? item.Seconds : Slowest;
                        queued.Add(seconds);
                        tally.Add(seconds, driver.Now);
                    });
                }
                finally
                {
                    if (UnverifiedCount > earlier)
                        Observer?.Note(NoteKind.Clicked, $"Clicked {UnverifiedCount - earlier} × {item.Name} with {view.Pending} in the queue{(seen ? "" : " by the app’s own count")}.", UnverifiedCount - earlier);
                }
                var needed = Capacity + UnverifiedCount;
                if (queued.Count > needed + 1000) queued.RemoveRange(0, queued.Count - needed);
                Stage = $"Confirming {item.Name}";
                driver.Wait(0.12);
                if (Settle() is not { } skipped) continue;
                tested = true;
                searches = 0;
                Restore(skipped);
                var pending = last?.Pending ?? 0;
                UpdateEstimate(pending, item, left, later);
                Report($"{item.Name}  ·  {total - left} of {total} requested  ·  {pending}/{Capacity} in queue", Confirmed);
            }
        }
    }
}
