using AssemblyDesk;
using Menu = AssemblyDesk.Menu;

namespace StressTest;

/// <summary>The pretend factory menu: a scrolling grid of cards, and a Build button
/// that moves up when the queue's bar appears under it. Sizes are from real pictures.</summary>
sealed class FactoryScene
{
    public enum Spot { Nothing, Card, Build, Five, Keep }
    public Factory Factory { get; }
    public string Selected;
    private readonly double step, end;
    private double offset;
    private const double Height = 1290;
    private static readonly Box Area = new(0.2, 0.187, 0.6, 0.716);
    private readonly List<(Ammo Item, double X, double Y)> cards = [];

    /// <param name="step">How far one line of the scroll wheel moves the grid.</param>
    public FactoryScene(Factory factory, string selected, double step)
    {
        (Factory, Selected, this.step) = (factory, selected, step);
        double y = 331;
        var (group, column) = (factory.Items[0].Group, 0);
        foreach (var item in factory.Items)
        {
            if (item.Group != group) (group, y, column) = (item.Group, y + 297, 0);
            if (column == 3) (y, column) = (y + 217, 0);
            cards.Add((item, new[] { 408, 675, 942 }[column++], y));
        }
        end = Math.Max(0, y + 297 + 120 - Height);
    }

    private static Pt At(double x, double y) => new(Area.X + x / 1660 * Area.W, Area.Y + y / Height * Area.H);
    private static double ButtonY(int pending) => Height - (pending == 0 ? 82 : 163);

    /// <summary>The price is what the menu shows for an item, or null if it can't be read.</summary>
    public Menu Menu(Storage? storage, int pending, bool bare, bool full, bool fives, Func<Ammo, int?> price)
    {
        double y = ButtonY(pending), lower = Height - (pending == 0 ? 30 : 108);
        var cost = price(Factory.Find(Selected)!);
        var ready = !bare && !full && cost != null;
        var view = new FactoryView
        {
            Factory = Factory, Selected = bare ? null : Selected, Price = ready ? cost : null,
            Build = ready ? At(1300, y + 27) : null, Five = ready && fives ? At(1555, y + 27) : null,
            Cards = cards.Where(c => c.Y - offset > 262 && c.Y - offset + 52 < lower).Select(c => new FactoryCard(c.Item.Name, price(c.Item), At(c.X, c.Y - offset - 45))).ToList(),
            Scroll = At(678, 560), AtTop = offset < 20, AtBottom = offset > end - 20, Active = pending == 0 ? 0 : null, Full = full && !bare,
        };
        return new Menu([], storage, Area) { Factory = view };
    }

    public BuildPlace Place(int pending) => new(At(1300, ButtonY(pending) + 27).Y, pending == 0);

    public (Spot, string?) Hit(Pt point, int pending)
    {
        double x = (point.X - Area.X) / Area.W * 1660, y = (point.Y - Area.Y) / Area.H * Height, from = y - ButtonY(pending);
        if (Math.Abs(from) < 44 && x is >= 1115 and < 1482) return (Spot.Build, null);
        if (Math.Abs(from) < 44 && x is >= 1494 and < 1616) return (Spot.Five, null);
        // AUTO KEEP's minus and plus. Plus would make the game go on buying by itself.
        if (from is >= -131 and <= -67 && x is >= 1122 and < 1208 or >= 1525 and < 1611) return (Spot.Keep, null);
        var card = cards.FirstOrDefault(c => Math.Abs(c.X - x) < 128 && Math.Abs(c.Y - 45 - offset - y) < 100);
        return card.Item == null ? (Spot.Nothing, null) : (Spot.Card, card.Item.Name);
    }

    public void Scroll(int lines) => offset = Math.Clamp(offset - lines * step, 0, end);
}

/// <summary>The pretend queue, by the rules seen in January 2027. Ammo that both factories make first goes to
/// the Munitions Factory's places, where one line builds twice as fast, and then to the others.</summary>
sealed class FactoryFloor(Factory? factory)
{
    /// <summary>An earlier version of the game took only about ten shared items in the other places,
    /// said so a little before the last one, and took five or none.</summary>
    public bool Strict;
    private readonly List<(Ammo Item, double End, bool Extra)> building = [];
    private readonly Queue<Ammo> main = [], extra = [];

    private bool Shares(Ammo item) => factory?.Shares(item) == true;
    private int MainCount => main.Count + building.Count(b => !b.Extra);
    private int ExtraCount => extra.Count + building.Count(b => b.Extra);
    public int Pending => main.Count + extra.Count + building.Count;
    public double NextEnd => building.Select(b => b.End).DefaultIfEmpty(double.PositiveInfinity).Min();

    /// <summary>Places left for this item.</summary>
    public int Room(Ammo item)
    {
        var own = Math.Max(0, Places.Limit - MainCount);
        if (!Shares(item)) return own;
        var spilled = main.Count(Shares) + building.Count(b => !b.Extra && Shares(b.Item));
        return Math.Max(0, Places.Extra - ExtraCount) + (Strict ? Math.Min(own, Math.Max(0, 10 - spilled)) : own);
    }
    /// <summary>How many of this press the game takes.</summary>
    public int Takes(Ammo item, int units) => Strict && Room(item) < units ? 0 : Math.Min(units, Room(item));
    /// <summary>The menu says QUEUE FULL.</summary>
    public bool Full(Ammo item) => Room(item) < (Strict && Shares(item) ? 4 : 1);

    public void Add(Ammo item) => (Shares(item) && ExtraCount < Places.Extra ? extra : main).Enqueue(item);

    /// <summary>Put waiting items on free lines. <paramref name="time"/> gives an item's build time.</summary>
    public void Start(double now, Func<Ammo, double> time)
    {
        while (main.Count > 0 && building.Count(b => !b.Extra) < (factory?.Lines ?? 2)) { var item = main.Dequeue(); building.Add((item, now + time(item), false)); }
        while (extra.Count > 0 && !building.Any(b => b.Extra)) { var item = extra.Dequeue(); building.Add((item, now + time(item) / 2, true)); }
    }

    public void FinishNext() => building.Remove(building.MinBy(b => b.End));
}
