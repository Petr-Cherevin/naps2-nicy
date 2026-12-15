using NAPS2.ImportExport;

namespace NAPS2.Pdf;

// A prediction is cheap (no rasterization). The exporter confirms the actual format
// after pixel-format optimization, which can still select lossless for a 1-bit scan.
internal sealed record PdfEncodingInfo(bool Jpeg, int OriginalQuality, int Quality, int? Method,
    bool Rotated, bool Cropped, bool Redacted, bool Other, bool Pdf)
{
    internal static PdfEncodingInfo? Predict(ProcessedImage image, bool replaceOcr)
    {
        var transforms = image.TransformState.Transforms;
        var options = image.ImageContext.Rotation;
        bool pdf = PdfExporter.IsPdfStorage(image.Storage);
        if (transforms.Count == 0)
        {
            if (pdf)
            {
                if (!replaceOcr || PdfiumPageTextReader.GetTextKind(image.Storage) != PdfPageTextKind.HiddenOverScan)
                    return null;
            }
            else if (image.IsUntransformedJpegFile(out var path))
            {
                using var file = File.OpenRead(path);
                if (JpegFormatHelper.ReadHeader(file) is { NumComponents: > 1, IsBaseline: true }) return null;
            }
            else return null;
        }
        if (PdfExporter.QuarterTurn(image) != null &&
            (!pdf || !replaceOcr || PdfiumPageTextReader.GetTextKind(image.Storage) != PdfPageTextKind.HiddenOverScan))
            return null;
        if (options?.Preserve == true && transforms is [RotationTransform rotation] &&
            (!pdf || (!replaceOcr && Math.Abs(Math.IEEERemainder(rotation.Angle, 360)) < 45 &&
             PdfiumPageTextReader.GetTextKind(image.Storage) == PdfPageTextKind.HiddenOverScan))) return null;

        var metadata = image.Metadata;
        int original = metadata.Quality;
        if (options != null && transforms.Any(t => t is RotationTransform))
            metadata = PdfExporter.RotationMetadata(image, options with { Report = _ => { } }, out original);
        bool png = image.Storage switch
        {
            ImageFileStorage f => Path.GetExtension(f.FullPath).Equals(".png", StringComparison.OrdinalIgnoreCase),
            ImageMemoryStorage m => m.TypeHint == ".png",
            IMemoryImage im => im.OriginalFileFormat == ImageFileFormat.Png,
            _ => false
        };
        if (transforms.OfType<FileFormatTransform>().LastOrDefault() is { } format)
            png = format.Format == ImageFileFormat.Png;
        bool jpeg = !metadata.Lossless && !png && transforms.LastOrDefault() is not BlackWhiteTransform;
        return Describe(image, options, original, metadata.Quality, jpeg);
    }

    internal static PdfEncodingInfo? Describe(ProcessedImage image, RotationOptions? options, int original,
        int quality, bool jpeg)
    {
        var edits = image.TransformState.Transforms;
        bool pdf = PdfExporter.IsPdfStorage(image.Storage);
        if (!jpeg && edits.Count == 0 && !pdf) return null;
        bool interpolate = edits.OfType<RotationTransform>().Any(r =>
            Math.Abs(Math.IEEERemainder(r.Angle, 90)) >= RotationTransform.TOLERANCE);
        return new(jpeg, original, quality, interpolate ? options?.Method ?? 0 : null,
            edits.Any(t => t is RotationTransform), edits.Any(t => t is CropTransform),
            edits.Any(t => t is RedactTransform),
            edits.Any(t => t is not (RotationTransform or CropTransform or RedactTransform)), pdf);
    }
}
