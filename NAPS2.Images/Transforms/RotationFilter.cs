using NAPS2.Images.Bitwise;
using System.Diagnostics;

namespace NAPS2.Images.Transforms;

internal static class RotationFilter
{
    private const int Steps = 1024;
    private static readonly double[][] Kernels = { Build(2), Build(3), Build(4) };

    private static double Sinc(double x) => x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);

    private static double[] Build(int radius)
    {
        int count = 2 * radius;
        var table = new double[Steps * count];
        for (int step = 0; step < Steps; step++)
        {
            double sum = 0;
            for (int i = 0; i < count; i++)
            {
                double x = Math.Abs(i - radius + 1 - (double)step / Steps);
                double weight = radius == 2
                    ? x < 1 ? 1 + x * x * (1.5 * x - 2.5) : 2 + x * (-4 + x * (2.5 - x / 2))
                    : Sinc(x) * Sinc(x / radius);
                table[step * count + i] = weight;
                sum += weight;
            }
            for (int i = 0; i < count; i++) table[step * count + i] /= sum;
        }
        return table;
    }

    internal static IMemoryImage Apply(IMemoryImage source, double angle, int method)
    {
        var timer = Stopwatch.StartNew();
        var logical = source.UpdateLogicalPixelFormat();
        var type = logical switch
        {
            ImagePixelFormat.Gray8 or ImagePixelFormat.BW1 => SubPixelType.Gray,
            ImagePixelFormat.ARGB32 => SubPixelType.Bgra,
            _ => SubPixelType.Bgr
        };
        int channels = type == SubPixelType.Gray ? 1 : type == SubPixelType.Bgra ? 4 : 3;
        var input = new PixelInfo(source.Width, source.Height, type);
        var bytes = new byte[input.Length];
        new CopyBitwiseImageOp().Perform(source, bytes, input);
        bool swap = angle is > 45 and < 135 or > 225 and < 315;
        int w = swap ? source.Height : source.Width, h = swap ? source.Width : source.Height;
        var output = new PixelInfo(w, h, type);
        var dest = new byte[output.Length];
        Resample(bytes, source.Width, source.Height, dest, w, h, channels, angle, method);
        var result = source.ImageContext.Create(w, h, channels == 4 ? ImagePixelFormat.ARGB32 : ImagePixelFormat.RGB24);
        try
        {
            new CopyBitwiseImageOp().Perform(dest, output, result);
            result.SetResolution(swap ? source.VerticalResolution : source.HorizontalResolution,
                swap ? source.HorizontalResolution : source.VerticalResolution);
            result.OriginalFileFormat = source.OriginalFileFormat;
            string filter = method == 1 ? "Bicubic" : $"Lanczos{method + 1}";
            source.ImageContext.Rotation?.Report($"Поворот {angle:F2}°, {filter}, {timer.ElapsedMilliseconds} мс");
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    // Inverse mapping through pixel centers, with a white margin outside the scan.
    internal static void Resample(byte[] src, int width, int height, byte[] dest, int w, int h, int channels,
        double angle, int method)
    {
        int radius = method + 1, count = 2 * radius;
        var kernel = Kernels[method - 1];
        double cos = Math.Cos(angle * Math.PI / 180), sin = Math.Sin(angle * Math.PI / 180);
        Parallel.For(0, h, y =>
        {
            double dy = y - (h - 1) * 0.5;
            for (int x = 0; x < w; x++)
            {
                double dx = x - (w - 1) * 0.5;
                double sx = dx * cos + dy * sin + (width - 1) * 0.5;
                double sy = dy * cos - dx * sin + (height - 1) * 0.5;
                int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
                int kx = Math.Min(Steps - 1, (int)((sx - ix) * Steps)) * count;
                int ky = Math.Min(Steps - 1, (int)((sy - iy) * Steps)) * count;
                for (int c = 0; c < channels; c++)
                {
                    double value = 0;
                    for (int j = 0; j < count; j++)
                    {
                        int py = iy + j - radius + 1;
                        double row = 0;
                        for (int i = 0; i < count; i++)
                        {
                            int px = ix + i - radius + 1;
                            int pixel = (uint)px < width && (uint)py < height
                                ? src[(py * width + px) * channels + c] : 255;
                            row += pixel * kernel[kx + i];
                        }
                        value += row * kernel[ky + j];
                    }
                    dest[(y * w + x) * channels + c] = (byte)Math.Max(0, Math.Min(255, (int)(value + 0.5)));
                }
            }
        });
    }
}
