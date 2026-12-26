using SkiaSharp;

namespace AssemblyDesk;

/// <summary>Finds possible menu crops in window pixels. The caller still has
/// to verify the title, tabs and queue with OCR before using any coordinates.</summary>
public static unsafe class PanelLocator
{
    public static List<SKRectI> Candidates(SKBitmap image)
    {
        int w = image.Width, h = image.Height;
        var found = new List<SKRectI>();
        if (w < 415 || h < 288) return found;
        if (image.ColorType != SKColorType.Bgra8888) throw new ArgumentException("Expected BGRA pixels");
        var bytes = (byte*)image.GetPixels();
        var stride = image.RowBytes;

        // The 1660 x 1150 reference crop contains a solid 1640 x 14
        // gold stripe at (10, 12). Allow for display profiles.
        bool Gold(int x, int y)
        {
            var p = bytes + (long)y * stride + x * 4;
            int r = p[2], g = p[1], b = p[0];
            return r is >= 145 and <= 235 && g >= 110 && r - g is >= 8 and <= 67 && g - b is >= 18 and <= 115;
        }

        SKRectI? Crop(int x, int y, int span)
        {
            var limit = Math.Max(8, span / 55);
            int top = y, end = y + 1;
            while (top > 0 && y - top <= limit && Gold(x, top - 1)) top--;
            while (end < h && end - top <= limit && Gold(x, end)) end++;
            if (end - top < Math.Max(2, span / 225) || end - top > limit) return null;
            var row = (top + end) / 2;
            int left = x, right = x + 1;
            while (left > 0 && Gold(left - 1, row)) left--;
            while (right < w && Gold(right, row)) right++;
            var width = right - left;
            if (width < 400 || Math.Abs(width - span) > Math.Max(15, span / 50)) return null;
            var scale = width / 1640.0;
            var rect = SKRectI.Create((int)Math.Round(left - 10 * scale), (int)Math.Round(top - 12 * scale),
                                      (int)Math.Round(1660 * scale), (int)Math.Round(1150 * scale));
            if (rect.Left < 0 || rect.Top < 0 || rect.Right > w || rect.Bottom > h) return null;
            // The empty band below the title is dark across the entire menu.
            var bandY = (int)(rect.Top + rect.Height * 145.0 / 1150);
            for (var n = 1; n <= 3; n++)
            {
                var p = bytes + (long)bandY * stride + (rect.Left + rect.Width * n / 4) * 4;
                if (Math.Max(p[0], Math.Max(p[1], p[2])) > 83) return null;
            }
            return rect;
        }

        for (var y = 0; y < h - 260; y += 2)
        {
            var x = 0;
            while (x < w - 395)
            {
                if (!Gold(x, y)) { x += 6; continue; }
                var start = x;
                do x += 6; while (x < w && Gold(x, y));
                var span = x - start;
                if (span < 396 || Crop(start + span / 2, y, span) is not { } rect || found.Any(f => f.IntersectsWith(rect))) continue;
                found.Add(rect);
            }
        }
        return found.OrderByDescending(r => r.Width).Take(3).ToList();
    }
}
