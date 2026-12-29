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

/// <summary>Build time for work shared by the game's two assembly lines.</summary>
public static class BuildTime
{
    public static double Estimate(IReadOnlyCollection<Request> orders) => orders.Count == 0 ? 0 :
        Math.Max(orders.Sum(o => o.Count * o.Item.Seconds) / 2, orders.Max(o => o.Item.Seconds));

    public static string Text(double seconds)
    {
        var s = (long)Math.Ceiling(Math.Round(seconds, 6));
        if (s < 60) return $"{s} s";
        if (s < 3600) return s % 60 == 0 ? $"{s / 60} min" : $"{s / 60} min {s % 60} s";
        var m = s % 3600 / 60;
        return m == 0 ? $"{s / 3600} h" : $"{s / 3600} h {m} min";
    }
}
