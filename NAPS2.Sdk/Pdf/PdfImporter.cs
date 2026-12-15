using NAPS2.ImportExport;
using NAPS2.Pdf.Pdfium;
using NAPS2.Scan;

namespace NAPS2.Pdf;

/// <summary>
/// Imports PDF files.
/// </summary>
public class PdfImporter
{
    private const int MAX_PASSWORD_ATTEMPTS = 5;

    private readonly ScanningContext _scanningContext;
    private readonly IPdfPasswordProvider? _pdfPasswordProvider;

    public PdfImporter(ScanningContext scanningContext, IPdfPasswordProvider? pdfPasswordProvider = null)
    {
        _scanningContext = scanningContext;
        _pdfPasswordProvider = pdfPasswordProvider;
    }

    public IAsyncEnumerable<ProcessedImage> Import(string filePath, ImportParams? importParams = null,
        ProgressHandler progress = default) => Import(new InputPathOrStream(filePath, null, null), importParams, progress);

    public IAsyncEnumerable<ProcessedImage> Import(Stream stream, ImportParams? importParams = null,
        ProgressHandler progress = default) => Import(new InputPathOrStream(null, stream, null), importParams, progress);

    internal IAsyncEnumerable<ProcessedImage> Import(InputPathOrStream input, ImportParams? importParams = null,
        ProgressHandler progress = default)
    {
        importParams ??= new ImportParams();
        return AsyncProducers.RunProducer<ProcessedImage>(produceImage =>
        {
            if (progress.IsCancellationRequested) return;

            lock (PdfiumNativeLibrary.Instance)
            {
                using var document = LoadDocument(input, importParams);
                if (document == null) return;
                progress.Report(0, document.PageCount);

                // TODO: Maybe do a permissions check

                // TODO: Make sure to test slices (both unit and command line)
                using var pages = importParams.Slice
                    .Indices(document.PageCount)
                    .Select(index => document.GetPage(index))
                    .ToDisposableList();

                int i = 0;
                foreach (var page in pages.InnerList)
                {
                    if (progress.IsCancellationRequested) return;
                    var image = GetImageFromPage(page, importParams);
                    if (input.FilePath != null)
                    {
                        image = image.WithPostProcessingData(
                            image.PostProcessingData with { OriginalFilePath = input.FilePath }, true);
                    }
                    progress.Report(++i, document.PageCount);
                    produceImage(image);
                }
            }
        });
    }

    private PdfDocument? LoadDocument(InputPathOrStream input, ImportParams importParams)
    {
        PdfDocument? doc = null;
        try
        {
            var password = importParams.Password;
            var passwordAttempts = 0;
            while (passwordAttempts < MAX_PASSWORD_ATTEMPTS)
            {
                try
                {
                    doc = input.LoadPdfDoc(password);
                    break;
                }
                catch (PdfiumException ex) when (ex.ErrorCode == PdfiumErrorCode.PasswordNeeded &&
                                                 _pdfPasswordProvider != null)
                {
                    if (!_pdfPasswordProvider.ProvidePassword(input.FileName, passwordAttempts++, out password))
                    {
                        return null;
                    }
                }
                catch (PdfiumException ex) when (ex.ErrorCode == PdfiumErrorCode.FileNotFoundOrUnavailable)
                {
                    if (input.FilePath != null && !File.Exists(input.FilePath))
                    {
                        throw new FileNotFoundException($"Could not find pdf file: '{input.FilePath}'");
                    }
                    if (input.FilePath != null)
                    {
                        throw new IOException($"Could not open pdf file for reading: '{input.FilePath}'");
                    }
                    throw new IOException("Could not open pdf file for reading");
                }
            }
            return doc;
        }
        catch (Exception)
        {
            doc?.Dispose();
            throw;
        }
    }

    private ProcessedImage GetImageFromPage(PdfPage page, ImportParams importParams)
    {
        // Keep /Rotate on the source page. Extracting it into a bitmap would bake in
        // the orientation and could recompress the JPEG on the next save.
        if (_scanningContext.ImageContext.Rotation != null && page.Rotation != 0)
            return ExportRawPdfPage(page, importParams);

        using var storage = PdfiumImageExtractor.GetSingleImage(_scanningContext.ImageContext, page, false);
        if (storage != null)
        {
            var pageSize = new PageSize((decimal) page.Width / 72, (decimal) page.Height / 72, PageSizeUnit.Inch);
            var image = ImportScan(page, storage, pageSize);
            return ImportPostProcessor.AddPostProcessingData(
                image,
                storage,
                importParams.ThumbnailSize,
                importParams.BarcodeDetectionOptions,
                true);
        }

        return ExportRawPdfPage(page, importParams);
    }

    private ProcessedImage ImportScan(PdfPage page, IMemoryImage scan, PageSize pageSize)
    {
        var settings = _scanningContext.ImageContext.Rotation;
        if (settings == null) return _scanningContext.CreateProcessedImage(scan, false, -1, pageSize);
        using var obj = PdfiumImageExtractor.GetSingleImageObject(page, false);
        if (obj == null || !obj.HasImageFilters("DCTDecode"))
            return _scanningContext.CreateProcessedImage(scan, true, -1, pageSize);

        var bytes = obj.GetImageDataRaw();
        using var stream = new MemoryStream(bytes);
        var header = JpegFormatHelper.ReadHeader(stream);
        // Keep the embedded bytes only when they represent the entire displayed page.
        // PDFs frequently override (or omit) the JPEG's own DPI.
        if (page.Rotation == 0 && !obj.HasTransparency && obj.ImageMetadata.Colorspace == Colorspace.DeviceRgb &&
            header is { IsBaseline: true, NumComponents: 3 } && header.Width == scan.Width && header.Height == scan.Height &&
            Math.Abs(header.HorizontalDpi - scan.HorizontalResolution) <= 1 &&
            Math.Abs(header.VerticalDpi - scan.VerticalResolution) <= 1 &&
            _scanningContext.FileStorageManager is { } files)
        {
            string path = files.NextFilePath() + ".jpg";
            File.WriteAllBytes(path, bytes);
            return _scanningContext.CreateProcessedImage(new ImageFileStorage(path), false, -1, pageSize);
        }
        stream.Position = 0;
        int quality = JpegQuality.Estimate(stream, settings.Report);
        return _scanningContext.CreateProcessedImage(scan, false, quality > 0 ? quality : settings.Fallback, pageSize);
    }

    private ProcessedImage ExportRawPdfPage(PdfPage page, ImportParams importParams)
    {
        IImageStorage storage;
        using var document = PdfDocument.CreateNew();
        document.ImportPage(page);
        if (_scanningContext.FileStorageManager != null)
        {
            string pdfPath = _scanningContext.FileStorageManager.NextFilePath() + ".pdf";
            document.Save(pdfPath);
            storage = new ImageFileStorage(pdfPath);
        }
        else
        {
            var stream = new MemoryStream();
            document.Save(stream);
            storage = new ImageMemoryStorage(stream, ".pdf");
        }

        var image = _scanningContext.CreateProcessedImage(storage);
        return ImportPostProcessor.AddPostProcessingData(
            image,
            null,
            importParams.ThumbnailSize,
            importParams.BarcodeDetectionOptions,
            true);
    }
}