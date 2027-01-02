using System.Globalization;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace AssemblyDesk;

/// <summary>Price is null if it can't be read. Center is where to click the card.</summary>
public sealed record FactoryCard(string Name, int? Price, Pt Center);

/// <summary>Contents of one factory picture. All points are window fractions
/// computed for that picture. A missing value is unknown.</summary>
public sealed record FactoryView
{
    public required Factory Factory { get; init; }
    public string? Selected { get; init; }
    public int? Price { get; init; }
    public Pt? Build { get; init; }
    public Pt? Five { get; init; }
    public IReadOnlyList<FactoryCard> Cards { get; init; } = [];
    public Pt Scroll { get; init; }
    public bool AtTop { get; init; }
    public bool AtBottom { get; init; }
    public int? Active { get; init; }
    public int? Waiting { get; init; }
    /// <summary>The button says QUEUE FULL or ASSEMBLY QUEUE FULL: no room for the selected item.</summary>
    public bool Full { get; init; }

    /// <summary>Nothing is queued, so the Build button is in its lower place.</summary>
    public bool Idle => Active == 0;
    public FactoryCard? Card(string name) => Cards.Where(c => c.Name == name).Take(2).ToList() is [var card] ? card : null;
}

/// <summary>Where the Build button is at this moment. It drops when the queue runs dry and goes back up with
/// the first item. Y is the height to click at, as a window fraction. x5 is in the same row.</summary>
public readonly record struct BuildPlace(double Y, bool Idle);

/// <summary>The factory menu has no solid stripe. Fit a rectangle to the heading, the STORAGE caption and the
/// category labels on the left. The top half hangs from the top edge, and the detail pane and the queue
/// stand on the bottom edge. How far apart they are depends on the window.</summary>
public static unsafe class FactoryLocator
{
    /// <summary>The text reader may split a line into words. Put those back together that nearly touch.</summary>
    public static List<LabelBox> Joined(IEnumerable<LabelBox> labels)
    {
        var result = new List<LabelBox>();
        foreach (var next in labels.OrderBy(l => l.Box.X))
        {
            var at = result.FindLastIndex(l => l.Box is var a && next.Box is var b && Math.Min(a.H, b.H) is var h
                && Math.Abs(a.MidY - b.MidY) < h * 0.3 && b.X - a.MaxX is var gap && gap < h * 0.5 && gap > -h);
            if (at < 0) { result.Add(next); continue; }
            var (one, two) = (result[at].Box, next.Box);
            double y = Math.Min(one.Y, two.Y), right = Math.Max(one.MaxX, two.MaxX);
            result[at] = new LabelBox(result[at].Text + " " + next.Text, new Box(one.X, y, right - one.X, Math.Max(one.MaxY, two.MaxY) - y));
        }
        return result;
    }

    private static bool Caption(string key) => key is "STORAGE" or "STORACE";

    /// <summary>The factory whose title is showing. Two titles at once are never trusted.</summary>
    public static (Factory Factory, Box Box)? Title(IReadOnlyList<LabelBox> labels) =>
        Factory.All.SelectMany(f => labels.Where(l => l.Key == f.Key).Select(l => (f, l.Box))).Take(2).ToList() is [var hit] ? hit : null;

    /// <summary>Labels and results are in pixels of the screen picture.</summary>
    public static List<SKRectI> Candidates(IReadOnlyList<LabelBox> labels, SKBitmap screen)
    {
        var result = new List<SKRectI>();
        if (Title(labels) is not var (factory, title)) return result;
        foreach (var cap in labels.Where(l => Caption(l.Key)))
        {
            var sx = (cap.Box.MidX - title.MidX) / (971 - factory.TitleX);
            if (sx <= 0 || Math.Abs(title.W / sx - factory.TitleWidth) >= 115) continue;
            var left = title.MidX - factory.TitleX * sx;
            var heights = new List<double>();
            var seen = new HashSet<int>();
            foreach (var label in labels)
            {
                var row = Row(factory, label.Key);
                if (row >= 0 && Math.Abs((label.Box.MidX - left) / sx - 176) < 59 && label.Box.MidY > title.MidY && seen.Add(row))
                    heights.Add((label.Box.MidY - title.MidY) / (111 + 105.0 * row));
            }
            if (heights.Count < 3) continue;
            heights.Sort();
            var sy = heights[heights.Count / 2];
            if (sy <= 0 || Math.Abs((cap.Box.MidY - title.MidY) / sy - 23) >= 21 || heights.Count(h => Math.Abs(h / sy - 1) < 0.045) < 3) continue;
            double top = title.MidY - 68 * sy, width = 1660 * sx;
            if (BottomEdge(screen, left + width * 0.04, left + width * 0.94, top + 1060 * sy, top + 1800 * sy) is not { } bottom) continue;
            var height = bottom + 2 - top;
            var crop = new SKRectI(Math.Max(0, (int)Math.Floor(left)), Math.Max(0, (int)Math.Floor(top)),
                                   Math.Min(screen.Width, (int)Math.Ceiling(left + width)), Math.Min(screen.Height, (int)Math.Ceiling(top + height)));
            if (width / height is < 0.9 or > 1.6 || crop.Width < 520 || crop.Height < 350 || crop.Width < width * 0.989 || crop.Height < height * 0.989) continue;
            result.Add(crop.Width > 0.99 * screen.Width && crop.Height > 0.99 * screen.Height ? SKRectI.Create(screen.Width, screen.Height) : crop);
        }
        return result;
    }

    private static int Row(Factory factory, string key)
    {
        for (var n = 0; n < factory.Rail.Count; n++) if (factory.Rail[n] == key) return n;
        return -1;
    }

    /// <summary>The gold line under the whole menu. The bars above it are all shorter.</summary>
    private static int? BottomEdge(SKBitmap screen, double left, double right, double top, double bottom)
    {
        int x0 = Math.Max(0, (int)left), x1 = Math.Min(screen.Width, (int)Math.Ceiling(right));
        int y0 = Math.Max(0, (int)top), y1 = Math.Min(screen.Height, (int)Math.Ceiling(bottom));
        if (x1 - x0 <= 300 || y1 - y0 <= 20) return null;
        var bytes = (byte*)screen.GetPixels();
        // A single full-width progress bar has a long line too, so take the lowest one.
        for (var y = y1 - 1; y >= y0; y--)
        {
            int warm = 0, all = 0;
            for (var x = x0; x < x1; x += 5, all++)
            {
                var p = bytes + (long)y * screen.RowBytes + x * 4;
                int r = p[2], g = p[1], b = p[0];
                if (r >= 70 && r - b >= 26 && g - b >= 12 && r > g) warm++;
            }
            if (warm * 100 >= all * 93) return y;
        }
        return null;
    }

    /// <summary>Whether labels from a panel scaled to its reference width are a factory menu.</summary>
    public static bool Matches(IReadOnlyList<LabelBox> labels)
    {
        if (Title(labels) is not var (factory, title) || Math.Abs(title.MidX - factory.TitleX) >= 45 || Math.Abs(title.MidY - 68) >= 23
            || labels.Count(l => Caption(l.Key) && Math.Abs(l.Box.MidX - 971) < 48 && Math.Abs(l.Box.MidY - 91) < 24) != 1) return false;
        return labels.Select(l => (l.Box, Row: Row(factory, l.Key))).Where(l => l.Row >= 0 && Math.Abs(l.Box.MidX - 176) < 58 && Math.Abs(l.Box.MidY - (179 + l.Row * 105)) < 30)
            .Select(l => l.Row).Distinct().Count() >= 4;
    }
}

public static partial class FactoryText
{
    private static readonly Dictionary<string, string> Names = FactoryCatalog.Items.ToDictionary(i => LabelBox.MakeKey(i.Name), i => i.Name);

    /// <summary>Whole names only, with the few mix-ups seen in real pictures. Never a part of a name or a bare "Interceptor".</summary>
    public static string? Name(string text, bool card = false)
    {
        var key = LabelBox.MakeKey(text);
        if (Names.TryGetValue(key, out var name)) return name;
        return !card ? null : key switch
        {
            "FAJRS" => "Fajr-5",
            "FATEH11O" => "Fateh-110",
            "CBIINTERCEPTOR" => "GBI Interceptor",
            // The small x3 is hard to read.
            "DECOYSY3" or "DECOYSYZ" or "DECOYSXZ" or "DECOYSXS" => "Decoys x3",
            _ => null,
        };
    }

    public static bool HydraCandidate(string text) => LabelBox.MakeKey(text) is "HVDRA70" or "HYORA70" or "HVURA70" or "HYURA70" or "HVBRA70" or "HVORA70";

    // The game always shows the commas. A long number without one has lost something, and maybe a digit too.
    [GeneratedRegex(@"^[0-9]{1,3}(?:,[0-9]{3}){0,2}$")]
    private static partial Regex Digits();
    public static int? Number(string text) =>
        Storage.Compact(text) is var s && Digits().IsMatch(s) ? int.Parse(s.Replace(",", ""), CultureInfo.InvariantCulture) : null;

    [GeneratedRegex(@"^([0-9]{1,3})(?:\.([0-9]{1,2}))?([KM])$")]
    private static partial Regex Short();

    /// <summary>What a price label says, such as "$5,410" or "$1.95M". A build label has to start with BUILD.</summary>
    public static int? Money(string text, bool build = false)
    {
        var s = Storage.Compact(text);
        if (build)
        {
            if (!s.StartsWith("BUILD", StringComparison.Ordinal)) return null;
            s = s[5..];
        }
        if (s.Length < 2 || s[0] is not ('$' or 'S')) return null;
        s = s[1..];
        int? amount = Number(s);
        if (Short().Match(s) is { Success: true } m)
        {
            var unit = m.Groups[3].Value == "K" ? 1000 : 1_000_000;
            var fraction = m.Groups[2].Value;
            amount = int.Parse(m.Groups[1].Value) * unit + (fraction == "" ? 0 : int.Parse(fraction) * unit / (fraction.Length == 1 ? 10 : 100));
        }
        return amount > 0 ? amount : null;
    }

    [GeneratedRegex(@"^\+([1-9][0-9]{0,2})WAITING$")]
    private static partial Regex Queued();
    public static int? Waiting(string text) =>
        Queued().Match(Storage.Compact(text)) is { Success: true } m && int.Parse(m.Groups[1].Value) is var n && n <= Most ? n : null;
    public static int Most => Math.Max(Places.Most, Places.Limit + Places.Extra);

    /// <summary>The value read at least twice. A tie between two readings can't win.</summary>
    public static int? Agreed(IEnumerable<int?> values)
    {
        var votes = values.OfType<int>().GroupBy(v => v).Select(g => (g.Key, Count: g.Count())).OrderByDescending(g => g.Count).Take(2).ToList();
        return votes.Count > 0 && votes[0].Count >= 2 && (votes.Count == 1 || votes[1].Count < votes[0].Count) ? votes[0].Key : null;
    }
}

/// <summary>The pixels of a panel. The bottom edge of the detail pane moves when something is being built, so the
/// gold rectangles and the borders of the bars are checked in the same picture as the text.</summary>
internal sealed unsafe class FactoryPixels
{
    private readonly byte* bytes;
    private readonly int stride;
    /// <summary>How much taller the menu is than the reference. Everything on the bottom edge moves down by this.</summary>
    public int Drop { get; }

    private FactoryPixels(SKBitmap panel)
    {
        bytes = (byte*)panel.GetPixels();
        stride = panel.RowBytes;
        Drop = panel.Height - Menu.Height;
    }
    /// <summary>The bitmap has to outlive the result.</summary>
    public static FactoryPixels? Of(SKBitmap panel) =>
        panel.Width == Menu.Width && panel.Height is >= 1040 and <= 1800 && panel.ColorType == SKColorType.Bgra8888 ? new FactoryPixels(panel) : null;

    private bool Gold(int x, int y)
    {
        var p = bytes + (long)y * stride + x * 4;
        int r = p[2], g = p[1], b = p[0];
        // The fill fades from about 119, 92, 30 at the top to 73, 56, 19 at the bottom.
        return r >= 62 && g >= 46 && r - g >= 9 && g - b >= 12;
    }

    private int Golden(int from, int to, int step, int y)
    {
        var count = 0;
        for (var x = from; x < to; x += step) if (Gold(x, y)) count++;
        return count;
    }

    /// <summary>The middle of the Build button. Its text may break a few rows of the fill.</summary>
    public int? ButtonY()
    {
        var spans = new List<(int First, int Last)>();
        for (var y = 908 + Drop; y <= 1128 + Drop; y++)
        {
            if (Golden(1130, 1464, 5, y) < 40) continue;
            if (spans.Count > 0 && y - spans[^1].Last <= 7) spans[^1] = (spans[^1].First, y);
            else spans.Add((y, y));
        }
        return spans.Where(s => s.Last - s.First is >= 66 and <= 116).Select(s => (s.First + s.Last) / 2)
            .Where(y => Math.Abs(y - Drop - 986) <= 24 || Math.Abs(y - Drop - 1068) <= 24).Take(2).ToList() is [var middle] ? middle : null;
    }

    public bool FiveVisible(int y) => Golden(1512, 1599, 4, y - 29) >= 14 && Golden(1512, 1599, 4, y + 26) >= 14;

    /// <summary>A border is a narrow light vertical stroke, unlike the edge of a progress fill.
    /// Looks across the height of a bar, so that text doesn't count.</summary>
    public int Stroke(int from, int to, int y)
    {
        int Light(int x)
        {
            var sum = 0;
            for (var row = y - 21; row <= y + 21; row++)
            {
                var p = bytes + (long)row * stride + x * 4;
                sum += p[2] + 2 * p[1] + p[0];
            }
            return sum / (43 * 4);
        }
        var best = int.MinValue;
        for (var x = from; x <= to; x++) best = Math.Max(best, 2 * Light(x) - Light(x - 3) - Light(x + 3));
        return best;
    }
}

/// <summary>Reads a factory menu that is scaled to its reference width.</summary>
internal static class FactoryReader
{
    /// <summary>The storage number. A slightly different cut helps with digits that touch, like in 98,116.</summary>
    private static readonly SKRectI[] Badge = [SKRectI.Create(843, 23, 254, 53), SKRectI.Create(843, 28, 254, 46)];
    private static SKRectI[] WaitingArea(int drop) => [SKRectI.Create(1440, 1060 + drop, 203, 65)];

    /// <summary>A quick look at the button alone, without reading any text.</summary>
    public static BuildPlace? Place(SKBitmap panel, Box area) =>
        FactoryPixels.Of(panel) is { } pixels && pixels.ButtonY() is { } y
            ? new BuildPlace(area.Y + (y + 27.0) / panel.Height * area.H, y > 1028 + pixels.Drop) : null;

    /// <summary>Whether every way of reading gives these counters. Some may fail, but none may differ.</summary>
    public static bool Agree(SKBitmap panel, FactoryView view, Reader reader, Storage storage)
    {
        bool Sure(SKRectI[] boxes, int value, Func<string, int?> parse)
        {
            var seen = new List<int>();
            foreach (var box in boxes)
            {
                if (seen.Count >= 2) break;
                for (var pass = 0; pass < Reader.FactoryPasses; pass++) if (parse(reader.Line(panel, box, pass)) is { } n) seen.Add(n);
            }
            return seen.Count >= 2 && seen.All(n => n == value);
        }
        if (view.Active + view.Waiting != storage.Pending || !Sure(Badge, storage.Stored, FactoryText.Number)) return false;
        // Without waiting items there is no number to misread. The bars themselves are counted.
        return view.Waiting == 0 || Sure(WaitingArea(panel.Height - Menu.Height), view.Waiting!.Value, FactoryText.Waiting);
    }

    private static int? Count(SKBitmap panel, Reader reader, SKRectI[] boxes, string page, Func<string, int?> parse)
    {
        List<int?> votes = [parse(page)];
        foreach (var box in boxes)
            for (var pass = 0; pass < Reader.FactoryPasses; pass++)
            {
                votes.Add(parse(reader.Line(panel, box, pass)));
                if (FactoryText.Agreed(votes) is { } good) return good;
            }
        return null;
    }

    /// <summary>How many items are being built. Each has its own bar, and the bars share the width: two for the Rocket Factory's
    /// lines and one for the Munitions Factory's. Every bar needs its name and its border, so a covered or misread one can't be missed.</summary>
    private static int? Bars(IReadOnlyList<LabelBox> labels, FactoryPixels pixels, int y, bool waiting)
    {
        var names = labels.Where(l => Math.Abs(l.Box.MidY - y) <= 24 && l.Box.X < (waiting ? 1400 : 1590) && l.Text.Count(char.IsLetter) >= 3 && !l.Key.Contains("WAITING"))
            .Select(l => l.Box.X).Order().ToList();
        var end = waiting ? 1418 : 1635;
        var n = names.Count;
        int Left(int k, int of) => 34 + k * (end - 21) / of;
        bool Border(int k) => pixels.Stroke(Left(k, n) - 42, Left(k, n) + 22, y) >= 22;
        if (n is < 1 or > 3 || names.Where((x, k) => Math.Abs(x - (Left(k, n) + 13)) >= 29).Any() || Enumerable.Range(1, n - 1).Any(k => !Border(k))) return null;
        // One name alone must not hide another bar. Where two bars meet there are two borders
        // close together. The edge of the progress fill is only one.
        bool Meeting(int x) => Enumerable.Range(x - 42, 53).Any(at => pixels.Stroke(at, at, y) >= 22 && pixels.Stroke(at + 10, at + 14, y) >= 22);
        return n == 1 && (Meeting(Left(1, 2)) || Meeting(Left(1, 3)) || Meeting(Left(2, 3))) ? null : n;
    }

    /// <summary>Null if this isn't a factory menu.</summary>
    public static Menu? Read(SKBitmap panel, IReadOnlyList<LabelBox> page, Reader reader, Box area)
    {
        var labels = FactoryLocator.Joined(page);
        if (!FactoryLocator.Matches(labels) || FactoryLocator.Title(labels)?.Factory is not { } factory || FactoryPixels.Of(panel) is not { } pixels) return null;
        var drop = pixels.Drop;
        Pt At(double x, double y) => new(area.X + x / Menu.Width * area.W, area.Y + y / panel.Height * area.H);
        List<LabelBox> Lines(double low, double high, double y, double gap = 21) =>
            labels.Where(l => l.Box.MidX > low && l.Box.MidX < high && Math.Abs(l.Box.MidY - y) < gap).OrderBy(l => l.Box.MidX).ToList();
        static string Join(IEnumerable<LabelBox> parts) => string.Join(" ", parts.Select(l => l.Text));

        var stored = Count(panel, reader, Badge, Join(Lines(838, 1098, 55)), FactoryText.Number);
        var button = pixels.ButtonY();
        // A full queue turns the button grey. It only says so in the upper place.
        var upper = 986 + drop;
        var notice = Lines(1110, 1486, upper, 46).Select(l => l.Key).ToList();
        var full = button == null && (notice.Contains("QUEUEFULL") || notice.Contains("ASSEMBLYQUEUEFULL") || notice.Contains("ASSEMBLYQUEUE") && notice.Contains("FULL"));
        var idle = button > 1028 + drop;

        // The newer menu has an AUTO KEEP row above the button, which pushes the name up.
        var names = new HashSet<string>();
        foreach (var lift in new[] { 0, 86 })
        {
            var y = (idle ? 686 : 604) + drop - lift;
            var heading = Join(Lines(1100, 1630, y, 22));
            if (FactoryText.Name(heading) is { } name) { names.Add(name); continue; }
            if (names.Count > 0 || button == null && !full) continue;
            // One way of reading it can turn FATEH-110 into FATEH-1I0. Only an exact name counts, and two different ones cancel out.
            var tries = Enumerable.Range(0, Reader.FactoryPasses).Select(pass => reader.Line(panel, SKRectI.Create(1108, y - 27, 511, 48), pass)).ToList();
            var known = tries.Select(t => FactoryText.Name(t)).OfType<string>().ToHashSet();
            if (known.Count > 0) names.UnionWith(known);
            else if (FactoryText.HydraCandidate(heading) && FactoryText.HydraCandidate(tries[1]) && Lines(1100, 1620, y + 35).Any(l => l.Key.Contains("ROCKETLAUNCHER")))
                names.Add("Hydra 70");
        }
        var selected = names.Count == 1 ? names.First() : null;

        int? price = null, active = null, waiting = null;
        Pt? build = null, five = null;
        var footer = "Unreadable footer";
        if (button is { } middle)
        {
            var text = Join(Lines(1110, 1486, middle, 26));
            price = Count(panel, reader, [SKRectI.Create(1115, middle - 41, 363, 81)], text, s => FactoryText.Money(s, build: true));
            if (price != null)
            {
                // Below the lettering, so that the pointer doesn't cover the text for the next picture.
                build = At(1300, middle + 27);
                if (pixels.FiveVisible(middle) && Lines(1493, 1618, middle, 24) is [{ Key: "X5" }]) five = At(1555, middle + 27);
            }
            // Positive evidence for the tall layout. Missing text alone
            // must never turn an obscured queue into an empty one.
            if (idle && (price != null || Storage.Compact(text).StartsWith("BUILD", StringComparison.Ordinal))) (active, waiting, footer) = (0, 0, "Idle");
        }
        if (!idle)
        {
            var y = (button ?? upper) + 109;
            var text = Join(Lines(1434, 1651, y, 27));
            if (Storage.Compact(text).Contains("WAIT") || pixels.Stroke(1395, 1445, y) >= 12)
            {
                // The bars get shorter to make room for +N WAITING.
                if (Bars(labels, pixels, y, true) is { } count)
                    (active, waiting) = (count, Count(panel, reader, WaitingArea(drop), text, FactoryText.Waiting));
            }
            else if (pixels.Stroke(1595, 1651, y) >= 12 && Bars(labels, pixels, y, false) is { } count) (active, waiting) = (count, 0);
            if (active != null && waiting != null) footer = $"{active} active +{waiting} waiting";
        }

        double lower = (idle ? 1120 : 1042) + drop;
        var cards = new List<FactoryCard>();
        foreach (var label in labels)
        {
            var box = label.Box;
            if (box.MidY <= 262 || box.MidY + 52 >= lower || new[] { 408, 675, 942 }.FirstOrDefault(c => Math.Abs(c - box.MidX) < 33) is not (> 0 and var column)
                || box.X <= column - 137 || box.MaxX >= column + 137 || FactoryText.Name(label.Text, card: true) is not { } name) continue;
            if (Lines(column - 47, column + 47, box.MidY + 36, 14) is [var cost] && cost.Text.Any(char.IsDigit))
                cards.Add(new FactoryCard(name, FactoryText.Money(cost.Text), At(column, box.MidY - 45)));
        }
        var view = new FactoryView
        {
            Factory = factory, Selected = selected, Price = price, Build = build, Five = five, Cards = cards, Scroll = At(678, 560),
            AtTop = Lines(272, 550, 155, 26).Any(l => l.Key == factory.Rail[0]),
            AtBottom = labels.Count(l => l.Box.MidX is > 275 and < 1072 && l.Key == "UPGRADES") == 1 && labels.Any(l => l.Key == "ASSEMBLYQUEUE" && l.Box.MidX < 1075),
            Active = active, Waiting = waiting, Full = full,
        };
        Storage? storage = stored is { } s && active is { } a && waiting is { } w && a + w <= FactoryText.Most ? new Storage(s, a + w) : null;
        return new Menu(labels, storage, area)
        {
            Panel = panel, Factory = view,
            Reading = new Reading { Menu = true, Badge = stored == null ? "Unreadable storage" : $"{stored} STORAGE", Queue = footer, Storage = storage },
        };
    }
}
