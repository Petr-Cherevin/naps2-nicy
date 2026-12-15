using NAPS2.Ocr;
using NAPS2.Pdf;
using NAPS2.Pdf.Pdfium;
using NAPS2.Sdk.Tests.Asserts;
using Xunit;

namespace NAPS2.Sdk.Tests.Images;

public class RotationTests : ContextualTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void FilterPreservesDimensionsAndDpi(int method)
    {
        ImageContext.Rotation = new RotationOptions(method, true, true, 0, 90, 87, _ => { });
        using var original = LoadImage(ImageResources.dog_gray);
        using var result = original.Clone().PerformTransform(new RotationTransform(1.25));
        Assert.Equal(original.Width, result.Width);
        Assert.Equal(original.Height, result.Height);
        Assert.Equal(original.HorizontalResolution, result.HorizontalResolution, 1);
        Assert.Equal(original.VerticalResolution, result.VerticalResolution, 1);
    }

    [Fact]
    public void FineDeskewUsesHundredths()
    {
        using var image = LoadImage(ImageResources.skewed);
        var angle = Deskewer.GetSkewAngle(image, true);
        Assert.InRange(angle, 15.5, 16.5);
        Assert.Equal(Math.Round(angle, 2), angle);
    }

    [Theory]
    [InlineData(true, 0, 87)]
    [InlineData(false, 0, 87)]
    [InlineData(false, 1, 89)]
    [InlineData(false, 2, 91)]
    public async Task RotatedJpegWithOcr(bool preserve, int mode, int expected)
    {
        SetUpFileStorage();
        SetUpFakeOcr(ifNoMatch: "rotation", delay: 0);
        ImageContext.Rotation = new RotationOptions(2, true, preserve, mode, 91, 85, _ => { });
        using var original = LoadImage(ImageResources.dog);
        var bytes = original.SaveToMemoryStream(ImageFileFormat.Jpeg, new ImageSaveOptions { Quality = 87 }).ToArray();
        var input = P("scan.jpg");
        File.WriteAllBytes(input, bytes);
        using var image = ScanningContext.CreateProcessedImage(new ImageFileStorage(input));
        using var rotated = image.WithTransform(new RotationTransform(1.25));
        var output = P("rotated.pdf");
        var anticipated = PdfEncodingInfo.Predict(rotated, false);
        var reports = new List<PdfEncodingInfo?>();
        var parameters = new PdfExportParams { EncodingReported = (_, info) => reports.Add(info) };
        Assert.True(await new PdfExporter(ScanningContext).Export(output, [rotated], parameters, new OcrParams("eng")));
        var confirmed = Assert.Single(reports);
        Assert.Equal(anticipated, confirmed);
        if (preserve) Assert.Null(confirmed);
        else
        {
            Assert.True(confirmed!.Jpeg);
            Assert.Equal(87, confirmed.OriginalQuality);
            Assert.Equal(expected, confirmed.Quality);
            Assert.Equal(2, confirmed.Method);
        }
        PdfAsserts.AssertContainsTextOnce("rotation", output);
        lock (PdfiumNativeLibrary.Instance)
        {
            using var doc = PdfDocument.Load(output);
            using var page = doc.GetPage(0);
            using var obj = Enumerable.Range(0, page.ObjectCount).Select(page.GetObject).Single(o => o.IsImage);
            var actual = obj.GetImageDataRaw();
            Assert.Equal(preserve, bytes.SequenceEqual(actual));
            Assert.Equal(preserve, Math.Abs(obj.Matrix.b) > 0.1);
            Assert.Equal(expected, JpegQuality.Estimate(new MemoryStream(actual), _ => { }));
        }
    }
}
