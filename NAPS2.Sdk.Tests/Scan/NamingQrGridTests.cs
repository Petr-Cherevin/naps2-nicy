using NAPS2.Scan;
using Xunit;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace NAPS2.Sdk.Tests.Scan;

public class NamingQrGridTests
{
    [Theory]
    [InlineData(0.7, 24)]
    [InlineData(-14, 150)]
    [InlineData(45, 296)]
    public void RecoversRotatedSymbols(double angle, int length)
    {
        const int size = 440;
        const int canvas = 640;
        string value = new string('a', length);
        var bits = new QRCodeWriter().encode(value, BarcodeFormat.QR_CODE, size, size);
        var pixels = new byte[canvas * canvas];
        double cos = Math.Cos(angle * Math.PI / 180), sin = Math.Sin(angle * Math.PI / 180);
        for (int y = 0; y < canvas; y++)
        for (int x = 0; x < canvas; x++)
        {
            double dx = x - canvas / 2.0, dy = y - canvas / 2.0;
            int sx = (int)Math.Round(dx * cos - dy * sin + size / 2.0);
            int sy = (int)Math.Round(dx * sin + dy * cos + size / 2.0);
            pixels[y * canvas + x] = sx >= 0 && sy >= 0 && sx < size && sy < size && bits[sx, sy]
                ? (byte)0 : (byte)255;
        }

        var source = new RGBLuminanceSource(pixels, canvas, canvas, RGBLuminanceSource.BitmapFormat.Gray8);
        var result = NamingQrGrid.Read(source, new DecodingOptions(), null, default, false);
        Assert.Equal(value, Assert.Single(result));
    }
}
