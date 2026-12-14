using System.Threading;
using ZXing;
using ZXing.Common;
using ZXing.QrCode.Internal;

namespace NAPS2.Scan;

/// <summary>Recover a printed QR grid from the centers of the three isolated finder squares.</summary>
internal sealed class NamingQrGrid
{
    private readonly byte[] _gray;
    private readonly int _width;
    private readonly int _height;
    private readonly CancellationToken _token;
    private readonly record struct Finder(double X, double Y, double Pitch);

    private NamingQrGrid(LuminanceSource source, CancellationToken token)
    {
        _gray = source.Matrix;
        _width = source.Width;
        _height = source.Height;
        _token = token;
    }

    internal static string[] Read(LuminanceSource source, DecodingOptions options, Action<string>? report,
        CancellationToken token, bool firstOnly)
    {
        var grid = new NamingQrGrid(source, token);
        var finders = grid.FindCenters();
        var results = new HashSet<string>(StringComparer.Ordinal);
        // Bound work even on patterned backgrounds with many false candidates.
        int attempts = 0;
        foreach (var corner in finders)
        {
            token.ThrowIfCancellationRequested();
            foreach (var right in finders)
            {
                double ux = right.X - corner.X, uy = right.Y - corner.Y;
                double span = Math.Sqrt(ux * ux + uy * uy);
                if (span < 8 * corner.Pitch || span > 240 * corner.Pitch) continue;
                foreach (var bottom in finders)
                {
                    double vx = bottom.X - corner.X, vy = bottom.Y - corner.Y;
                    // The ordered pair must form a clockwise, approximately square frame.
                    if (ux * vy <= uy * vx || Math.Abs(ux * vx + uy * vy) > 0.15 * span * span ||
                        Math.Abs(span - Math.Sqrt(vx * vx + vy * vy)) > 0.15 * span) continue;
                    if (++attempts > 512) return results.ToArray();
                    var pitch = (corner.Pitch + right.Pitch + bottom.Pitch) / 3;
                    int size = grid.FindSize(corner, ux, uy, vx, vy, span / pitch);
                    if (size == 0) continue;
                    var bits = new BitMatrix(size);
                    for (int y = 0; y < size; y++)
                    {
                        token.ThrowIfCancellationRequested();
                        for (int x = 0; x < size; x++)
                        {
                            double u = (x - 3.0) / (size - 7), v = (y - 3.0) / (size - 7);
                            bits[x, y] = grid.Dark(corner.X + u * ux + v * vx, corner.Y + u * uy + v * vy);
                        }
                    }
                    // Only accept data validated by ZXing, never the geometry estimate alone.
                    var text = new Decoder().decode(bits, options.Hints)?.Text;
                    if (string.IsNullOrEmpty(text) || !results.Add(text)) continue;
                    double angle = Math.Atan2(uy, ux) * 180 / Math.PI;
                    report?.Invoke($"QR: восстановление сетки {size}×{size}, угол {angle:F2}°");
                    if (firstOnly) return [text];
                }
            }
        }
        return results.ToArray();
    }

    // Finder centers are three modules in from each edge. The timing stripes on row
    // and column six alternate black/white and disambiguate similar module pitches.
    private int FindSize(Finder corner, double ux, double uy, double vx, double vy, double modules)
    {
        int best = 0;
        double bestError = 0.25;
        for (int size = 21; size <= 177; size += 4)
        {
            _token.ThrowIfCancellationRequested();
            double step = 1.0 / (size - 7);
            double ratio = modules * step;
            if (ratio < 0.65 || ratio > 1.4) continue;
            int errors = 0;
            for (int i = 8; i < size - 8; i++)
            {
                bool expected = i % 2 == 0;
                double a = (i - 3) * step, b = 3 * step;
                if (Dark(corner.X + a * ux + b * vx, corner.Y + a * uy + b * vy) != expected) errors++;
                if (Dark(corner.X + b * ux + a * vx, corner.Y + b * uy + a * vy) != expected) errors++;
            }
            double error = errors / (2.0 * (size - 16));
            if (error >= bestError) continue;
            bestError = error;
            best = size;
        }
        return best;
    }

    private List<Finder> FindCenters()
    {
        var centers = new List<Finder>();
        var visited = new System.Collections.BitArray(_gray.Length);
        var pending = new Queue<int>();
        for (int start = 0; start < _gray.Length; start++)
        {
            if ((start & 16383) == 0) _token.ThrowIfCancellationRequested();
            if (_gray[start] >= 128 || visited[start]) continue;
            int left = _width, top = _height, right = 0, bottom = 0, count = 0;
            long sumX = 0, sumY = 0;
            Enqueue(start);
            while (pending.Count > 0)
            {
                int index = pending.Dequeue();
                int y = index / _width, x = index - y * _width;
                if ((++count & 4095) == 0) _token.ThrowIfCancellationRequested();
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
                sumX += x;
                sumY += y;
                if (x > 0) Enqueue(index - 1);
                if (x < _width - 1) Enqueue(index + 1);
                if (y > 0) Enqueue(index - _width);
                if (y < _height - 1) Enqueue(index + _width);
            }
            int w = right - left + 1, h = bottom - top + 1;
            if (Math.Min(w, h) < 5 || Math.Max(w, h) > 1.5 * Math.Min(w, h) || count < 0.42 * w * h) continue;
            var center = new Finder((double)sumX / count, (double)sumY / count, Math.Sqrt(count) / 3);
            if (Ring(center, 1) > 0.9 && Ring(center, 2.25) < 0.35 && Ring(center, 3.35) > 0.45)
            {
                centers.Add(center);
                if (centers.Count >= 128) break;
            }
        }
        return centers;

        void Enqueue(int index)
        {
            if (_gray[index] >= 128 || visited[index]) return;
            visited[index] = true;
            pending.Enqueue(index);
        }
    }

    private static readonly (double X, double Y)[] Directions = Enumerable.Range(0, 64)
        .Select(i => (Math.Cos(i * Math.PI / 32), Math.Sin(i * Math.PI / 32))).ToArray();

    private double Ring(Finder center, double radius)
    {
        int dark = 0;
        double distance = radius * center.Pitch;
        foreach (var direction in Directions)
        {
            if (Dark(center.X + distance * direction.X, center.Y + distance * direction.Y)) dark++;
        }
        return (double)dark / Directions.Length;
    }

    private bool Dark(double x, double y)
    {
        if (x < 0 || y < 0 || x >= _width - 1 || y >= _height - 1) return false;
        int offset = (int)y * _width + (int)x;
        double dx = x - (int)x, dy = y - (int)y;
        double top = _gray[offset] * (1 - dx) + _gray[offset + 1] * dx;
        double bottom = _gray[offset + _width] * (1 - dx) + _gray[offset + _width + 1] * dx;
        return top * (1 - dy) + bottom * dy < 127.5;
    }
}
