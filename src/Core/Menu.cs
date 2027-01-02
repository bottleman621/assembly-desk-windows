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

    internal static string Compact(string s) => string.Concat(s.ToUpperInvariant().Where(c => !char.IsWhiteSpace(c)));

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
    /// <summary>What a factory menu shows. Null for the old Rocket Works menu.</summary>
    public FactoryView? Factory { get; init; }
    /// <summary>The menu at its reference size, or the whole window if no menu was found. The driver that made it disposes it.</summary>
    public SKBitmap? Panel { get; init; }
    private Reading? reading;
    /// <summary>What was read, for the debug page.</summary>
    public Reading Reading { get => reading ??= new Reading { Menu = Recognized, Storage = Storage }; init => reading = value; }

    /// <summary>Stands in for a menu that wasn't found.</summary>
    public static Menu Missing(SKBitmap? picture = null, string? problem = null, bool lost = false) =>
        new([], null) { Panel = picture, Reading = new Reading { Problem = problem, Lost = lost } };

    [GeneratedRegex(@"ERRORCODE[0-9]{3}$")]
    private static partial Regex ErrorCode();

    /// <summary>Whether Roblox shows its own Disconnected message, with an error code and a button.
    /// Each has to be a line of its own, so a chat message can't pass for it.</summary>
    public static bool Disconnected(IReadOnlyList<LabelBox> labels)
    {
        var keys = labels.Select(l => l.Key).ToList();
        return keys.Contains("DISCONNECTED") && (keys.Contains("LEAVE") || keys.Contains("RECONNECT")) && keys.Any(k => ErrorCode().IsMatch(k));
    }

    public static Pt Normalize(double x, double y, Box? area = null)
    {
        var a = area ?? ReferenceArea;
        return new Pt(a.X + x / Width * a.W, a.Y + y / Height * a.H);
    }

    /// <summary>Find the menu in a picture of the window. The title and the tabs or categories are checked
    /// again in every picture, including one cut at the last place, <paramref name="hint"/>.</summary>
    public static Menu Locate(SKBitmap screen, Reader reader, Box? hint = null)
    {
        int w = screen.Width, h = screen.Height;
        Menu? Factory(SKRectI rect)
        {
            rect.Intersect(SKRectI.Create(w, h));
            if (rect.Width < 415 || rect.Height < 288) return null;
            // The menu is as tall as the window allows, so its shape differs between screens.
            var panel = Scaled(screen, rect, (int)Math.Round((double)Width * rect.Height / rect.Width));
            var menu = FactoryReader.Read(panel, reader.Labels(panel), reader, new Box((double)rect.Left / w, (double)rect.Top / h, (double)rect.Width / w, (double)rect.Height / h));
            if (menu == null) panel.Dispose();
            return menu;
        }
        if (hint is { } last && Factory(SKRectI.Create((int)Math.Round(last.X * w), (int)Math.Round(last.Y * h), (int)Math.Round(last.W * w), (int)Math.Round(last.H * h))) is { } again)
            return again;

        var found = new List<Menu>();
        foreach (var rect in PanelLocator.Candidates(screen))
        {
            var panel = Scaled(screen, rect, Height);
            var area = new Box((double)rect.Left / w, (double)rect.Top / h, (double)rect.Width / w, (double)rect.Height / h);
            var labels = reader.Labels(panel);
            if (!new Menu(labels, null, area).Recognized) { panel.Dispose(); continue; }
            found.Add(Read(panel, labels, reader, area));
        }
        if (found.Count == 1) return found[0];
        foreach (var menu in found) menu.Panel?.Dispose();
        if (found.Count == 0 && FactoryLocator.Candidates(FactoryLocator.Joined(reader.Screen(screen)), screen) is [var place] && Factory(place) is { } factory) return factory;
        throw new Halt("Keep the whole factory menu visible, including the left categories and the bottom edge.", Cause.Menu);
    }

    /// <summary>Read a menu that is already at its reference size.</summary>
    public static Menu Read(SKBitmap panel, IReadOnlyList<LabelBox> labels, Reader reader, Box? area = null)
    {
        if (FactoryReader.Read(panel, labels, reader, area ?? ReferenceArea) is { } factory) return factory;
        var scan = reader.Scan(panel, labels);
        return new Menu(labels, scan.Storage, area) { Panel = panel, Reading = scan with { Menu = true } };
    }

    internal static SKBitmap Scaled(SKBitmap screen, SKRectI rect, int height)
    {
        var panel = new SKBitmap(Width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(panel);
        using var image = SKImage.FromBitmap(screen);
        canvas.DrawImage(image, SKRect.Create(rect.Left, rect.Top, rect.Width, rect.Height), SKRect.Create(Width, height),
                         new SKSamplingOptions(SKCubicResampler.Mitchell));
        return panel;
    }

    public bool Recognized => Factory != null || Tab("Rocket Works / Assembly Control", 397, 76) != null &&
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
            if (Factory != null || !Recognized || Catalog.Items.Any(i => Button(i) != null)) return null;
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

    /// <summary>An Assemble button with the item's name, whatever its price. Off is the percentage in a
    /// label like "$1,550 -50%", or 0 outside a sale. Bottom is where the lettering ends.</summary>
    private sealed record Offer(int Price, int Off, double Bottom);

    [GeneratedRegex(@"^([0-9][0-9 ]*?)(?: +([1-9][0-9]?) ?%)?$")]
    private static partial Regex Money();

    // Prices on long labels can wrap, and so can the percentage during a sale.
    private List<Offer> Offers(Ammo item)
    {
        var name = LabelBox.MakeKey("Assemble " + item.Button);
        var texts = Labels.Where(l => l.Box.X > 1020 && l.Box.MaxX < 1615 && l.Box.MaxY < 970).ToList();
        double minY = item.Group == "Defense" ? 359 : 435;
        var found = new List<Offer>();
        foreach (var line in texts)
        {
            if (line.Box.MidY <= minY || line.Box.MidY >= 950 || Math.Abs(line.Box.MidX - 1312) >= 100 || !line.Key.StartsWith(name, StringComparison.Ordinal)) continue;
            var rest = texts.Where(l => l.Box != line.Box && l.Box.MidY - line.Box.MidY is >= -6 and <= 36 &&
                (l.Text.StartsWith('$') || l.Text.EndsWith('%'))).OrderBy(l => l.Box.MidY).ToList();
            if (rest.Any(l => l.Box.MidY >= 958)) continue;
            var parts = string.Join(" ", rest.Prepend(line).Select(l => l.Text)).Split('$');
            if (parts.Length != 2 || LabelBox.MakeKey(parts[0]) != name) continue;
            // Keep a gap between the price and the percentage, but none within the price.
            var money = string.Concat(parts[1].Select(c => char.IsLetterOrDigit(c) || c is '%' or '+' ? c.ToString()
                : char.IsWhiteSpace(c) || "-–—−".Contains(c) ? " " : "")).Trim();
            var match = Money().Match(money);
            if (!match.Success || !int.TryParse(match.Groups[1].Value.Replace(" ", ""), out var price)) continue;
            found.Add(new Offer(price, match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0, rest.Prepend(line).Max(l => l.Box.MaxY)));
        }
        return found;
    }

    /// <summary>The recorded price, or less by the percentage on the button. The game rounds sale prices to $10.</summary>
    private static bool Fair(Offer offer, Ammo item) => offer.Off == 0 ? offer.Price == item.Price
        : offer.Price < item.Price && Math.Abs(offer.Price * 100L - item.Price * (100L - offer.Off)) <= 1000;

    public Pt? Button(Ammo item)
    {
        // The Build button makes whatever the right side shows, so the name there has to match.
        // A lower price is never a reason to stop.
        if (Factory is { } factory) return factory.Selected == item.Name && factory.Price <= FactoryCatalog.Limit(item) ? factory.Build : null;
        var match = Single(Offers(item).Where(o => Fair(o, item)));
        // Stay below the lettering in case the game draws its own cursor.
        return match == null ? null : Normalize(1312, Math.Min(952, match.Bottom + 7), Area);
    }

    /// <summary>The price on the item's button if it isn't one we accept.</summary>
    public int? OtherPrice(Ammo item) => Factory is { } factory ? factory.Selected == item.Name && factory.Price > FactoryCatalog.Limit(item) ? factory.Price : null
        : Offers(item) is [var offer] && !Fair(offer, item) ? offer.Price : null;
}
