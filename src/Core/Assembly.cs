namespace AssemblyDesk;

public interface IMenuDriver
{
    Menu? Inspect();
    void VerifyRecipient(Pt point);
    void Click(Pt point);
    /// <summary>Rapid clicks on one spot. Calls <paramref name="sent"/> after every click that was posted.</summary>
    void Burst(Pt point, int count, double gap, Action sent);
    void Scroll(int lines, Pt point);
    void Wait(double seconds);
}

public sealed class Assembly(IMenuDriver driver)
{
    public const int Capacity = 63;
    /// <summary>Most clicks between two counter checks.</summary>
    public const int BurstLimit = 31;
    /// <summary>Refill once the queue drains to this level, well before the two lines go idle.</summary>
    public const int RefillLevel = 21;

    public Action<string, int> Report { get; set; } = (_, _) => { };
    public int Confirmed { get; private set; }
    public Dictionary<string, string> Remaining { get; private set; } = [];
    public Ammo? Unverified { get; private set; }
    public int UnverifiedCount { get; private set; }
    public Ammo? ExtraItem { get; private set; }
    public string Stage { get; private set; } = "Reading the menu";
    /// <summary>Estimated time until the queue and everything still unsent is built.</summary>
    public double? SecondsLeft { get; private set; }

    private List<double> queued = [];
    private Storage? last;

    // A completed build moves one item from pending to stored. If the sum
    // changes at any other time, we no longer know which orders were ours.
    private (Menu Menu, Storage Stock) Read()
    {
        var sawMenu = false;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (attempt > 0) driver.Wait(0.16);
            var menu = driver.Inspect();
            if (menu is not { Recognized: true }) continue;
            sawMenu = true;
            if (menu.Storage is not { } current) continue;
            if (last is { } old && (current.Stored < old.Stored || current.Total != old.Total)) throw Unexpected();
            last = current;
            return (menu, current);
        }
        throw Unreadable(sawMenu);
    }

    private static Halt Unexpected() => new("Storage changed unexpectedly. Check the game before continuing.");

    private static Halt Unreadable(bool sawMenu) => new(sawMenu
        ? "Found Rocket Works but couldn’t verify the storage badge and assembly queue. Keep both visible."
        : "Couldn’t detect Rocket Works. Enlarge Roblox and keep the entire Assembly Control menu and its gold top border visible.");

    // Wait for the counters to account for a burst. Fewer accepted requests
    // than clicks is only believed after the total has held still for a while.
    // A late arrival after that changes the total and stops the next read.
    private (Menu Menu, Storage Stock, int Accepted) Receipt(int clicks)
    {
        var start = last ?? throw new Halt("Missing queue count.");
        var latest = start;
        int still = 0, unread = 0;
        var sawMenu = false;
        while (true)
        {
            var menu = driver.Inspect();
            if (menu is { Recognized: true }) sawMenu = true;
            if (menu is not { Recognized: true, Storage: { } current })
            {
                if (++unread >= 16) throw Unreadable(sawMenu);
                driver.Wait(0.16);
                continue;
            }
            unread = 0;
            var accepted = current.Total - start.Total;
            if (current.Stored < latest.Stored || current.Total < latest.Total || accepted > clicks) throw Unexpected();
            still = current.Total == latest.Total ? still + 1 : 0;
            latest = current;
            if (accepted == clicks || (accepted > 0 && still >= 10))
            {
                last = current;
                return (menu, current, accepted);
            }
            if (still >= 16) throw new Halt("The game did not confirm the click. Check your queue and game cash.");
            driver.Wait(0.16);
        }
    }

    public string Check()
    {
        var (menu, stock) = Read();
        if (menu.ExtraItem is { } extra && Read().Menu.ExtraItem == extra && menu.Button(extra) is { } p)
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
        if (item.VisibleOnly) throw new Halt($"Show the full Assemble button for {item.Name} before starting.");

        Menu Select(Pt? point)
        {
            Stage = $"Selecting {item.Group}";
            driver.Click(point ?? throw new Halt($"Couldn’t identify the {item.Group} tab. Open it manually to continue."));
            driver.Wait(0.32);
            return Read().Menu;
        }
        Menu Scroll(int lines, Menu current)
        {
            Stage = $"Scrolling to {item.Name}";
            driver.Scroll(lines, current.ScrollPoint);
            driver.Wait(0.23);
            return Read().Menu;
        }

        if (item.Group == "Defense" || menu.Category(item) == null) menu = Select(menu.Division(item));
        if (item.Group != "Defense") menu = Select(menu.Category(item));
        for (var i = 0; i < 24; i++)
        {
            if (menu.Button(item) != null) return menu;
            if (menu.AtTop) break;
            menu = Scroll(8, menu);
        }
        if (!menu.AtTop) throw new Halt($"Couldn’t find the start of {item.Group}. Bring {item.Name} into view and restart.");
        if (item.Group == "Ballistic") menu = Select(menu.Standard);

        var previous = "";
        var still = 0;
        for (var i = 0; i < 96; i++)
        {
            if (menu.Button(item) != null) return menu;
            var content = string.Join("|", menu.Labels.Where(l => l.Box.MidY is >= 460 and <= 955)
                .Select(l => $"{l.Key}@{Math.Round(l.Box.MidY / 8)}").Order(StringComparer.Ordinal));
            still = content == previous ? still + 1 : 0;
            if (still >= 3) break;
            previous = content;
            menu = Scroll(-1, menu);
        }
        throw new Halt($"Can’t find {item.Name} at the recorded price. Put its Assemble button in view and verify the price.");
    }

    // The game builds in order, so our newest requests are the ones pending.
    // Items queued before this run have unknown types. Use the current type's time.
    private void UpdateEstimate(Storage stock, Ammo item, int left, IEnumerable<Request> later)
    {
        var ours = queued.TakeLast(stock.Pending).ToList();
        var waiting = ours.Sum() + (stock.Pending - ours.Count) * item.Seconds;
        var unsent = left * item.Seconds + later.Sum(r => r.Count * r.Item.Seconds);
        SecondsLeft = (waiting + unsent) / 2;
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
        var draining = false;
        for (var index = 0; index < orders.Count; index++)
        {
            var (item, total) = orders[index];
            var later = orders.Skip(index + 1).ToList();
            Stage = $"Finding {item.Name}";
            Report($"Finding {item.Name}…", Confirmed);
            var menu = Navigate(item, Read().Menu);
            var left = total;
            var tested = false;
            while (left > 0)
            {
                Stage = $"Checking {item.Name}";
                var spot = menu.Button(item);
                Pt? target = null;
                int free = 0, stalledReads = 0, unstableReads = 0;
                Storage? previous = null;
                while (target == null)
                {
                    var (next, stock) = Read();
                    var seen = next.Button(item);
                    UpdateEstimate(stock, item, left, later);
                    free = Capacity - stock.Pending;
                    if (free <= 0) draining = true;
                    if (stock.Pending <= RefillLevel || free >= unsent) draining = false;
                    if (draining)
                    {
                        Stage = "Waiting for queue space";
                        Report($"Both lines building. {stock.Pending}/{Capacity} in queue, refilling at {Math.Max(RefillLevel, Capacity - unsent)}.", Confirmed);
                        // Any finished build counts as progress.
                        stalledReads = stock == previous ? stalledReads + 1 : 0;
                        previous = stock;
                        if (stalledReads > 120) throw new Halt("No queue space opened. Check assembly progress.");
                        driver.Wait(0.8);
                    }
                    else if (spot is { } p && seen is { } q && Math.Abs(p.Y - q.Y) < 0.003 && Math.Abs(p.X - q.X) < 0.003)
                    {
                        target = q;
                    }
                    else
                    {
                        if (++unstableReads > 5) throw new Halt($"Couldn’t verify the {item.Name} button twice. Keep it still and fully in view.");
                        driver.Wait(0.14);
                    }
                    spot = seen;
                }

                // Pending only falls between clicks, so a burst no larger than
                // the free slots can never exceed the limit. Test each type
                // with one click before sending more.
                var clicks = tested ? Math.Min(left, Math.Min(free, BurstLimit)) : 1;
                Stage = $"Clicking {item.Name}";
                Report($"Adding {clicks} × {item.Name}…", Confirmed);
                driver.Burst(target.Value, clicks, gap, () =>
                {
                    // A click was sent. Hold it out of any future retry even if
                    // the run is interrupted before a receipt appears.
                    Unverified = item;
                    UnverifiedCount++;
                    left--;
                    unsent--;
                    SetRemaining(item, left);
                });
                Stage = $"Confirming {item.Name}";
                driver.Wait(0.12);
                var (accepted, after, count) = Receipt(clicks);
                Unverified = null;
                UnverifiedCount = 0;
                Confirmed += count;
                queued = queued.Concat(Enumerable.Repeat(item.Seconds, count)).TakeLast(Capacity).ToList();
                tested = true;
                if (count < clicks)
                {
                    // The game skipped some clicks. Put them back and slow down.
                    left += clicks - count;
                    unsent += clicks - count;
                    SetRemaining(item, left);
                    gap = Math.Min(gap * 3, 0.28);
                }
                UpdateEstimate(after, item, left, later);
                Report($"{item.Name}  ·  {total - left} of {total} requested  ·  {after.Pending}/{Capacity} in queue", Confirmed);
                menu = accepted;
            }
        }
    }
}
