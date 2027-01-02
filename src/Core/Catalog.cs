using System.Globalization;

namespace AssemblyDesk;

public sealed record Ammo(string Group, string Name, int Price, double Seconds, string Button)
{
    public Ammo(string group, string name, int price, double seconds) : this(group, name, price, seconds, name) { }
    public bool VisibleOnly => Group == "On screen";
    public string Id => Group + "/" + Button;
}

public sealed record Request(Ammo Item, int Count)
{
    public static int? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        if (!text.All(char.IsAsciiDigit)) return null;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= 999_999 ? n : null;
    }

    public static List<Request>? Plan(IReadOnlyDictionary<string, string> amounts, IEnumerable<Ammo>? items = null)
    {
        var orders = new List<Request>();
        foreach (var item in items ?? Catalog.Items)
        {
            if (Parse(amounts.GetValueOrDefault(item.Id)) is not { } n) return null;
            if (n > 0) orders.Add(new Request(item, n));
        }
        return orders;
    }
}

/// <summary>The order in which items are made. Holds item ids.</summary>
public sealed class Sequence
{
    private readonly List<string> ids = [];
    public IReadOnlyList<string> Ids => ids;

    private static bool Wanted(IReadOnlyDictionary<string, string> amounts, string id) => Request.Parse(amounts.GetValueOrDefault(id)) != 0;

    /// <summary>New items go last. Clearing a quantity to retype it keeps the item's place.</summary>
    public void Update(IReadOnlyDictionary<string, string> amounts, IEnumerable<Ammo> items) =>
        ids.AddRange(items.Select(i => i.Id).Where(id => !ids.Contains(id) && Wanted(amounts, id)).ToList());

    public void Remove(string id) => ids.Remove(id);
    public void Clear() => ids.Clear();
    /// <summary>Forget items that are no longer part of the order.</summary>
    public void Trim(IReadOnlyDictionary<string, string> amounts) => ids.RemoveAll(id => !Wanted(amounts, id));

    /// <summary>A scanned extra always comes first, because its button must be visible at Start.</summary>
    public List<Ammo> Sorted(IEnumerable<Ammo> items) => items
        .OrderBy(i => i.VisibleOnly ? -1 : ids.IndexOf(i.Id) is var n && n >= 0 ? n : ids.Count).ToList();

    /// <summary>Swap an item with its neighbor in the visible list.</summary>
    public void Move(IReadOnlyList<Ammo> visible, int index, int step)
    {
        var to = index + step;
        if (index < 0 || index >= visible.Count || to < 0 || to >= visible.Count || visible[index].VisibleOnly || visible[to].VisibleOnly) return;
        var shown = visible.Select(i => i.Id).ToList();
        (shown[index], shown[to]) = (shown[to], shown[index]);
        var rest = ids.Where(id => !shown.Contains(id)).ToList();
        ids.Clear();
        ids.AddRange(shown.Concat(rest));
    }
}

public static class Catalog
{
    // Button text, game cash and build times as shown in the supplied recording.
    public static readonly IReadOnlyList<Ammo> Items =
    [
        new("Rockets", "Hydra 70", 300, 2.2),
        new("Rockets", "Grad 9M22U", 2250, 3.3, "Grad"),
        new("Rockets", "Fajr-5", 3500, 3.9),
        new("Ballistic", "Scud-B", 15000, 5),
        new("Ballistic", "Fateh-110", 22500, 5.5),
        new("Ballistic", "Cluster Missile", 30000, 6.1),
        new("Ballistic", "Anti-Radiation Missile", 26250, 5.5),
        new("Ballistic", "Zolfaghar", 41250, 7.7),
        new("Cruise", "Tomahawk", 26250, 6.6),
        new("Cruise", "Kalibr", 33750, 6.6),
        new("Cruise", "Stealth Cruise", 45000, 7.7),
        new("Cruise", "Supersonic Cruise", 225000, 15.4),
        new("Drones", "Shahed-136", 1200, 4.4),
        new("Drones", "Shahed-238", 2200, 5.5),
        new("Drones", "FPV Drone", 450, 1.7),
        new("Drones", "Vulture-X", 30000, 22),
        new("Drones", "Lancet", 900, 3.3),
        new("Drones", "MQ-9 Reaper", 32000, 16.5),
        new("Defense", "Ground Interceptor", 1200, 2.2, "Interceptor"),
        new("Defense", "PAC-3", 3750, 2.8),
        new("Defense", "THAAD Interceptor", 9400, 4.4),
        new("Defense", "S-500 Interceptor", 23500, 6.6),
        new("Defense", "S-400 Interceptor", 9400, 4.4),
        new("Defense", "AMRAAM-ER", 3100, 2.2),
        new("Defense", "IRIS-T SLM Missile", 7800, 3.3),
        new("Defense", "Stunner Missile", 8600, 3.9),
        new("Defense", "GBI Interceptor", 750000, 49.5),
        new("Defense", "Arrow 3 Interceptor", 156000, 11),
        new("Defense", "Tamir", 800, 1.1),
    ];
}

/// <summary>How many items the game queues at once, counting the ones being built. The planner shows the waiting
/// ones only, like the game does. Upgrades raise it, so the user can change it. The planner sets it, and never during a run.</summary>
public static class Places
{
    public const int Least = 5, Most = 199;
    public static int Limit { get; set; } = 63;
    /// <summary>The Munitions Factory's own queue. In the Rocket Factory these places come on top of the
    /// limit, but only for ammo that both factories make.</summary>
    public static int Extra { get; set; }

    /// <summary>The limit to use for what the user typed, if it makes sense.</summary>
    public static int? Parse(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= Least and <= Most ? n : null;
}

/// <summary>Build time for work shared by the game's assembly lines.</summary>
public static class BuildTime
{
    /// <summary>The lists have the times from before the upgrades in the game. Since January 2027 a normal line takes 70% of that.</summary>
    public const double Upgrades = 0.7;
    /// <summary>The Munitions Factory's line is twice as fast.</summary>
    public const double Fast = 2;

    /// <summary>What the game shows under BUILDS IN. For ammo that both factories make, that is the faster line.</summary>
    public static double Shown(Ammo item, Factory factory)
    {
        var normal = item.Seconds * Upgrades;
        return Math.Round((factory == Factory.Munitions || factory.Shares(item) ? normal / Fast : normal) * 10, MidpointRounding.AwayFromZero) / 10;
    }

    /// <summary>Time until the orders and the items that are queued already are built. Plays the two kinds of lines
    /// with their places in the queue, because ammo in the Munitions Factory's places only gets that one line.
    /// Without a factory it's the old Rocket Works.</summary>
    public static double Estimate(IReadOnlyCollection<Request> orders, Factory? factory = null, IReadOnlyCollection<Ammo>? queued = null)
    {
        static double Work(IEnumerable<Request> part) => part.Sum(o => o.Count * o.Item.Seconds);
        queued ??= [];
        var waiting = queued.Sum(i => i.Seconds);
        if (factory == null) return Math.Max((waiting + Work(orders)) / 2, orders.Select(o => o.Item.Seconds).DefaultIfEmpty(0).Max());
        if (factory == Factory.Munitions) return (waiting + Work(orders)) * Upgrades / Fast;

        // A long order is the same all the way, so play the start and the end, and add the middle.
        var share = Math.Min(1, 2000.0 / Math.Max(orders.Sum(o => o.Count), 1));
        var played = orders.Select(o => o with { Count = Math.Min(o.Count, Math.Max(1, (int)(o.Count * share))) }).ToList();
        var rest = orders.Zip(played, (all, some) => all with { Count = all.Count - some.Count }).ToList();
        var middle = Math.Max(Work(rest) / (factory.Lines + Fast), Work(rest.Where(o => !factory.Shares(o.Item))) / factory.Lines);

        Queue<double> Left(bool shared) => new(played.Where(o => factory.Shares(o.Item) == shared).SelectMany(o => Enumerable.Repeat(o.Item.Seconds, o.Count)));
        Queue<double> both = Left(true), normal = Left(false);
        int ownPlaces = Math.Max(Places.Limit, factory.Lines), extraPlaces = Math.Max(Places.Extra, 1);
        // When each item will be finished, for the normal lines and for the fast one.
        List<double> own = [], extra = [];
        var ownLines = new double[factory.Lines];
        double fastLine = 0, now = 0;
        var turn = false;
        void AddExtra(double seconds)
        {
            fastLine = Math.Max(fastLine, now) + seconds / Fast;
            extra.Add(fastLine);
        }
        void AddOwn(double seconds)
        {
            var line = Array.IndexOf(ownLines, ownLines.Min());
            ownLines[line] = Math.Max(ownLines[line], now) + seconds;
            own.Add(ownLines[line]);
        }
        foreach (var item in queued) { if (factory.Shares(item) && extra.Count < extraPlaces) AddExtra(item.Seconds); else AddOwn(item.Seconds); }
        while (true)
        {
            while (extra.Count < extraPlaces && both.TryDequeue(out var next)) AddExtra(next);
            // The rest of the shared ammo takes turns with the other for the normal places.
            while (own.Count < ownPlaces)
            {
                turn = !turn;
                if (!(turn ? normal : both).TryDequeue(out var next) && !(turn ? both : normal).TryDequeue(out next)) break;
                AddOwn(next);
            }
            if (both.Count + normal.Count == 0 || own.Count + extra.Count == 0) break;
            now = Math.Min(own.DefaultIfEmpty(double.MaxValue).Min(), extra.DefaultIfEmpty(double.MaxValue).Min());
            own.RemoveAll(e => e <= now);
            extra.RemoveAll(e => e <= now);
        }
        return (Math.Max(ownLines.Max(), fastLine) + middle) * Upgrades;
    }

    public static string Text(double seconds)
    {
        var s = (long)Math.Ceiling(Math.Round(seconds, 6));
        if (s < 60) return $"{s} s";
        if (s < 3600) return s % 60 == 0 ? $"{s / 60} min" : $"{s / 60} min {s % 60} s";
        var m = s % 3600 / 60;
        return m == 0 ? $"{s / 3600} h" : $"{s / 3600} h {m} min";
    }
}
