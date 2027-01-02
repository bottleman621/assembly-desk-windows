using RapidOcrNet;
using SkiaSharp;

namespace AssemblyDesk;

/// <summary>Offline text recognition. Not thread-safe; use from one worker at a time.</summary>
public sealed class Reader : IDisposable
{
    private readonly RapidOcr ocr = new();
    private static readonly RapidOcrOptions Page = RapidOcrOptions.Default with
    {
        DoAngle = false, Padding = 0, ImgResize = Menu.Width, TextScore = 0.5f,
    };
    private static readonly RapidOcrOptions Single = RapidOcrOptions.Default with { DoAngle = false, TextScore = 0.7f };

    public Reader()
    {
        // Leave some processor time for the game.
        using var session = RapidOcr.GetDefaultSessionOptions(Math.Clamp(Environment.ProcessorCount / 2, 1, 6));
        // Load beside the app. The working directory can be anything.
        string Model(string name) => Path.Combine(AppContext.BaseDirectory, "models", "v5", name);
        ocr.InitModels(Model("ch_PP-OCRv5_mobile_det.onnx"), Model("ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"),
                       Model("latin_PP-OCRv5_rec_mobile_infer.onnx"), Model("ppocrv5_latin_dict.txt"), session);
    }

    public List<LabelBox> Labels(SKBitmap panel) => Read(panel, Page);

    /// <summary>Labels of a whole window, in its own pixels. Larger than a panel, because the menu may be a small part of it.</summary>
    internal List<LabelBox> Screen(SKBitmap screen) => Read(screen, Page with { ImgResize = Math.Clamp(Math.Max(screen.Width, screen.Height), Menu.Width, 2600) });

    private List<LabelBox> Read(SKBitmap image, RapidOcrOptions options) =>
        ocr.Detect(image, options).TextBlocks.Select(b =>
        {
            double x0 = b.BoxPoints.Min(p => p.X), x1 = b.BoxPoints.Max(p => p.X);
            double y0 = b.BoxPoints.Min(p => p.Y), y1 = b.BoxPoints.Max(p => p.Y);
            return new LabelBox(b.Text ?? "", new Box(x0, y0, x1 - x0, y1 - y0));
        }).ToList();

    private static readonly SKRectI BadgeArea = SKRectI.Create(1154, 61, 368, 50), QueueArea = SKRectI.Create(35, 990, 600, 50);

    /// <summary>Ways to prepare a counter line before it is read. The first is the plain one.</summary>
    private static readonly Func<SKBitmap, SKBitmap>[] Passes =
    [
        s => s.Copy(),
        // One row less moves the text within the picture, which is often enough.
        s => Draw(s, s.Width, s.Height - 1, -1, false),
        s => Draw(s, s.Width * 2, s.Height * 2, 0, true),
    ];

    /// <summary>The same for one line of the factory menu. At its own size the reader loses digits, so it is always made larger.</summary>
    private static readonly Func<SKBitmap, SKBitmap>[] LinePasses =
    [
        s => Draw(s, s.Width * 2, s.Height * 2, 0, false), s => Draw(s, s.Width * 2, s.Height * 2, 0, true),
        s => Draw(s, s.Width * 3, s.Height * 3, 0, false), s => Draw(s, s.Width * 3, s.Height * 3, 0, true),
    ];
    internal const int FactoryPasses = 4;

    private static SKBitmap Draw(SKBitmap strip, int width, int height, float top, bool negative)
    {
        var result = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(result);
        using var image = SKImage.FromBitmap(strip);
        // Dark letters on white, in grey.
        using var paint = new SKPaint { ColorFilter = negative ? SKColorFilter.CreateHighContrast(true, SKHighContrastConfigInvertStyle.InvertBrightness, 0.3f) : null };
        canvas.DrawImage(image, SKRect.Create(0, top, width, top < 0 ? strip.Height : height), new SKSamplingOptions(SKCubicResampler.Mitchell), paint);
        return result;
    }

    private static string? PageBadge(IReadOnlyList<LabelBox> labels) => Join(labels, 1100, 1535, 86);
    private static string? PageQueue(IReadOnlyList<LabelBox> labels) => Join(labels, 0, 650, 1015);

    /// <summary>Two independent readings of the counters: the whole page and tight strips.
    /// One may be unreadable. If both can be read they must agree.</summary>
    public Reading Scan(SKBitmap panel, IReadOnlyList<LabelBox> labels)
    {
        string? top = PageBadge(labels), bottom = PageQueue(labels), badge = Strip(panel, BadgeArea, 0), queue = Strip(panel, QueueArea, 0);
        var page = Parse(top, bottom);
        var strips = Parse(badge, queue);
        // A line from one reading may complete the other, because the two counts must still match.
        var storage = page is { } a && strips is { } b && a != b ? null : page ?? strips ?? Parse(top, queue) ?? Parse(badge, bottom);
        return new Reading { Badge = badge ?? top, Queue = queue ?? bottom, Storage = storage };
    }

    /// <summary>Other ways of reading the same picture, until one gives counters that <paramref name="accept"/> takes.</summary>
    public Storage? Reread(SKBitmap panel, IReadOnlyList<LabelBox> labels, Func<Storage, bool> accept)
    {
        List<string?> badges = [PageBadge(labels)], queues = [PageQueue(labels)];
        for (var pass = 0; pass < Passes.Length; pass++)
        {
            badges.Add(Strip(panel, BadgeArea, pass));
            queues.Add(Strip(panel, QueueArea, pass));
            foreach (var badge in badges)
                foreach (var queue in queues)
                    if (Parse(badge, queue) is { } found && accept(found)) return found;
        }
        return null;
    }

    /// <summary>True if at least two ways of reading the badge give these counters and none gives others. A digit
    /// misread in one picture is unlikely to come out the same in pictures prepared in other ways.
    /// Single readings often miss the slash or the infinity sign, which says nothing about the digits.</summary>
    public bool Agree(SKBitmap panel, IReadOnlyList<LabelBox> labels, Storage storage)
    {
        var queue = new[] { PageQueue(labels), Strip(panel, QueueArea, 0) };
        var found = Enumerable.Range(0, Passes.Length).Select(pass => Strip(panel, BadgeArea, pass)).Prepend(PageBadge(labels))
            .Select(badge => queue.Select(q => Parse(badge, q)).FirstOrDefault(s => s != null)).OfType<Storage>().ToList();
        return found.Count >= 2 && found.All(s => s == storage);
    }

    private static Storage? Parse(string? header, string? footer) =>
        header != null && footer != null ? Storage.Parse(header, footer) : null;

    private static string? Join(IEnumerable<LabelBox> labels, double left, double right, double y)
    {
        var parts = labels.Where(l => Math.Abs(l.Box.MidY - y) < 18 && l.Box.X >= left && l.Box.MaxX <= right)
            .OrderBy(l => l.Box.X).Select(l => l.Text).ToList();
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private string? Strip(SKBitmap panel, SKRectI rect, int pass)
    {
        using var crop = new SKBitmap();
        if (!panel.ExtractSubset(crop, rect)) return null;
        using var copy = Passes[pass](crop);
        // The detector can split one line at a gap. Rejoin in reading order.
        var parts = Read(copy, Single).OrderBy(l => l.Box.X).Select(l => l.Text).ToList();
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    /// <summary>One line of text from a part of the factory menu, or nothing if the part holds several lines.</summary>
    internal string Line(SKBitmap panel, SKRectI rect, int pass)
    {
        using var crop = new SKBitmap();
        if (!panel.ExtractSubset(crop, rect)) return "";
        using var copy = LinePasses[pass](crop);
        var parts = Read(copy, Single).OrderBy(l => l.Box.X).ToList();
        return parts.Count == 0 || parts.Any(p => Math.Abs(p.Box.MidY - parts[0].Box.MidY) >= copy.Height * 0.25) ? "" : string.Join(" ", parts.Select(l => l.Text));
    }

    public void Dispose() => ocr.Dispose();
}
