using System.Threading;
using ZXing;

namespace NAPS2.Scan;

internal static class NamingQrRegions
{
    // Printed QR symbols form compact clusters of tiles containing both ink and paper.
    private const int Tile = 12;
    private const int Margin = 20;

    internal static string[] Read(LuminanceSource source, BarcodeReaderGeneric reader, Action<string>? report,
        CancellationToken token, bool firstOnly)
    {
        int cols = (source.Width + Tile - 1) / Tile, rows = (source.Height + Tile - 1) / Tile;
        var active = new bool[cols * rows];
        var pixels = source.Matrix;
        for (int ty = 0; ty < rows; ty++)
        for (int tx = 0; tx < cols; tx++)
        {
            if (tx == 0) token.ThrowIfCancellationRequested();
            int x0 = tx * Tile, y0 = ty * Tile;
            int x1 = Math.Min(x0 + Tile, source.Width), y1 = Math.Min(y0 + Tile, source.Height);
            int ink = 0, area = (x1 - x0) * (y1 - y0);
            for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
                if (pixels[y * source.Width + x] < 150) ink++;
            active[ty * cols + tx] = ink * 100 > 15 * area && ink * 100 < 98 * area;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<int>();
        for (int start = 0; start < active.Length; start++)
        {
            if (!active[start]) continue;
            active[start] = false;
            queue.Enqueue(start);
            int left = start % cols, right = left, top = start / cols, bottom = top;
            while (queue.Count > 0)
            {
                int cell = queue.Dequeue(), x = cell % cols, y = cell / cols;
                left = Math.Min(x, left);
                right = Math.Max(x, right);
                top = Math.Min(y, top);
                bottom = Math.Max(y, bottom);
                for (int ny = Math.Max(0, y - 1); ny <= Math.Min(rows - 1, y + 1); ny++)
                for (int nx = Math.Max(0, x - 1); nx <= Math.Min(cols - 1, x + 1); nx++)
                {
                    int next = ny * cols + nx;
                    if (!active[next]) continue;
                    active[next] = false;
                    queue.Enqueue(next);
                }
            }

            int w = right - left + 1, h = bottom - top + 1;
            if (Math.Min(w, h) < 5 || Math.Min(w, h) < 0.65 * Math.Max(w, h)) continue;
            int width = w * Tile + Margin * 2, height = h * Tile + Margin * 2;
            if ((long)width * height > 4_000_000) continue;
            var crop = new byte[width * height];
            int x0 = left * Tile - Margin, y0 = top * Tile - Margin;
            int x1 = Math.Max(0, x0), count = Math.Min(x0 + width, source.Width) - x1;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++) crop[y * width + x] = 255;
                if (y0 + y >= 0 && y0 + y < source.Height)
                    Array.Copy(pixels, (y0 + y) * source.Width + x1, crop, y * width + x1 - x0, count);
            }
            foreach (int percent in new[] { 100, 75, 125 })
            {
                token.ThrowIfCancellationRequested();
                int dw = (int)Math.Round(width * percent / 100.0), dh = (int)Math.Round(height * percent / 100.0);
                var data = percent == 100 ? crop : Resize(crop, width, height, dw, dh);
                var gray = new RGBLuminanceSource(data, dw, dh, RGBLuminanceSource.BitmapFormat.Gray8);
                var text = reader.Decode(gray)?.Text;
                if (text == null) continue;
                names.Add(text);
                report?.Invoke($"QR: область {width}×{height}, масштаб {percent}%");
                if (firstOnly) return [text];
                break;
            }
        }
        return names.ToArray();
    }

    // Separable bicubic filtering, widening the kernel when reducing the image.
    private static byte[] Resize(byte[] src, int w, int h, int dw, int dh)
    {
        byte[] Pass(byte[] input, int width, int height, int target)
        {
            var output = new byte[target * height];
            double step = (double)width / target, radius = Math.Max(1, step);
            for (int x = 0; x < target; x++)
            {
                double center = (x + .5) * step - .5;
                int first = Math.Max(0, (int)Math.Ceiling(center - 2 * radius));
                int last = Math.Min(width - 1, (int)Math.Floor(center + 2 * radius));
                var weights = new double[last - first + 1];
                double total = 0;
                for (int i = first; i <= last; i++)
                {
                    double t = Math.Abs(center - i) / radius;
                    double weight = t <= 1 ? (1.5 * t - 2.5) * t * t + 1 : ((-.5 * t + 2.5) * t - 4) * t + 2;
                    weights[i - first] = weight;
                    total += weight;
                }
                for (int y = 0; y < height; y++)
                {
                    double sum = 0;
                    for (int i = first; i <= last; i++) sum += input[y * width + i] * weights[i - first];
                    output[x * height + y] = (byte)Math.Max(0, Math.Min(255, Math.Round(sum / total)));
                }
            }
            return output;
        }
        return Pass(Pass(src, w, h, dw), h, dw, dh);
    }
}
