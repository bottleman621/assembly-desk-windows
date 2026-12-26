using System.Text.RegularExpressions;
using SkiaSharp;

namespace AssemblyDesk;

public readonly record struct Pt(double X, double Y);

public readonly record struct Box(double X, double Y, double W, double H)
{
    public double MaxX => X + W;
    public double MaxY => Y + H;
    public double MidX => X + W / 2;
    public double MidY => Y + H / 2;
}

public sealed record LabelBox(string Text, Box Box)
{
    public string Key { get; } = MakeKey(Text);
    public static string MakeKey(string s) =>
        string.Concat(s.ToUpperInvariant().Where(c => char.IsLetterOrDigit(c) || c == '$'));
}

public readonly partial record struct Storage(int Stored, int Pending)
{
    // Finishing an assembly moves one unit from pending to stored.
    // Only accepting another order increases this sum.
    public int Total => Stored + Pending;

    [GeneratedRegex(@"^STORA[GC]E([0-9]{1,9})/[∞\u03910O]{0,2}(?:\(\+([1-9][0-9]?)\))?$")]
    private static partial Regex Header();
    [GeneratedRegex(@"^ASSEMBLYQUEUE/?BUILDING[^A-Z0-9]{0,2}([1-9][0-9]?)MOREQUEUED$")]
    private static partial Regex Queue();

    private static string Compact(string s) => string.Concat(s.ToUpperInvariant().Where(c => !char.IsWhiteSpace(c)));

    public static Storage? Parse(string header, string footer)
    {
        var top = Header().Match(Compact(header));
        var bottom = Compact(footer);
        // The infinity symbol can be missed, or read as zeroes or as a Greek
        // alpha, which is a capital here. The slash must
        // be there so it can never run into the stored number.
        if (!top.Success) return null;
        var pending = top.Groups[2].Success ? int.Parse(top.Groups[2].Value) : 0;
        // The storage badge includes both production lines. The footer
        // independently counts only those waiting behind the two lines.
        var agrees = pending switch
        {
            0 => bottom is "ASSEMBLYQUEUE/IDLE" or "ASSEMBLYQUEUEIDLE",
            1 or 2 => bottom is "ASSEMBLYQUEUE/BUILDING" or "ASSEMBLYQUEUEBUILDING",
            _ => Queue().Match(bottom) is { Success: true } q && int.Parse(q.Groups[1].Value) == pending - 2,
        };
        return agrees ? new Storage(int.Parse(top.Groups[1].Value), pending) : null;
    }
}

public sealed partial class Menu(IReadOnlyList<LabelBox> labels, Storage? storage, Box? area = null)
{
    public const int Width = 1660, Height = 1150;
    public static readonly Box ReferenceArea = new(640.0 / 2940, 475.0 / 1912, 1660.0 / 2940, 1150.0 / 1912);

    public IReadOnlyList<LabelBox> Labels { get; } = labels;
    public Storage? Storage { get; } = storage;
    public Box Area { get; } = area ?? ReferenceArea;

    public static Pt Normalize(double x, double y, Box? area = null)
    {
        var a = area ?? ReferenceArea;
        return new Pt(a.X + x / Width * a.W, a.Y + y / Height * a.H);
    }

    // Detect the panel relative to the actual Roblox window, then validate
    // its title and both division tabs before exposing any target points.
    public static Menu Locate(SKBitmap screen, Reader reader)
    {
        var found = new List<Menu>();
        foreach (var rect in PanelLocator.Candidates(screen))
        {
            using var panel = Scaled(screen, rect);
            var area = new Box((double)rect.Left / screen.Width, (double)rect.Top / screen.Height,
                               (double)rect.Width / screen.Width, (double)rect.Height / screen.Height);
            var labels = reader.Labels(panel);
            if (!new Menu(labels, null, area).Recognized) continue;
            found.Add(new Menu(labels, reader.Counters(panel, labels), area));
        }
        return found.Count == 1 ? found[0]
            : throw new Halt("Keep one complete Rocket Works menu visible, including its gold top border.");
    }

    private static SKBitmap Scaled(SKBitmap screen, SKRectI rect)
    {
        var panel = new SKBitmap(Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(panel);
        using var image = SKImage.FromBitmap(screen);
        canvas.DrawImage(image, SKRect.Create(rect.Left, rect.Top, rect.Width, rect.Height), SKRect.Create(Width, Height),
                         new SKSamplingOptions(SKCubicResampler.Mitchell));
        return panel;
    }

    public bool Recognized => Tab("Rocket Works / Assembly Control", 397, 76) != null &&
        Tab("Attack Missiles", 301, 289) != null && Tab("Defense Rockets", 830, 289) != null;

    private static T? Single<T>(IEnumerable<T> hits) where T : class
    {
        var two = hits.Take(2).ToList();
        return two.Count == 1 ? two[0] : null;
    }

    private Pt? Tab(string name, double x, double y)
    {
        var key = LabelBox.MakeKey(name);
        var match = Single(Labels.Where(l => l.Key == key && Math.Abs(l.Box.MidX - x) < 32 && Math.Abs(l.Box.MidY - y) < 16));
        return match == null ? null : Normalize(match.Box.MidX, match.Box.MidY, Area);
    }

    public Pt? Division(Ammo item) => item.Group == "Defense" ? Tab("Defense Rockets", 830, 289) : Tab("Attack Missiles", 301, 289);

    public Pt? Category(Ammo item) => item.Group switch
    {
        "Rockets" => Tab(item.Group, 248, 375),
        "Ballistic" => Tab(item.Group, 635, 375),
        "Cruise" => Tab(item.Group, 1025, 375),
        "Drones" => Tab(item.Group, 1410, 375),
        _ => null,
    };

    public Pt? Standard => Tab("Standard", 638, 439);
    public bool AtTop => Labels.Any(l => l.Box.X > 1300 &&
        (Math.Abs(l.Box.MidY - 372) < 10 || Math.Abs(l.Box.MidY - 439) < 10) && l.Key.EndsWith("TYPESAVAILABLE"));
    public Pt ScrollPoint => Normalize(700, 635, Area);

    [GeneratedRegex(@"^ASSEMBLE\s+([A-Z0-9][A-Z0-9 .-]{1,38}?)\s*/\s*\$\s*([1-9][0-9]{0,2}(?:,[0-9]{3}){0,2}|[1-9][0-9]{0,8})$")]
    private static partial Regex ExtraTitle();

    // Unvisited categories can supply a one-off item. Only accept an
    // unambiguous, complete button, with a normal game cash price.
    public Ammo? ExtraItem
    {
        get
        {
            if (!Recognized || Catalog.Items.Any(i => Button(i) != null)) return null;
            var known = Catalog.Items.Select(i => LabelBox.MakeKey(i.Button)).ToHashSet();
            var extras = new List<Ammo>();
            foreach (var line in Labels.Where(l => l.Box.X > 1020 && l.Box.MidY is > 435 and < 950))
            {
                var title = line.Text.ToUpperInvariant().Trim();
                if (title.EndsWith('/'))
                    title += Labels.FirstOrDefault(m => m.Box.X > 1020 && m.Text.StartsWith('$') &&
                        m.Box.MidY - line.Box.MidY is >= -6 and <= 36)?.Text;
                var match = ExtraTitle().Match(title);
                if (!match.Success) continue;
                var name = match.Groups[1].Value;
                if (known.Contains(LabelBox.MakeKey(name))) continue;
                var item = new Ammo("On screen", name, int.Parse(match.Groups[2].Value.Replace(",", "")), 0);
                if (Button(item) != null) extras.Add(item);
            }
            return Single(extras);
        }
    }

    public Pt? Button(Ammo item)
    {
        // Use the complete button name and price. Prices on long labels can wrap.
        var name = LabelBox.MakeKey("Assemble " + item.Button);
        var price = "$" + item.Price;
        var texts = Labels.Where(l => l.Box.X > 1020 && l.Box.MaxX < 1615 && l.Box.MaxY < 973).ToList();
        double minY = item.Group == "Defense" ? 359 : 435;
        bool Below(LabelBox money, LabelBox line) => money.Key == price && money.Box.MidY - line.Box.MidY is >= -6 and <= 36;
        var match = Single(texts.Where(line =>
        {
            if (line.Box.MidY <= minY || line.Box.MidY >= 950 || Math.Abs(line.Box.MidX - 1312) >= 100) return false;
            return line.Key == name + price || (line.Key == name && texts.Any(m => Below(m, line) && m.Box.MidY < 958));
        }));
        if (match == null) return null;
        // Stay below the lettering in case the game draws its own cursor.
        var lowerEdge = texts.Where(m => Below(m, match)).Select(m => m.Box.MaxY).DefaultIfEmpty(match.Box.MaxY).Max();
        return Normalize(1312, Math.Min(952, lowerEdge + 7), Area);
    }
}
