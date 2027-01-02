namespace AssemblyDesk;

/// <summary>The game has two buildings. They share the storage number, but each has
/// its own queue and makes its own selection of ammo.</summary>
public sealed class Factory
{
    public static readonly Factory Rocket = new()
    {
        Id = "rocket", Title = "Rocket Factory", TitleX = 250, TitleWidth = 428, Lines = 2, UsualLimit = 78,
        Rail = ["ROCKETS", "BALLISTIC", "HYPERSONIC", "CRUISE", "DRONES", "DEFENSE", "NUCLEAR", "UPGRADES"],
        Items = FactoryCatalog.Items,
    };
    public static readonly Factory Munitions = new()
    {
        Id = "munitions", Title = "Munitions Factory", TitleX = 292, TitleWidth = 513, Lines = 1, UsualLimit = 39,
        Rail = ["BALLISTIC", "HYPERSONIC", "CRUISE", "DRONES", "DEFENSE", "NUCLEAR", "UPGRADES"],
        Items = FactoryCatalog.Items.Where(i => i.Group is "Ballistic" or "Hypersonic" or "Cruise" or "Nuclear" ||
            i.Name is "Shahed-238" or "Vulture-X" or "MQ-9 Reaper" or "S-500 Interceptor" or "Arrow 3 Interceptor" or "GBI Interceptor").ToList(),
    };
    public static readonly IReadOnlyList<Factory> All = [Rocket, Munitions];

    private static readonly HashSet<string> Both = Munitions.Items.Select(i => i.Id).ToHashSet();

    private Factory() { }
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Key => LabelBox.MakeKey(Title);
    /// <summary>Middle and width of the title on the 1660 x 1150 panel.</summary>
    public required double TitleX { get; init; }
    public required double TitleWidth { get; init; }
    /// <summary>The left categories from top to bottom. The first is also the first heading in the grid.</summary>
    public required IReadOnlyList<string> Rail { get; init; }
    /// <summary>Items built at the same time. Munitions has one Advanced Line.</summary>
    public required int Lines { get; init; }
    /// <summary>Waiting items to start with, as seen in January 2027. It can be changed in the app.</summary>
    public required int UsualLimit { get; init; }
    public required IReadOnlyList<Ammo> Items { get; init; }

    /// <summary>The Munitions Factory helps the Rocket Factory with the ammo that both make. Such an item
    /// gets a third line and the Munitions Factory's places in the queue, on top of the Rocket Factory's.</summary>
    public bool Shares(Ammo item) => this == Rocket && Both.Contains(item.Id);
    public Ammo? Find(string? name) => Items.FirstOrDefault(i => i.Name == name);
    public override string ToString() => Title;
}

/// <summary>Prices are from the 50% OFF event in January 2027. Build times are from before the upgrades
/// in the game, see BuildTime. 0 means a new type whose time isn't known.</summary>
public static class FactoryCatalog
{
    public static readonly IReadOnlyList<Ammo> Items =
    [
        new("Rockets", "Hydra 70", 150, 2.2),
        new("Rockets", "Grad 9M22U", 1130, 3.3, "Grad"),
        new("Rockets", "Fajr-5", 1500, 3.9),
        new("Ballistic", "Scud-B", 8000, 5),
        new("Ballistic", "Anti-Radiation Missile", 14000, 5.5),
        new("Ballistic", "Fateh-110", 14000, 5.5),
        new("Ballistic", "Cluster Missile", 16500, 6.1),
        new("Ballistic", "Zolfaghar", 31000, 7.7),
        new("Hypersonic", "Fattah-1", 110000, 0),
        new("Hypersonic", "Kinzhal", 300000, 13.2),
        new("Hypersonic", "Avangard", 625000, 0),
        // One build adds one to storage, in spite of the name.
        new("Cruise", "Decoys x3", 5750, 3.3),
        new("Cruise", "Tomahawk", 13750, 6.6),
        new("Cruise", "Kalibr", 17500, 6.6),
        new("Cruise", "Stealth Cruise", 26000, 7.7),
        new("Cruise", "Supersonic Cruise", 325000, 15.4),
        new("Drones", "FPV Drone", 240, 1.7),
        new("Drones", "Lancet", 550, 3.3),
        new("Drones", "Shahed-136", 650, 4.4),
        new("Drones", "Shahed-238", 1500, 5.5),
        new("Drones", "Vulture-X", 15000, 22),
        new("Drones", "MQ-9 Reaper", 16000, 16.5),
        new("Defense", "Tamir", 180, 1.1),
        new("Defense", "Ground Interceptor", 600, 2.2, "Interceptor"),
        new("Defense", "Hawk Missile", 750, 0),
        new("Defense", "Stinger", 1250, 0),
        new("Defense", "AMRAAM-ER", 1500, 2.2),
        new("Defense", "PAC-3", 2250, 2.8),
        new("Defense", "Python-5", 3000, 0),
        new("Defense", "SM-6", 4000, 0),
        new("Defense", "IRIS-T SLM Missile", 5000, 3.3),
        new("Defense", "S-300 Missile", 6000, 0),
        new("Defense", "Stunner Missile", 6000, 3.9),
        new("Defense", "S-400 Interceptor", 6000, 4.4),
        new("Defense", "THAAD Interceptor", 7000, 4.4),
        new("Defense", "S-500 Interceptor", 22500, 6.6),
        new("Defense", "Arrow 3 Interceptor", 87500, 11),
        new("Defense", "GBI Interceptor", 375000, 49.5),
        new("Nuclear", "Nuclear Missile", 1950000, 0),
    ];

    private static readonly Dictionary<string, int> Listed = Items.ToDictionary(i => i.Id, i => i.Price);

    /// <summary>The most one item may cost. The listed prices are from a 50% OFF event, so this is the
    /// price without it. An order goes on when the event ends, and never pays more than this.</summary>
    public static int Limit(Ammo item) => Math.Max(item.Price, Listed.GetValueOrDefault(item.Id) * 2);
}
