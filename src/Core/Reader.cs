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
    private static readonly RapidOcrOptions Line = RapidOcrOptions.Default with { DoAngle = false, TextScore = 0.7f };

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

    private List<LabelBox> Read(SKBitmap image, RapidOcrOptions options) =>
        ocr.Detect(image, options).TextBlocks.Select(b =>
        {
            double x0 = b.BoxPoints.Min(p => p.X), x1 = b.BoxPoints.Max(p => p.X);
            double y0 = b.BoxPoints.Min(p => p.Y), y1 = b.BoxPoints.Max(p => p.Y);
            return new LabelBox(b.Text ?? "", new Box(x0, y0, x1 - x0, y1 - y0));
        }).ToList();

    /// <summary>Two independent readings of the counters: the whole page and tight strips.
    /// One may be unreadable. If both can be read they must agree.</summary>
    public Storage? Counters(SKBitmap panel, IReadOnlyList<LabelBox> labels)
    {
        var page = Parse(Join(labels, 1100, 1535, 86), Join(labels, 0, 650, 1015));
        var strips = Parse(Strip(panel, SKRectI.Create(1154, 61, 368, 50)), Strip(panel, SKRectI.Create(35, 990, 600, 50)));
        if (page is { } a && strips is { } b && a != b) return null;
        return page ?? strips;
    }

    private static Storage? Parse(string? header, string? footer) =>
        header != null && footer != null ? Storage.Parse(header, footer) : null;

    private static string? Join(IEnumerable<LabelBox> labels, double left, double right, double y)
    {
        var parts = labels.Where(l => Math.Abs(l.Box.MidY - y) < 18 && l.Box.X >= left && l.Box.MaxX <= right)
            .OrderBy(l => l.Box.X).Select(l => l.Text).ToList();
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private string? Strip(SKBitmap panel, SKRectI rect)
    {
        using var crop = new SKBitmap();
        if (!panel.ExtractSubset(crop, rect)) return null;
        using var copy = crop.Copy();
        // The detector can split one line at a gap. Rejoin in reading order.
        var parts = Read(copy, Line).OrderBy(l => l.Box.X).Select(l => l.Text).ToList();
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    public void Dispose() => ocr.Dispose();
}
