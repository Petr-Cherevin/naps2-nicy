using System.Globalization;
using System.Threading;
using NAPS2.EtoForms;
using NAPS2.ImportExport;
using NAPS2.ImportExport.Email;
using NAPS2.Ocr;

namespace NAPS2.Pdf;

internal class SavePdfOperation : OperationBase
{
    private readonly PdfExporter _pdfExporter;
    private readonly IOverwritePrompt _overwritePrompt;
    private readonly NameManager _nameManager;
    private readonly IEmailProviderFactory? _emailProviderFactory;

    public SavePdfOperation(PdfExporter pdfExporter, IOverwritePrompt overwritePrompt, NameManager nameManager,
        IEmailProviderFactory? emailProviderFactory = null)
    {
        _pdfExporter = pdfExporter;
        _overwritePrompt = overwritePrompt;
        _nameManager = nameManager;
        _emailProviderFactory = emailProviderFactory;

        AllowCancel = true;
        AllowBackground = true;
    }

    internal Action<ProcessedImage, PdfEncodingInfo?>? PageWritten { get; set; }
    internal PdfDestination? Destination { get; set; }
    internal Func<string, string, bool>? Commit { get; set; }

    private readonly List<string> _savedPaths = [];
    public IReadOnlyList<string> SavedPaths => _savedPaths;
    public string? FirstFileSaved => _savedPaths.FirstOrDefault();

    /// <summary>
    /// Saves the provided images to a PDF file with the given name, or one PDF per image if specified by the settings.
    /// </summary>
    /// <param name="fileName">The file name to save to, which may contain placeholders.</param>
    /// <param name="images">The images to save.</param>
    /// <param name="pdfSettings">The PDF settings.</param>
    /// <param name="ocrParams">The OCR parameters.</param>
    /// <param name="emailMessage">If specified, the saved file(s) are attached to the message and it is sent.</param>
    /// <param name="saveParams">How files are named and existing files are handled.</param>
    public bool Start(string fileName, ICollection<ProcessedImage> images, PdfSettings pdfSettings,
        OcrParams ocrParams, EmailMessage? emailMessage = null, SaveParams? saveParams = null,
        PdfOcrScope ocrScope = PdfOcrScope.PagesWithoutText, bool literalSinglePdf = false)
    {
        ProgressTitle = emailMessage != null ? MiscResources.EmailPdfProgress : MiscResources.SavePdfProgress;
        saveParams ??= new SaveParams();

        var subFileName = literalSinglePdf ? fileName : _nameManager.Get(fileName, NameContext.FromSaveParams(saveParams));
        if (!literalSinglePdf && Directory.Exists(subFileName))
        {
            // Not supposed to be a directory, but ok...
            fileName = Path.Combine(subFileName, "$(n).pdf");
        }
        var imagesByFile = !literalSinglePdf && pdfSettings.SinglePagePdfs
            ? images.Select(x => new[] { x }).ToArray()
            : new[] { images.ToArray() };
        saveParams = saveParams with { BatchCount = Math.Max(saveParams.BatchCount ?? 1, imagesByFile.Length) };
        var context = NameContext.FromSaveParams(saveParams);

        var reservations = Enumerable.Range(0, literalSinglePdf ? 0 : imagesByFile.Length)
            .Select(i => _nameManager.Reserve(fileName, context with { BatchIndex = (context.BatchIndex ?? 0) + i }))
            .ToDisposableList();
        var fileNames = literalSinglePdf ? new[] { fileName } : reservations.Select(x => x.Name).ToArray();

        Status = new OperationStatus
        {
            StatusText = string.Format(MiscResources.SavingFormat, Path.GetFileName(fileNames[0])),
            MaxProgress = images.Count
        };

        var singleFile = imagesByFile.Length == 1;
        if (singleFile && saveParams.OverwriteMode.ShouldPromptForPath(fileNames[0]) &&
            _overwritePrompt.ConfirmOverwrite(fileNames[0]) != OverwriteResponse.Yes)
        {
            reservations.Dispose();
            FailedToStart();
            return false;
        }

        RunAsync(async () =>
        {
            bool result = false;
            try
            {
                int i = 0;
                foreach (var imagesForFile in imagesByFile)
                {
                    if (CancelToken.IsCancellationRequested)
                    {
                        result = false;
                        break;
                    }
                    var currentFileName = fileNames[i];
                    Status.StatusText = string.Format(MiscResources.SavingFormat, Path.GetFileName(currentFileName));
                    InvokeStatusChanged();

                    int prepared = 0, prepareTotal = 0, completed = 0, recognized = 0, recognizeTotal = 0;
                    bool hadPreparation = false;
                    void ReportPdfProgress()
                    {
                        if (!singleFile) return;
                        int max = imagesForFile.Length + Volatile.Read(ref prepareTotal) +
                            Volatile.Read(ref recognizeTotal);
                        int current = Volatile.Read(ref prepared) + Volatile.Read(ref recognized) +
                            Volatile.Read(ref completed);
                        OnProgress(Math.Min(current, max), max);
                    }

                    var progress = new ProgressHandler(singleFile ? (NAPS2.Util.ProgressCallback)((current, max) =>
                    {
                        Volatile.Write(ref completed, current);
                        ReportPdfProgress();
                        if (hadPreparation && current > 0)
                        {
                            Status.StatusText = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru"
                                ? $"Сборка PDF: обработано страниц {current} из {max}"
                                : $"Assembling PDF: {current} of {max} pages";
                            InvokeStatusChanged();
                        }
                    }) : null, CancelToken);
                    var encodings = new PdfEncodingInfo?[imagesForFile.Length];
                    Task<bool> ExportTo(string target) =>
                            _pdfExporter.Export(target, imagesForFile,
                                new PdfExportParams(pdfSettings.Metadata.Substitute(_nameManager, context.DateTime),
                                    pdfSettings.Encryption, pdfSettings.Compat, pdfSettings.Compression)
                                {
                                    OcrScope = ocrScope,
                                    EncodingReported = PageWritten == null ? null : (index, info) => encodings[index] = info
                                },
                                ocrParams, progress, (done, total) =>
                                {
                                    hadPreparation = true;
                                    Volatile.Write(ref prepareTotal, total);
                                    Volatile.Write(ref prepared, done);
                                    if (singleFile)
                                    {
                                        Status.ProgressType = OperationProgressType.BarOnly;
                                        Status.StatusText =
                                            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru"
                                                ? $"Проверка страниц PDF: {done} из {total}"
                                                : $"Checking PDF pages: {done} of {total}";
                                        ReportPdfProgress();
                                    }
                                },
                                (done, total) =>
                                {
                                    Volatile.Write(ref recognizeTotal, total);
                                    Volatile.Write(ref recognized, done);
                                    if (singleFile)
                                    {
                                        Status.ProgressType = OperationProgressType.BarOnly;
                                        Status.StatusText =
                                            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru"
                                                ? $"OCR для PDF: {done} из {total}"
                                                : $"PDF OCR: {done} of {total}";
                                        ReportPdfProgress();
                                    }
                                });
                    result = await RunWithRetry(async () =>
                    {
                        if (Destination == null)
                            return await WaitForFileNotInUse(currentFileName) && await ExportTo(currentFileName);
                        var written = await Destination.WriteAsync(currentFileName, ExportTo, CancelToken, overwrite: saveParams.OverwriteMode != OverwriteMode.Never, commit: Commit);
                        if (written == null) return false;
                        currentFileName = written;
                        return true;
                    }, GetSaveErrorMessage);
                    if (!result)
                    {
                        break;
                    }
                    emailMessage?.Attachments.Add(new EmailAttachment
                    {
                        FilePath = currentFileName,
                        AttachmentName = Path.GetFileName(currentFileName)
                    });
                    _savedPaths.Add(currentFileName);
                    for (int j = 0; j < imagesForFile.Length; j++)
                        PageWritten?.Invoke(imagesForFile[j], encodings[j]);
                    i++;
                    if (!singleFile)
                    {
                        OnProgress(i, imagesByFile.Length);
                    }
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                InvokeError(MiscResources.DontHavePermission, ex);
            }
            catch (Exception ex)
            {
                Log.ErrorException(MiscResources.ErrorSaving, ex);
                InvokeError(MiscResources.ErrorSaving, ex);
            }
            finally
            {
                reservations.Dispose();
                GC.Collect();
            }

            if (result && emailMessage != null && _emailProviderFactory != null)
            {
                if (CancelToken.IsCancellationRequested)
                {
                    return false;
                }
                Status.StatusText = MiscResources.UploadingEmail;
                Status.CurrentProgress = 0;
                Status.MaxProgress = 1;
                Status.ProgressType = OperationProgressType.MB;
                InvokeStatusChanged();

                result = await RunWithRetry(
                    () => _emailProviderFactory.Default.SendEmail(emailMessage, ProgressHandler),
                    _ => MiscResources.ErrorEmailing);
            }

            return result;
        });
        Success.ContinueWith(task =>
        {
            if (task.Result)
            {
                if (emailMessage != null)
                {
                    Log.Event(EventType.Email, new EventParams
                    {
                        Name = MiscResources.EmailPdf,
                        Pages = images.Count,
                        FileFormat = ".pdf"
                    });
                }
                else
                {
                    Log.Event(EventType.SavePdf, new EventParams
                    {
                        Name = MiscResources.SavePdf,
                        Pages = images.Count,
                        FileFormat = ".pdf"
                    });
                }
            }
        }, TaskContinuationOptions.OnlyOnRanToCompletion);

        return true;
    }
}
