using ZXing;
using ZXing.Common;
using ZXing.Multi.QrCode.Internal;
using ZXing.QrCode.Internal;

namespace NAPS2.Scan;

internal static class NamingQrRetry
{
    internal static string[] Read(LuminanceSource source, BarcodeReaderGeneric reader)
    {
        var bits = new HybridBinarizer(source).BlackMatrix;
        if (bits == null) return [];
        var finder = new MultiFinderPatternFinder(bits, null);
        var patterns = finder.findMulti(reader.Options.Hints);
        if (patterns == null) return [];

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pattern in patterns)
        {
            foreach (var scale in new[] { 1.0, 1.5, 2.0 })
            {
                var crop = CropAroundFinders(source, pattern, scale);
                if (crop == null) continue;
                if (reader.Decode(crop)?.Text is { } text)
                {
                    names.Add(text);
                    break;
                }
            }
        }
        return names.ToArray();
    }

    private static LuminanceSource? CropAroundFinders(LuminanceSource source, FinderPatternInfo pattern, double scale)
    {
        var tl = pattern.TopLeft;
        var tr = pattern.TopRight;
        var bl = pattern.BottomLeft;
        // The fourth corner is opposite the top-left finder, also on a rotated page.
        double fourthX = tr.X + bl.X - tl.X, fourthY = tr.Y + bl.Y - tl.Y;
        int margin = (int)Math.Ceiling(8 * Math.Max(tl.EstimatedModuleSize,
            Math.Max(tr.EstimatedModuleSize, bl.EstimatedModuleSize)));
        var xs = new double[] { tl.X, tr.X, bl.X, fourthX };
        var ys = new double[] { tl.Y, tr.Y, bl.Y, fourthY };
        int left = (int)Math.Floor(xs.Min()) - margin, top = (int)Math.Floor(ys.Min()) - margin;
        int width = (int)Math.Ceiling((xs.Max() + margin - left) * scale);
        int height = (int)Math.Ceiling((ys.Max() + margin - top) * scale);
        // Limit extra allocations on large scans or spurious finder groups.
        if (width <= 0 || height <= 0 || (long)width * height > 4_000_000) return null;
        var pixels = new byte[width * height];
        var gray = source.Matrix;
        for (int y = 0; y < height; y++)
        {
            double sy = top + (y + 0.5) / scale - 0.5;
            int y0 = (int)Math.Floor(sy);
            double dy = sy - y0;
            for (int x = 0; x < width; x++)
            {
                double sx = left + (x + 0.5) / scale - 0.5;
                int x0 = (int)Math.Floor(sx);
                if (x0 < 0 || x0 + 1 >= source.Width || y0 < 0 || y0 + 1 >= source.Height)
                {
                    pixels[y * width + x] = 255;
                    continue;
                }
                int i = y0 * source.Width + x0;
                double dx = sx - x0;
                double upper = gray[i] + dx * (gray[i + 1] - gray[i]);
                i += source.Width;
                double lower = gray[i] + dx * (gray[i + 1] - gray[i]);
                pixels[y * width + x] = (byte)(upper + dy * (lower - upper));
            }
        }
        return new RGBLuminanceSource(pixels, width, height, RGBLuminanceSource.BitmapFormat.Gray8);
    }
}
