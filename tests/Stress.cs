using System.Globalization;
using AssemblyDesk;
using Menu = AssemblyDesk.Menu;

// Tries to make the ordering engine waste money. Everything runs on a pretend game and a simulated clock.
namespace StressTest;

/// <summary>Random numbers that repeat for the same seed.</summary>
sealed class Dice(long seed)
{
    private ulong state = unchecked((ulong)seed * 0x9E37_79B9_7F4A_7C15);
    private ulong Next()
    {
        unchecked
        {
            state += 0x9E37_79B9_7F4A_7C15;
            var z = state;
            z = (z ^ (z >> 30)) * 0xBF58_476D_1CE4_E5B9;
            z = (z ^ (z >> 27)) * 0x94D0_49BB_1331_11EB;
            return z ^ (z >> 31);
        }
    }
    public double Unit() => (Next() >> 11) / (double)(1UL << 53);
    public bool Chance(double p) => Unit() < p;
    public double Pick(double low, double high) => low + (high - low) * Unit();
    public int Pick(int low, int high) => low + (int)(Next() % (ulong)(high - low + 1));
    public T Of<T>(params T[] list) => list[Pick(0, list.Length - 1)];
    public Ammo Item() => Stress.Goods[Pick(0, Stress.Goods.Count - 1)];
    public List<Ammo> Shuffled()
    {
        var list = Stress.Goods.ToList();
        for (var n = list.Count - 1; n > 0; n--) { var k = Pick(0, n); (list[n], list[k]) = (list[k], list[n]); }
        return list;
    }
}

sealed class Endless : Exception;
sealed class Interrupted : Exception;

readonly record struct Span(double From, double To);

sealed class Trouble
{
    /// <summary>Seconds one look takes.</summary>
    public double Look = 0.55;
    /// <summary>How much longer than recorded each build takes.</summary>
    public (double Low, double High) Pace = (1, 1);
    /// <summary>Counters unreadable, the whole menu gone, or the last counters stuck on screen.</summary>
    public List<Span> Dark = [], Hidden = [], Frozen = [];
    /// <summary>The Assemble button covered, showing another price, or jumping about.</summary>
    public List<Span> Bare = [], Priced = [], Jumpy = [];
    /// <summary>A sale with its discount on the button, and events that make builds three times faster.</summary>
    public List<Span> Sales = [], Rushes = [];
    public int Discount = 50;
    public bool Wraps;
    /// <summary>When the server goes away. From then on nothing is built and no click counts. The queue
    /// line falls to IDLE this many seconds later, and Roblox's own message may follow.</summary>
    public double Drop = double.PositiveInfinity, IdleAfter, MessageAfter = double.PositiveInfinity;
    /// <summary>Moments when the menu flips to another tab by itself.</summary>
    public List<double> Flips = [];
    /// <summary>What the reader makes of the true counters at a time. Null if it can't read them.</summary>
    public Func<Storage, double, Storage?> Misread = (real, _) => real;
    /// <summary>Whether other ways of reading agree, given what was read and what is on screen. The harshest case is that they never do.</summary>
    public Func<Storage, Storage, bool> Agree = (_, _) => false;
    /// <summary>Clicks the game ignores. Never the first of a burst.</summary>
    public Func<int, bool> Skips = _ => false;
    /// <summary>Seconds until a click counts, by the time it was sent.</summary>
    public Func<double, double> Lag = _ => 0;
    /// <summary>What the factory menu shows for an item at a time, instead of the price by the spans above.</summary>
    public Func<Ammo, double, int?>? Price;
    /// <summary>The driver call that ends the run.</summary>
    public int StopAt = int.MaxValue;
}

static class SpanTools
{
    public static bool Cover(this List<Span> spans, double time)
    {
        foreach (var s in spans) if (time >= s.From && time <= s.To) return true;
        return false;
    }
}

/// <summary>The game, with its own books. It knows what really happened, whatever the screen shows.</summary>
sealed class Game : IMenuDriver, IRunObserver
{
    public static readonly Ammo Extra = new("On screen", "SAMPLE-42", 12300, 0);
    private static readonly Dictionary<string, List<Ammo>> Shelves = Catalog.Items.Append(Extra).GroupBy(i => i.Group).ToDictionary(g => g.Key, g => g.ToList());
    private static readonly (string Name, double X, double Y)[] Tabs =
    [
        ("Attack Missiles", 301, 289), ("Defense Rockets", 830, 289),
        ("Rockets", 248, 375), ("Ballistic", 635, 375), ("Cruise", 1025, 375), ("Drones", 1410, 375), ("Standard", 638, 439),
    ];

    private readonly Trouble trouble;
    private readonly double limit;
    private readonly Dice dice;
    public double Now { get; private set; }
    public int Calls, Stored, Clicks, ClicksWhenFull, ClicksInDoubt, ClicksWhenHidden, ClicksLost, ClicksAstray, ClicksTooDear, ClicksKeep, MostOpen;
    /// <summary>Items the game had no room for, and the longest queue.</summary>
    public int Refused, Most;
    /// <summary>Seconds since the first order with nothing left to build.</summary>
    public double Idle;
    private readonly FactoryScene? scene;
    private readonly FactoryFloor floor;
    private Ammo? Chosen => scene?.Factory.Find(scene.Selected);
    /// <summary>Only an order with one kind of ammo knows how many places are free.</summary>
    public bool Mixed;
    /// <summary>The menu flipped after the last picture of it, so nobody can know. Clicks that bought something then.</summary>
    private bool unseen;
    public int BoughtUnseen;
    /// <summary>Waiting items when the server went away.</summary>
    public int? LostQueue;
    public readonly List<Ammo> Accepted = [];
    private int looks;
    private readonly Queue<(double At, Ammo Item)> arriving = [];
    private double lastArrival;
    private string group;
    private int position;
    private readonly Queue<double> flips;
    private Storage? stuck, displayed, shown;
    /// <summary>The shown total before our first click, which later totals must build on.</summary>
    private int? anchor;
    private bool doubted, visible;
    /// <summary>The engine's own books, as confirmed and unverified clicks.</summary>
    public Func<(int Confirmed, int Unverified)> Books = () => (0, 0);
    public int Pending => floor.Pending;

    public Game(Trouble trouble, int stored, IEnumerable<Ammo> queue, long seed, string group, double limit, Factory? factory = null, Ammo? chosen = null, bool strict = false)
    {
        (this.trouble, Stored, this.group, this.limit) = (trouble, stored, group, limit);
        flips = new(trouble.Flips.Order());
        dice = new Dice(seed + 77);
        floor = new FactoryFloor(factory) { Strict = strict };
        if (factory != null)
            scene = new FactoryScene(factory, chosen is { VisibleOnly: false } ? chosen.Name : factory.Items[chosen == null ? (int)(seed % factory.Items.Count) : 0].Name, new[] { 25, 60, 110, 200 }[seed % 4]);
        foreach (var item in queue) Enqueue(item);
    }

    private void Enqueue(Ammo item)
    {
        floor.Add(item);
        floor.Start(Now, Time);
    }

    private double Time(Ammo item)
    {
        // The extra item has no recorded time. Here it takes 40 s.
        var seconds = (item.Seconds > 0 ? item.Seconds : 40) * dice.Pick(trouble.Pace.Low, trouble.Pace.High);
        return trouble.Rushes.Cover(Now) ? Math.Max(Math.Min(seconds, 1), seconds / 3) : seconds;
    }

    private void Advance(double seconds)
    {
        if (Now < trouble.Drop && Now + seconds >= trouble.Drop)
        {
            var target = Now + seconds;
            Build(trouble.Drop - Now);
            LostQueue = Pending;
            Now = target;
        }
        else if (Now >= trouble.Drop) Now += seconds;
        else Build(seconds);
    }

    private void Build(double seconds)
    {
        var target = Now + seconds;
        while (true)
        {
            var build = floor.NextEnd;
            var arrival = arriving.TryPeek(out var next) ? next.At : double.PositiveInfinity;
            if (Math.Min(build, arrival) > target) break;
            var moment = Math.Max(Now, Math.Min(build, arrival));
            if (Pending == 0 && Accepted.Count > 0) Idle += moment - Now;
            Now = moment;
            if (build <= arrival)
            {
                floor.FinishNext();
                Stored++;
                floor.Start(Now, Time);
            }
            else
            {
                var item = arriving.Dequeue().Item;
                if (floor.Room(item) == 0) Refused++; else { Accepted.Add(item); Enqueue(item); }
                Most = Math.Max(Most, Pending);
            }
        }
        if (Pending == 0 && Accepted.Count > 0) Idle += target - Now;
        Now = target;
    }

    /// <summary>Let clicks that are still on their way arrive.</summary>
    public void Finish() => Advance(3600);

    private void Step()
    {
        if (++Calls >= trouble.StopAt) throw new Interrupted();
        if (Now > limit) throw new Endless();
    }

    private void Flip()
    {
        while (flips.TryPeek(out var next) && next <= Now)
        {
            flips.Dequeue();
            unseen = true;
            group = dice.Of("Rockets", "Ballistic", "Cruise", "Drones", "Defense");
            if (scene != null) { scene.Selected = dice.Of(scene.Factory.Items.ToArray()).Name; scene.Scroll(dice.Pick(-20, 20)); }
            position = 0;
        }
    }

    private List<Ammo> Shelf => Shelves[group];
    private static Pt At(double x, double y) => Menu.Normalize(x, y);

    public Menu? Inspect()
    {
        Step();
        looks++;
        // The picture shows the start of the look, as in the real app. The rest is reading it.
        var menu = See();
        Advance(trouble.Look);
        return menu;
    }

    private Menu See()
    {
        Flip();
        unseen = false;
        if (Now >= trouble.Drop + trouble.MessageAfter) { visible = false; return Menu.Missing(lost: true); }
        visible = !trouble.Hidden.Cover(Now);
        var real = new Storage(Stored, Pending);
        stuck = trouble.Frozen.Cover(Now) ? stuck ?? real : null;
        displayed = stuck ?? real;
        if (!visible) return Menu.Missing();
        if (scene != null)
        {
            var counters = trouble.Dark.Cover(Now) ? null : trouble.Misread(displayed.Value, Now);
            if (counters != null) shown = counters;
            var pending = displayed.Value.Pending;
            if (trouble.Jumpy.Cover(Now) && looks % 2 == 0) pending = pending == 0 ? 1 : 0;
            bool sale = trouble.Sales.Cover(Now), high = trouble.Priced.Cover(Now);
            var time = Now;
            // The listed prices are sale prices. Without the sale they are doubled, which is still fine.
            // The pointer covers x5 now and then.
            return scene.Menu(counters, pending, trouble.Bare.Cover(Now), stuck == null && Chosen is { } c && floor.Full(c), !dice.Chance(0.2),
                item => trouble.Price is { } price ? price(item, time) : item.Price * (high ? 3 : sale ? 1 : 2));
        }
        static LabelBox L(string text, double x, double y) => new(text, new Box(x - 50, y - 10, 100, 20));
        var labels = new List<LabelBox> { L("Rocket Works / Assembly Control", 397, 76) };
        foreach (var (name, x, y) in Tabs)
            if (y == 289 || group != "Defense" && (y == 375 || group == "Ballistic")) labels.Add(L(name, x, y));
        if (position == 0) labels.Add(L($"{Shelf.Count} types available", 1430, group == "Defense" ? 372 : 439));
        if (!trouble.Bare.Cover(Now))
        {
            var item = Shelf[position];
            var price = item.Price + (trouble.Priced.Cover(Now) ? 50 : 0);
            double y = trouble.Jumpy.Cover(Now) && looks % 2 == 0 ? 610 : 810;
            var title = $"ASSEMBLE {item.Button.ToUpperInvariant()} / $";
            if (trouble.Sales.Cover(Now))
            {
                // The game rounds to $10.
                var sale = (int)Math.Round(price * (100 - trouble.Discount) / 1000.0, MidpointRounding.AwayFromZero) * 10;
                labels.Add(L(title + sale.ToString("N0", CultureInfo.InvariantCulture) + (trouble.Wraps ? "" : $" -{trouble.Discount}%"), 1312, y));
                if (trouble.Wraps) labels.Add(L($"-{trouble.Discount}%", 1312, y + 22));
            }
            else labels.Add(L(title + price, 1312, y));
        }
        if (Now >= trouble.Drop + trouble.IdleAfter && Pending > 0)
            return new Menu(labels, null) { Reading = new Reading { Menu = true, Badge = $"STORAGE {Stored}/∞(+{Pending})", Queue = "ASSEMBLY QUEUE / IDLE" } };
        var storage = trouble.Dark.Cover(Now) ? null : trouble.Misread(stuck ?? real, Now);
        if (storage != null) shown = storage;
        return new Menu(labels, storage);
    }

    public bool Agree(Menu menu, Storage storage) => displayed is { } real && trouble.Agree(storage, real);
    void IRunObserver.Look(Menu? menu, Reading reading, int? own, bool trusted) 
    {
        if (reading.Storage != null) doubted = !trusted;
        Stress.Diary?.Invoke($"{Now:0.0} real {Stored}+{Pending} shown {reading.Storage} own {own} {(trusted ? "" : "not trusted")}{(menu is { Factory.Full: true } ? " FULL" : "")}");
    }
    void IRunObserver.Note(NoteKind kind, string text, int count) => Stress.Diary?.Invoke($"      {text}");
    public void VerifyRecipient(Pt point) => Step();

    public void Click(Pt point)
    {
        Step();
        Advance(0.15);
        Press(point, false);
    }

    public BuildPlace? Place(Menu menu)
    {
        Step();
        if (scene == null || !visible || trouble.Bare.Cover(Now) || Chosen is { } c && floor.Full(c)) return null;
        // The button may be halfway, which reads as nothing.
        BuildPlace? place = dice.Chance(0.1) ? null : scene.Place((stuck ?? new Storage(Stored, Pending)).Pending);
        Advance(0.08);
        return place;
    }

    private void PressFactory(FactoryScene scene, Pt point, bool rapid, bool buying)
    {
        var (hit, card) = scene.Hit(point, Pending);
        // While it jumps, the button is where the last picture showed it.
        if (hit == FactoryScene.Spot.Nothing && trouble.Jumpy.Cover(Now)) (hit, card) = scene.Hit(point, Pending == 0 ? 1 : 0);
        var units = hit switch { FactoryScene.Spot.Build => 1, FactoryScene.Spot.Five => 5, _ => 0 };
        if (hit == FactoryScene.Spot.Keep) ClicksKeep++;
        if (hit == FactoryScene.Spot.Card) scene.Selected = card!;
        // A click that was meant to order has to hit one of the two buttons.
        if (buying && units == 0) ClicksAstray++;
        if (units == 0) return;
        Clicks += units;
        if (Now >= trouble.Drop) ClicksLost += units;
        if (!visible) ClicksWhenHidden++;
        var item = Chosen!;
        if (floor.Room(item) < units + arriving.Count && Now < trouble.Drop && !Mixed && !(floor.Strict && scene.Factory.Shares(item))) ClicksWhenFull++;
        if (trouble.Priced.Cover(Now) && trouble.Priced.Cover(Now - 2)) ClicksTooDear++;
        if (rapid && trouble.Skips(Clicks)) return;
        if (unseen) BoughtUnseen += units;
        if (floor.Takes(item, units) == 0) { Refused += units; return; }
        for (var n = 0; n < units; n++)
        {
            lastArrival = Math.Max(Now + trouble.Lag(Now), arriving.Count > 0 ? lastArrival : 0);
            arriving.Enqueue((lastArrival, item));
        }
        Advance(0);
    }

    private void Press(Pt point, bool rapid, bool buying = false)
    {
        if (scene != null) { PressFactory(scene, point, rapid, buying); return; }
        foreach (var (name, x, y) in Tabs)
        {
            if (At(x, y) != point) continue;
            if (name == "Defense Rockets") group = "Defense";
            else if (name == "Attack Missiles") { if (group == "Defense") group = "Rockets"; }
            else if (name != "Standard") group = name;
            position = 0;
            return;
        }
        if (!new[] { 827.0, 627, 849, 649 }.Any(y => At(1312, y) == point)) return;
        Clicks++;
        if (Now >= trouble.Drop) ClicksLost++;
        if (!visible) ClicksWhenHidden++;
        if (Pending + arriving.Count >= Assembly.Capacity) ClicksWhenFull++;
        if (rapid && trouble.Skips(Clicks)) return;
        lastArrival = Math.Max(Now + trouble.Lag(Now), arriving.Count > 0 ? lastArrival : 0);
        arriving.Enqueue((lastArrival, Shelf[position]));
        Advance(0);
    }

    public void Burst(Pt point, int count, double gap, Action sent)
    {
        Step();
        // Judge doubt twice: by what the engine said, and by the numbers themselves.
        // Single clicks before the first burst only find out which number to start from.
        var (confirmed, unverified) = Books();
        var origin = (shown?.Total ?? 0) - confirmed;
        if (count == 1 && anchor == null) { if (doubted) ClicksInDoubt++; }
        else
        {
            var from = anchor ?? origin;
            if (scene == null || unverified == 0) anchor = from;
            if (doubted || origin < from || origin > from + unverified) ClicksInDoubt += count;
        }
        Advance(0.08);
        for (var n = 0; n < count; n++)
        {
            Step();
            Press(point, n > 0, true);
            Advance(Math.Max(0.018, Math.Min(gap, 0.045)));
            sent();
            MostOpen = Math.Max(MostOpen, Books().Unverified);
            if (n + 1 < count) Advance(gap);
        }
    }

    public void Scroll(int lines, Pt point)
    {
        Step();
        Advance(0.1);
        scene?.Scroll(lines);
        position = lines > 0 ? 0 : Math.Min(position + 1, Shelf.Count - 1);
    }

    public void Wait(double seconds)
    {
        Step();
        Advance(seconds);
        Flip();
    }
}

sealed class Plan
{
    public required List<Request> Orders;
    public Trouble Trouble = new();
    public List<Ammo> Queue = [];
    public int Stored = 52_092;
    /// <summary>Builds may take over 10% longer than recorded, so a full queue isn't promised.</summary>
    public bool Slow;
    /// <summary>A wrong number can hide a skipped click, which leaves the order a little short. That costs nothing.</summary>
    public bool MayFallShort;
    /// <summary>The same, but only by as many as the game had no room for.</summary>
    public bool MayHideRefusals;
    /// <summary>Items taken out of storage for real. If that happens during a click, it looks just like a skipped click, and as many are ordered again.</summary>
    public int Taken;
    /// <summary>Nothing here should stop the run.</summary>
    public bool MustFinish;
}

static class Stress
{
    /// <summary>The menu that is played. Null for the old Rocket Works.</summary>
    private static Factory? factory;
    public static Action<string>? Diary;
    public static IReadOnlyList<Ammo> Goods => factory?.Items ?? Catalog.Items;
    private static bool Shared(Ammo item) => factory?.Shares(item) == true;

    sealed record Outcome(Game Game, Exception? Ended, List<string> Faults);

    /// <summary>One order from start to stop, checked against the game's own books.</summary>
    static Outcome Play(Plan plan, long seed)
    {
        var (orders, trouble) = (plan.Orders, plan.Trouble);
        // Half the runs get a truthful second opinion, like the real app.
        if (seed % 2 == 0) trouble.Agree = (a, b) => a == b;
        var work = orders.Sum(o => o.Count * Time(o.Item)) + plan.Queue.Sum(Time);
        var clear = new[] { trouble.Dark, trouble.Hidden, trouble.Frozen, trouble.Bare, trouble.Priced, trouble.Jumpy, trouble.Sales }
            .SelectMany(s => s).Select(s => s.To).Where(t => t < 1e6).DefaultIfEmpty(0).Max();
        // Generous. A run still going after this will never end.
        var limit = work * Math.Max(2, trouble.Pace.High * 2) + clear + 6 * 3600;
        var game = new Game(trouble, plan.Stored, plan.Queue, seed, orders[0].Item.VisibleOnly ? orders[0].Item.Group : "Rockets", limit,
            factory, seed % 3 == 0 ? orders[0].Item : null, seed % 5 == 0);
        game.Mixed = orders.Select(o => Shared(o.Item)).Distinct().Count() > 1 || factory == Factory.Rocket && plan.Queue.Count >= 10;
        var engine = new Assembly(game, factory) { Observer = game };
        game.Books = () => (engine.Confirmed, engine.UnverifiedCount);
        Exception? ended = null;
        try { engine.Run(orders); } catch (Exception e) when (e is Halt or Endless or Interrupted) { ended = e; }
        var over = game.Now;
        game.Finish();

        var faults = new List<string>();
        var asked = orders.Sum(o => o.Count);
        if (ended is Endless) faults.Add("never ended");
        if (plan.MustFinish && ended != null) faults.Add($"stopped at {over:0} s: {ended.Message}");
        foreach (var (item, count) in orders)
            if (game.Accepted.Count(a => a == item) is var made && made > count + plan.Taken) faults.Add($"ordered {made - count} too many of {count} x {item.Name}");
        var places = game.Accepted.Select(made => orders.FindIndex(o => o.Item == made)).ToList();
        if (places.Count(p => p == -1) > game.BoughtUnseen) faults.Add("ordered an item that wasn't asked for");
        // The two kinds of ammo run alongside each other, each in its own order.
        foreach (var kind in new[] { true, false })
        {
            var own = places.Where(p => p >= 0 && Shared(orders[p].Item) == kind).ToList();
            if (game.BoughtUnseen == 0 && own.Zip(own.Skip(1)).Any(p => p.First > p.Second)) faults.Add("ordered items in the wrong order");
        }
        if (game.ClicksWhenFull > 0 && !plan.Slow) faults.Add($"{game.ClicksWhenFull} clicks at a full queue");
        if (game.ClicksInDoubt > 0) faults.Add($"{game.ClicksInDoubt} clicks while the counters contradicted the count");
        if (game.ClicksWhenHidden > 0) faults.Add($"{game.ClicksWhenHidden} clicks on a hidden menu");
        if (game.MostOpen > Assembly.Capacity) faults.Add($"{game.MostOpen} clicks without a receipt");
        if (game.LostQueue is { } lost && ended != null)
        {
            // With an empty queue there is nothing to contradict, so only the missing receipt shows it.
            var cause = (ended as Halt)?.Cause;
            // The factory's own sign of a lost server isn't known, so there only Roblox's message is certain.
            var unclear = factory != null && trouble.MessageAfter > 50;
            if (cause != Cause.Connection && !(cause == Cause.Receipt && lost == 0 && trouble.MessageAfter >= 50)
                && !(unclear && cause is Cause.Receipt or Cause.Stalled or Cause.Storage or Cause.Counters)) faults.Add($"lost the server with {lost} queued, but said {cause}");
            var late = over - trouble.Drop;
            if (lost > 0 && !(factory != null && trouble.MessageAfter >= 50) && late > Math.Min(trouble.IdleAfter + Assembly.FrozenTime, trouble.MessageAfter) + 30) faults.Add($"took {late:0} s to notice the lost server");
        }
        // The button drops when the queue runs dry. While the numbers are unreadable, a whole refill can miss,
        // and when an event builds items faster than they are clicked, more than one. That costs nothing.
        if (game.ClicksAstray > 2 * (Assembly.Capacity + Places.Extra) && trouble.Flips.Count == 0) faults.Add($"{game.ClicksAstray} ordering clicks missed the buttons");
        if (game.ClicksKeep > 0) faults.Add($"{game.ClicksKeep} clicks on AUTO KEEP");
        if (game.ClicksTooDear > 0) faults.Add($"{game.ClicksTooDear} clicks above the limit");
        var left = engine.Remaining.Values.Sum(int.Parse);
        if (left + engine.Confirmed + engine.UnverifiedCount != asked) faults.Add($"{left} left + {engine.Confirmed} confirmed + {engine.UnverifiedCount} unverified isn't {asked}");
        if (game.ClicksAstray == 0 && game.Clicks < engine.Confirmed + engine.UnverifiedCount) faults.Add("counted clicks that were never sent");
        if (ended == null && game.Accepted.Count != asked && !(plan.MayFallShort && game.Accepted.Count < asked)
            && !(plan.MayHideRefusals && asked > game.Accepted.Count && asked - game.Accepted.Count <= game.Refused)
            && !(plan.Taken > 0 && game.Accepted.Count > asked && game.Accepted.Count <= asked + plan.Taken)) faults.Add($"said it finished with {game.Accepted.Count} of {asked}");
        return new Outcome(game, ended, faults);
    }

    static double Time(Ammo item) => item.Seconds > 0 ? item.Seconds : Assembly.Slowest;

    // MARK: Ingredients

    static Ammo Item(string name) => Goods.FirstOrDefault(i => i.Name == name) ?? Goods.First(i => i.Seconds > 0);
    static List<Request> Order(Dice dice, int least = 1, int types = 4, int most = 70) =>
        dice.Shuffled().Take(dice.Pick(least, types)).Select(i => new Request(i, dice.Pick(1, most))).ToList();
    static List<Ammo> Backlog(Dice dice) => !dice.Chance(0.6) ? [] :
        Enumerable.Range(0, dice.Of(1, 2, 5, 40, Assembly.Capacity - 1, Assembly.Capacity)).Select(_ => dice.Chance(0.2) ? Game.Extra : dice.Item()).ToList();
    static List<Span> Spells(Dice dice, int low, int high, double longest, double from = 5, double within = 900, double shortest = 1) =>
        Enumerable.Range(0, dice.Pick(low, high)).Select(_ => { var start = dice.Pick(from, within); return new Span(start, start + dice.Pick(shortest, longest)); }).ToList();

    /// <summary>Digits that look alike in the game's font.</summary>
    static readonly string[] Twins = ["86", "74", "73", "85", "19", "63", "58", "12", "36", "84"];

    static int Swapped(int number, int place, int choice)
    {
        var digits = number.ToString().ToCharArray();
        var at = digits.Length - 1 - place;
        if (at < 0) return number;
        digits[at] = Twins[digits[at] - '0'][choice % 2];
        return int.Parse(digits);
    }

    /// <summary>The same number is always misread the same way, for as long as it's on screen.</summary>
    static Func<Storage, double, Storage?> Sticky(long seed, double rate, int places = 4) => (real, _) =>
    {
        var dice = new Dice(seed * 1_000_003 + real.Stored);
        return dice.Chance(rate) ? real with { Stored = Swapped(real.Stored, dice.Pick(0, places), dice.Pick(0, 1)) } : real;
    };

    /// <summary>Every look may misread a digit or fail, whatever the number.</summary>
    static Func<Storage, double, Storage?> Flicker(long seed, double wrong, double blank = 0) => (real, time) =>
    {
        var dice = new Dice(seed * 7_919 + (long)(time * 1000));
        if (dice.Chance(blank)) return null;
        return dice.Chance(wrong) ? real with { Stored = Swapped(real.Stored, dice.Pick(0, 4), dice.Pick(0, 1)) } : real;
    };

    static Func<int, bool> Skipping(long seed, double rate) => click => new Dice(seed * 31 + click).Chance(rate);

    static readonly (double, double) Honest = (0.6, 1.1);
    static readonly List<Span> Forever = [new Span(0, double.MaxValue)];

    // MARK: Scenarios. A negative number of runs is for the factory menu only.

    static readonly (string Name, int Runs, Func<int, Dice, Plan> Make)[] Scenarios =
    [
        ("clean screen, skipped clicks", 60, (seed, dice) => new Plan { Orders = Order(dice), Queue = Backlog(dice), MustFinish = true,
            Trouble = new() { Pace = Honest, Skips = Skipping(seed, dice.Pick(0.0, 0.5)) } }),
        ("one to 5,000 items", 7, (seed, dice) => new Plan { Orders = [new(dice.Item(), new[] { 1, 2, Assembly.Capacity - 1, Assembly.Capacity, Assembly.Capacity + 1, 1000, 5000 }[seed % 7])], MustFinish = true,
            Trouble = new() { Dark = Spells(dice, 0, 20, 60, within: 10_000) } }),
        ("counters unreadable for seconds to hours", 80, (seed, dice) => new Plan { Orders = Order(dice), Queue = Backlog(dice),
            Trouble = new() { Pace = Honest, Dark = Spells(dice, 1, 6, dice.Of(5.0, 60, 600, 7200)), Skips = Skipping(seed, dice.Of(0, 0.1, 0.4)) } }),
        ("menu covered for seconds to hours", 60, (_, dice) => new Plan { Orders = Order(dice), Queue = Backlog(dice),
            Trouble = new() { Pace = Honest, Hidden = Spells(dice, 1, 6, dice.Of(5.0, 60, 600, 7200), from: 0) } }),
        ("misread digits that change every look", 60, (seed, dice) => new Plan { Orders = Order(dice), Queue = Backlog(dice), MayFallShort = true,
            Trouble = new() { Pace = Honest, Skips = Skipping(seed, dice.Of(0, 0.2)), Misread = Flicker(seed, dice.Pick(0.01, 0.3), dice.Pick(0.0, 0.3)) } }),
        ("misread digits that stay with the number", 120, (seed, dice) => new Plan { Orders = Order(dice), Queue = Backlog(dice), MayFallShort = true,
            Trouble = new() { Pace = Honest, Skips = Skipping(seed, dice.Of(0, 0.2)), Misread = Sticky(seed, dice.Pick(0.02, 0.3)) } }),
        ("wrong number that fits, slow items", 150, (seed, dice) => new Plan
        {
            Orders = [new(dice.Of(Goods.Where(i => i.Seconds > 10).ToArray()), dice.Pick(20, 60))], Stored = dice.Pick(50_000, 59_999),
            Trouble = new() { Misread = Sticky(seed, 0.25, 0), Dark = Spells(dice, 2, 8, 400, shortest: 20) },
        }),
        ("first number misread", 150, (_, dice) =>
        {
            var plan = new Plan { Orders = Order(dice, 1, 2), Queue = dice.Chance(0.5) ? [] : Backlog(dice), Stored = dice.Pick(50_000, 59_999) };
            int first = plan.Stored, choice = dice.Pick(0, 1), place = dice.Pick(0, 1);
            plan.Trouble.Misread = (real, _) => real.Stored == first ? real with { Stored = Swapped(first, place, choice) } : real;
            if (dice.Chance(0.5)) plan.Trouble.Dark = [new Span(6, dice.Pick(10.0, 40))];
            return plan;
        }),
        ("tens digit misread for a while", 60, (_, dice) =>
        {
            int digit = dice.Pick(0, 9), choice = dice.Pick(0, 1);
            return new Plan { Orders = Order(dice, 1, 2), Stored = dice.Pick(50_000, 59_999), Trouble = new()
                { Misread = (real, _) => real.Stored / 10 % 10 == digit ? real with { Stored = Swapped(real.Stored, 1, choice) } : real } };
        }),
        ("total jumps up or down", 60, (seed, dice) =>
        {
            // A total that goes up by one for good, just as the game takes three of five, looks like four of five.
            var plan = new Plan { Orders = Order(dice), Queue = Backlog(dice), MayHideRefusals = true };
            var jumps = Spells(dice, 1, 4, dice.Of(5.0, 100, 100_000));
            var by = dice.Of(-1000, -40, -3, -1, 1, 3, 40, 1000);
            plan.Trouble.Misread = (real, time) => jumps.Cover(time) ? real with { Stored = real.Stored + by } : real;
            // A real change looks the same whichever way it's read.
            if (seed % 4 == 1) (plan.Trouble.Agree, plan.Taken) = ((_, _) => true, by is -1 or -3 ? -by : 0);
            return plan;
        }),
        ("queue count misread in both lines", 60, (seed, dice) => new Plan { Orders = Order(dice), Queue = Backlog(dice), Trouble = new()
        {
            Pace = Honest,
            Misread = (real, time) =>
            {
                // The two lines have to agree, so they'd have to be wrong in the same way.
                var roll = new Dice(seed * 7_919L + (long)(time * 1000));
                return real.Pending > 2 && roll.Chance(0.05) ? real with { Pending = Math.Clamp(Swapped(real.Pending, roll.Pick(0, 1), roll.Pick(0, 1)), 3, 99) } : real;
            },
        } }),
        ("game stalls, clicks land when it wakes", 150, (_, dice) =>
        {
            var stalls = Spells(dice, 1, 12, 20, from: 3, within: 300);
            return new Plan { Orders = Order(dice), Queue = Backlog(dice), Trouble = new()
                { Frozen = stalls, Lag = time => stalls.Where(s => time >= s.From && time <= s.To).Select(s => s.To - time).DefaultIfEmpty(0).Max() } };
        }),
        ("clicks land up to 5 s late", 60, (seed, dice) =>
        {
            var most = dice.Pick(0.1, 5);
            return new Plan { Orders = Order(dice), Queue = Backlog(dice), Trouble = new()
                { Lag = time => new Dice(seed + (long)(time * 100)).Pick(0, most), Dark = Spells(dice, 0, 4, 60) } };
        }),
        ("button covered, moved or repriced", 80, (seed, dice) =>
        {
            var plan = new Plan { Orders = Order(dice), Queue = Backlog(dice) };
            var spans = Spells(dice, 1, 5, dice.Of(3, 30, 300, 1e6));
            if (seed % 3 == 0) plan.Trouble.Bare = spans; else if (seed % 3 == 1) plan.Trouble.Priced = spans; else plan.Trouble.Jumpy = spans;
            return plan;
        }),
        ("sales and faster builds come and go", 120, (seed, dice) =>
        {
            var plan = new Plan { Orders = Order(dice, most: 400), Queue = Backlog(dice), MustFinish = true };
            var t = plan.Trouble;
            t.Sales = Spells(dice, 1, 6, dice.Of(30, 300, 1e6), from: 0);
            t.Rushes = seed % 3 == 0 ? Spells(dice, 1, 4, 900, from: 0) : seed % 3 == 1 ? t.Sales : [];
            (t.Discount, t.Wraps, t.Dark) = (dice.Of(10, 25, 30, 50, 75), dice.Chance(0.5), Spells(dice, 0, 2, 30));
            return plan;
        }),
        ("sale, then a price that doesn't add up", 40, (_, dice) => new Plan { Orders = Order(dice), Queue = Backlog(dice),
            Trouble = new() { Sales = Forever, Priced = Spells(dice, 1, 3, dice.Of(30, 1e6), from: 0), Wraps = dice.Chance(0.5) } }),
        ("skipped click, nothing readable until the queue is empty", 40, (seed, dice) =>
        {
            var all = dice.Chance(0.5);
            // Nothing is being built any more, so only a second way of reading can prove it.
            var plan = new Plan { Orders = [new(Item("IRIS-T SLM Missile"), all ? 20 : 300)], MustFinish = seed % 2 == 0 };
            plan.Trouble.Skips = click => click == 10;
            // Once everything is sent, the app waits a minute for the numbers. The factories build 20 of these sooner.
            List<Span> gone = [new Span(dice.Pick(11.0, 14), dice.Pick(45.0, !all ? 300 : factory == null ? 95 : 70))];
            if (dice.Chance(0.5)) plan.Trouble.Dark = gone; else plan.Trouble.Hidden = gone;
            return plan;
        }),
        ("counters back right after a refill without them", 40, (_, dice) =>
        {
            var plan = new Plan { Orders = [new(Item("IRIS-T SLM Missile"), dice.Of(35, 40, 500))], MustFinish = true };
            var back = false;
            plan.Trouble.Skips = click => { back = back || click >= (factory == null ? 34 : 30); return click == 10; };
            plan.Trouble.Misread = (real, time) => time > (factory == null ? 20 : 60) && !back ? null : real;
            var late = dice.Pick(0.2, 4);
            plan.Trouble.Lag = time => time > (factory == null ? 25 : 65) ? late : 0;
            return plan;
        }),
        ("button jumps about at a refill", 20, (_, dice) =>
        {
            var item = dice.Of(Goods.Where(i => i.Seconds > 0).ToArray());
            var refill = item.Seconds * 21;
            return new Plan { Orders = [new(item, 150)], MustFinish = true, Trouble = new() { Jumpy = [new Span(refill, refill + dice.Pick(60.0, 200))] } };
        }),
        ("tabs switch by themselves", 60, (_, dice) => new Plan { Orders = Order(dice), Queue = Backlog(dice), Trouble = new()
            { Flips = Enumerable.Range(0, dice.Pick(1, 12)).Select(_ => dice.Pick(1.0, 600)).ToList(), Dark = Spells(dice, 0, 3, 60) } }),
        ("slow game", 60, (_, dice) => new Plan { Orders = Order(dice), Queue = Backlog(dice), Slow = true,
            Trouble = new() { Pace = (1, dice.Pick(1.2, 4)), Dark = Spells(dice, 0, 4, 300) } }),
        ("screen readable only now and then", 80, (seed, dice) => new Plan { Orders = Order(dice), Queue = Backlog(dice),
            Trouble = new() { Skips = Skipping(seed, dice.Of(0, 0.2)), Misread = Flicker(seed, 0, dice.Pick(0.6, 0.97)) } }),
        ("one look in seven readable", 20, (seed, dice) =>
        {
            var looks = 0;
            return new Plan { Orders = Order(dice), Queue = Backlog(dice), Trouble = new()
                { Skips = Skipping(seed, 0.3), Misread = (real, _) => ++looks < 8 || looks % 7 == 0 ? real : null } };
        }),
        ("last number flickers for good", 20, (seed, dice) =>
        {
            var from = dice.Pick(10.0, 60);
            var looks = 0;
            return new Plan { Orders = Order(dice), MayFallShort = true, Trouble = new()
                { Skips = Skipping(seed, 0.4), Misread = (real, time) => { looks++; return time > from ? real with { Stored = real.Stored + looks % 2 } : real; } } };
        }),
        ("item without a known build time", 40, (seed, dice) => new Plan { Orders = [new(factory == null ? Game.Extra : dice.Of(Goods.Where(i => i.Seconds == 0).ToArray()), dice.Pick(1, 150)),
                .. Order(dice, 1, 2).Where(o => factory == null || o.Item.Seconds > 0)], Queue = Backlog(dice),
            Trouble = new() { Dark = Spells(dice, 0, 4, 600), Skips = Skipping(seed, 0.1) } }),
        ("screen never comes back", 60, (seed, dice) =>
        {
            var plan = new Plan { Orders = Order(dice, most: 1500), Queue = Backlog(dice) };
            List<Span> gone = [new Span(dice.Pick(0.0, 400), double.MaxValue)];
            if (seed % 4 == 0) plan.Trouble.Dark = gone; else if (seed % 4 == 1) plan.Trouble.Hidden = gone;
            else if (seed % 4 == 2) plan.Trouble.Bare = gone; else plan.Trouble.Frozen = gone;
            return plan;
        }),
        ("server gone, queue frozen", 150, (seed, dice) => new Plan { Orders = Order(dice, most: 1500), Queue = Backlog(dice), Trouble = new()
        {
            Pace = Honest, Drop = dice.Pick(2.0, 900), IdleAfter = dice.Pick(0.0, 30), MessageAfter = dice.Chance(0.6) ? dice.Pick(0.0, 600) : double.PositiveInfinity,
            Dark = Spells(dice, 0, 2, 20), Skips = Skipping(seed, dice.Of(0, 0.1)),
        } }),
        ("the event builds everything in a moment", -150, (seed, dice) => new Plan { Orders = Order(dice, most: 200), Queue = Backlog(dice), MustFinish = true,
            Trouble = new() { Pace = (0.05, 0.25), Skips = Skipping(seed, dice.Of(0, 0.1)), Lag = _ => 0.2, Look = 0.9 } }),
        ("the two numbers are a moment apart", -150, (seed, dice) =>
        {
            Storage? before = null;
            return new Plan { Orders = Order(dice), Queue = Backlog(dice), MustFinish = true, Trouble = new() { Skips = Skipping(seed, dice.Of(0, 0.1)), Misread = (real, _) =>
            {
                var old = before;
                before = real;
                // Storage counts the finished item while the queue still shows it.
                return old is { } o && real.Stored > o.Stored && real.Pending < o.Pending && real.Stored % 3 == 0 ? real with { Pending = Math.Min(Assembly.Capacity, real.Pending + 1) } : real;
            } } };
        }),
        ("everything at once", 300, (seed, dice) =>
        {
            var plan = new Plan { Orders = Order(dice), Queue = Backlog(dice), Stored = dice.Pick(100, 99_999), MayFallShort = true };
            var longest = dice.Of(5.0, 60, 1000, 7200);
            var late = dice.Pick(0.0, 3);
            // The first counters are right. Misread ones have their own scenario.
            var misread = Flicker(seed, dice.Of(0, 0.02, 0.1), dice.Of(0, 0.1, 0.5));
            plan.Trouble = new()
            {
                Look = dice.Pick(0.2, 1.5), Pace = Honest, Dark = Spells(dice, 0, 5, longest), Hidden = Spells(dice, 0, 3, longest), Bare = Spells(dice, 0, 2, 10),
                Jumpy = Spells(dice, 0, 2, 10), Flips = Enumerable.Range(0, dice.Pick(0, 3)).Select(_ => dice.Pick(1.0, 600)).ToList(),
                Skips = Skipping(seed, dice.Of(0, 0.1, 0.3)), Lag = _ => late, Misread = (real, time) => time < 5 ? real : misread(real, time),
            };
            return plan;
        }),
    ];

    /// <summary>Plays the old Rocket Works, or a factory with its usual queue.</summary>
    public static void Run(Action<bool, string> check, int first = 1, Factory? menu = null)
    {
        factory = menu;
        (Places.Limit, Places.Extra) = menu == null ? (63, 0) : (menu.UsualLimit + menu.Lines, menu == Factory.Rocket ? Factory.Munitions.UsualLimit + 1 : 0);
        try { Run(check, first); }
        finally { (factory, Places.Limit, Places.Extra) = (null, 63, 0); }
    }

    private static void Run(Action<bool, string> check, int first)
    {
        var played = 0;
        void Report(string name, int count, Func<int, Outcome> make)
        {
            // Every run has its own game and dice, so they can go on side by side.
            var outcomes = new Outcome[count];
            Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, n => outcomes[n] = make(n));
            played += count;
            var ends = outcomes.GroupBy(o => o.Ended is Halt h ? h.Cause.ToString() : o.Ended?.GetType().Name ?? "Finished").OrderByDescending(g => g.Count());
            Console.WriteLine($"  {name}: {string.Join(", ", ends.Select(g => $"{g.Count()} {g.Key}"))}");
            var bad = outcomes.Select((o, n) => (o, n)).Where(p => p.o.Faults.Count > 0).ToList();
            foreach (var (o, n) in bad.Take(4)) check(false, $"{name}, seed {first + n}: {string.Join("; ", o.Faults)}");
            if (bad.Count > 4) check(false, $"{name}: and {bad.Count - 4} more");
        }
        if (Environment.GetEnvironmentVariable("ONLY") is { } only)
        {
            // One run of one scenario, with its diary.
            var (_, _, one) = Scenarios.First(s => s.Name.Contains(only));
            Diary = Console.WriteLine;
            var outcome = Play(one(first, new Dice(first)), first);
            Console.WriteLine($"{outcome.Ended?.Message ?? "Finished"} {string.Join("; ", outcome.Faults)}");
            return;
        }
        foreach (var (name, runs, make) in Scenarios)
            if (runs > 0 || factory != null) Report(name, Math.Abs(runs), n => Play(make(first + n, new Dice(first + n)), first + n));

        // End one eventful run at each of its driver calls in turn.
        Plan Eventful(int stop) => new()
        {
            Orders = [new(Item("Hydra 70"), 70), new(Goods.FirstOrDefault(i => i.Name == "PAC-3") ?? Goods.Last(i => i.Seconds > 0), 40)],
            Trouble = new() { Skips = Skipping(first, 0.2), Dark = [new(12, 30), new(60, 120)], Hidden = [new(40, 45)], StopAt = stop },
        };
        Report("stop at every step", Play(Eventful(int.MaxValue), first).Game.Calls, n => Play(Eventful(n + 1), first));

        // A menu check may never click, whatever it sees.
        for (var n = 0; n < 40; n++)
        {
            var dice = new Dice(first + n);
            var game = new Game(new Trouble { Dark = Spells(dice, 0, 2, 60, 0, 20), Hidden = Spells(dice, 0, 2, 60, 0, 20), Misread = Flicker(first + n, 0.2, 0.2) },
                52_092, Backlog(dice), first + n, dice.Of("Rockets", "On screen"), 3600, factory);
            try { new Assembly(game, factory).Check(); } catch (Halt) { }
            check(game.Clicks == 0, $"a menu check clicked with seed {first + n}");
        }
        Console.WriteLine($"Stress done for {factory?.Title ?? "Rocket Works"}, {played} runs from seed {first}");
    }
}
