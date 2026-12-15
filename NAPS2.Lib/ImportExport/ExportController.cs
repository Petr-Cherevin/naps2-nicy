using NAPS2.EtoForms;
using NAPS2.EtoForms.Notifications;
using NAPS2.EtoForms.Ui;
using NAPS2.ImportExport.Email;
using NAPS2.ImportExport.Images;
using NAPS2.Pdf;

namespace NAPS2.ImportExport;

public class ExportController : IExportController
{
    private readonly DialogHelper _dialogHelper;
    private readonly IOperationFactory _operationFactory;
    private readonly IFormFactory _formFactory;
    private readonly OperationProgress _operationProgress;
    private readonly Naps2Config _config;
    private readonly UiImageList _imageList;
    private readonly NameManager _nameManager;

    public ExportController(DialogHelper dialogHelper, IOperationFactory operationFactory, IFormFactory formFactory,
        OperationProgress operationProgress, Naps2Config config, UiImageList imageList, NameManager nameManager)
    {
        _dialogHelper = dialogHelper;
        _operationFactory = operationFactory;
        _formFactory = formFactory;
        _operationProgress = operationProgress;
        _config = config;
        _imageList = imageList;
        _nameManager = nameManager;
    }

    internal Action<string> WriteNamingLog { get; init; } = Log.Info;

    private PdfDestination Destination => new(_config, _dialogHelper);
    private bool _savingOriginal;

    public async Task<bool> SaveOriginalPdf(ISaveNotify notify)
    {
        if (_savingOriginal || _imageList.Images.IsEmpty) return false;
        _savingOriginal = true;
        try
        {
            UiImageList.StateToken state;
            int generation;
            string? path;
            DisposableList<ProcessedImage> snapshots;
            lock (_imageList)
            {
                state = _imageList.CurrentState;
                generation = _imageList.DocumentGeneration;
                path = _imageList.OriginalPdfPath;
                snapshots = GetSnapshots(_imageList.Images);
            }
            using var pages = snapshots;
            if (path == null && !_dialogHelper.PromptToSavePdf(null, out path)) return false;
            bool Commit(string temp, string destination)
            {
                lock (_imageList)
                {
                    if (generation != _imageList.DocumentGeneration) return false;
                    File.Move(temp, destination, overwrite: true);
                    _imageList.MarkSaved(state, pages);
                    _imageList.OriginalPdfPath = destination;
                    return true;
                }
            }
            var result = await RunSavePdfOperation(path!, pages,
                saveParams: new SaveParams { OverwriteMode = OverwriteMode.Confirmed },
                literalSinglePdf: true, commit: Commit);
            if (!result.Success) return false;
            notify.PdfSaved(result.SavedPaths);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Log.ErrorException(MiscResources.ErrorSaving, ex);
            Eto.Forms.MessageBox.Show(ex.Message);
            return false;
        }
        finally
        {
            _savingOriginal = false;

        }
    }

    public async Task<bool> SavePdf(ICollection<UiImage> uiImages, ISaveNotify notify)
    {
        using var images = GetPdfSaveSnapshots(uiImages, out var capture);
        if (UseDocumentInput())
            return await SaveWithDocumentInput(images, uiImages, notify, DocumentAction.Save, capture);

        if (!images.Any())
        {
            return false;
        }

        string savePath;
        var defaultFileName = await PdfName(images, uiImages, false);
        if (_config.Get(c => c.PdfSettings.SkipSavePrompt) && Path.IsPathRooted(defaultFileName))
        {
            savePath = defaultFileName!;
        }
        else
        {
            if (!_dialogHelper.PromptToSavePdf(GetDefaultPath(defaultFileName, uiImages, true), out savePath!))
            {
                return false;
            }
        }

        if (await DoSavePdf(images, notify, savePath, capture))
        {
            MaybeDeleteAfterSaving(uiImages);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Saves the given images (a subset of the image list) to a new PDF file. This always prompts for the file, with
    /// a default name based on the page numbers of the images.
    /// </summary>
    public async Task<bool> ExtractPdf(ICollection<UiImage> uiImages, ISaveNotify notify)
    {
        using var images = GetSnapshots(uiImages);
        if (UseDocumentInput())
            return await SaveWithDocumentInput(images, uiImages, notify, DocumentAction.Extract);

        if (!images.Any())
        {
            return false;
        }
        if (!_dialogHelper.PromptToSavePdf(await PdfName(images, uiImages, true), out var savePath))
        {
            return false;
        }
        return await DoSavePdf(images, notify, savePath!);
    }

    private async Task<string?> PdfName(IList<ProcessedImage> pages, ICollection<UiImage> selection, bool extract, string? document = null,
        string? batchPage = null)
    {
        var settings = _config.Get(c => c.PdfSettings);
        var template = settings.DefaultFileName;
        var hasToken = template?.Contains(ExternalPdfName.Token) == true;
        var fallback = hasToken ? Path.Combine(Path.GetDirectoryName(template!) ?? "", UiStrings.ScanFileName + ".pdf") : template;
        if (extract) fallback = GetExtractDefaultPath(selection, fallback);
        if (!settings.ExternalNameEnabled || pages.Count == 0) return fallback;
        void Report(string message) => WriteNamingLog(batchPage == null ? message : $"{batchPage} — {message}");
        var candidates = await ExternalPdfName.GetNames(settings, pages, document,
            settings.ExternalInput == "qr" ? Report : null);
        if (candidates.Count == 0) return fallback;
        int index = 0;
        if (candidates.Count > 1)
        {
            var choice = new ChoiceForm(_config)
            {
                Title = UiStrings.FileNameLabel,
                Message = ExternalNameForm.LabelFor("Выберите имя для PDF", "Select a PDF name"),
                Choices = candidates
            };
            choice.ShowModal();
            if (choice.SelectedChoice is not int selected) return fallback;
            index = selected;
        }
        string directory = Path.GetDirectoryName(template ?? fallback ?? "") ?? "";
        string leaf = hasToken ? Path.GetFileName(template!).Replace(ExternalPdfName.Token, candidates[index]) : candidates[index];
        if (!leaf.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) leaf += ".pdf";
        return Path.Combine(directory, leaf);
    }

    public async Task<bool> SaveSeparatePdfs(ICollection<UiImage> uiImages, ISaveNotify notify, bool extract)
    {
        var selection = uiImages.ToList();
        if (selection.Count == 0) return false;
        var settings = _config.Get(c => c.PdfSettings);
        var context = new NameContext { DateTime = DateTime.Now, Numbering = Numbering.OnConflict };
        var state = _imageList.CurrentState;
        using var snapshots = GetSnapshots(selection);
        var written = new List<string>();
        DirectoryInfo? staging = null;
        try
        {
            var configured = _nameManager.Get(Path.GetDirectoryName(settings.DefaultFileName ?? ""),
                context with { Numbering = Numbering.None });
            var folder = configured;
            if (!(settings.SkipSavePrompt && Path.IsPathFullyQualified(configured ?? "")) &&
                !_dialogHelper.ChoosePdfFolder(configured, out folder)) return false;

            if (UseDocumentInput()) staging = Directory.CreateTempSubdirectory("naps2-");
            for (int i = 0; i < selection.Count; i++)
            {
                ProcessedImage[] page = [snapshots[i]];
                string? temp = staging == null ? null : Path.Combine(staging.FullName, "document.pdf");
                if (temp != null && !(await RunSavePdfOperation(temp, page)).Success) return false;
                string batchPage = $"Страница {i + 1} из {selection.Count}";
                var suggested = await PdfName(page, [selection[i]], extract, temp,
                    batchPage);
                var leaf = Path.GetFileName(suggested);
                if (string.IsNullOrWhiteSpace(leaf)) leaf = UiStrings.ScanFileName;
                if (!leaf.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) leaf += ".pdf";
                using var name = _nameManager.Reserve(Path.Combine(folder!, leaf), context);
                string? saved;
                if (temp != null)
                    saved = await Destination.WriteAsync(name.Name, null, prepared: temp, overwrite: false);
                else
                {
                    var result = await RunSavePdfOperation(name.Name, page, saveParams: new SaveParams
                        { OverwriteMode = OverwriteMode.Never }, literalSinglePdf: true);
                    saved = result.Success ? result.SavedPaths.Single() : null;
                }
                if (saved == null) return false;
                if (settings.ExternalNameEnabled && settings.ExternalInput == "qr")
                    WriteNamingLog($"{batchPage} — Сохранено: {Path.GetFileName(saved)}");
                if (temp != null) ConfirmEncoding(page[0]);
                written.Add(saved);
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.ErrorException(MiscResources.ErrorSaving, ex);
            Eto.Forms.MessageBox.Show(ex.Message);
            return false;
        }
        finally
        {
            if (staging != null)
            {
                try { staging.Delete(true); }
                catch (Exception ex) { Log.ErrorException("Temporary PDF cleanup failed", ex); }
            }
            if (written.Count > 0)
            {
                _imageList.MarkSaved(state, snapshots.Take(written.Count));
                if (extract)
                {
                    var remaining = selection.Take(written.Count).Where((image, i) => _imageList.Images.Contains(image) &&
                        Equals(image.GetImageWeakReference().ProcessedImage, snapshots[i])).ToList();
                    if (remaining.Count > 0)
                        _imageList.Mutate(new ImageListMutation.DeleteSelected(), ListSelection.From(remaining));
                }
                notify.PdfSaved(written);
            }
        }
    }

    private enum DocumentAction { Save, Extract, Mixed }

    private bool UseDocumentInput()
    {
        var settings = _config.Get(c => c.PdfSettings);
        return settings.ExternalNameEnabled && settings.ExternalInput == "document";
    }

    private async Task<bool> SaveWithDocumentInput(IList<ProcessedImage> images, ICollection<UiImage> selection,
        ISaveNotify notify, DocumentAction action, PdfSaveCapture? capture = null)
    {
        if (images.Count == 0) return false;
        var settings = _config.Get(c => c.PdfSettings);
        var state = capture?.State ?? _imageList.CurrentState;
        var groups = settings.SinglePagePdfs ? images.Select(p => new[] { p }).ToArray() : new[] { images.ToArray() };
        var folder = Directory.CreateTempSubdirectory("naps2-");
        var savedPaths = new List<string>();
        try
        {
            for (int i = 0; i < groups.Length; i++)
            {
                string temp = Path.Combine(folder.FullName, "document.pdf");
                if (!(await RunSavePdfOperation(temp, groups[i])).Success) return false;
                var subset = groups.Length == 1 ? selection : selection.Skip(i).Take(1).ToArray();
                var suggested = await PdfName(groups[i], subset, action == DocumentAction.Extract, temp);
                var path = GetDefaultPath(suggested, subset, true);
                bool automatic = action != DocumentAction.Extract && settings.SkipSavePrompt && Path.IsPathRooted(path);
                if (!automatic)
                {
                    if (action == DocumentAction.Mixed && i == 0)
                    {
                        if (!_dialogHelper.PromptToSavePdfOrImage(path, out path)) return false;
                        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!await DoSaveImages(images, notify, path!)) return false;
                            MaybeDeleteAfterSaving(selection);
                            return true;
                        }
                    }
                    else if (!_dialogHelper.PromptToSavePdf(path, out path)) return false;
                }

                var context = new NameContext { DateTime = DateTime.Now,
                    Numbering = automatic ? Numbering.OnConflict : Numbering.Placeholder };
                using var reservation = _nameManager.Reserve(path!, context);
                var destination = Path.GetFullPath(reservation.Name);
                var saved = await Destination.WriteAsync(destination, null, prepared: temp, overwrite: !automatic);
                if (saved == null) return false;
                foreach (var snapshot in groups[i]) ConfirmEncoding(snapshot);
                savedPaths.Add(saved);
            }
            CompletePdfSave(state, images, savedPaths, capture?.DocumentGeneration);
            if (action != DocumentAction.Extract) MaybeDeleteAfterSaving(selection);
            return true;
        }
        catch (Exception ex)
        {
            Log.ErrorException(MiscResources.ErrorSaving, ex);
            Eto.Forms.MessageBox.Show(ex.Message);
            return false;
        }
        finally
        {
            if (savedPaths.Count > 0) notify.PdfSaved(savedPaths);
            try { folder.Delete(true); }
            catch (IOException ex) { Log.ErrorException("Temporary PDF cleanup failed", ex); }
        }
    }

    private string GetExtractDefaultPath(ICollection<UiImage> uiImages, string? fallback)
    {
        var allImages = _imageList.Images;
        var pageNumbers = uiImages.Select(x => allImages.IndexOf(x) + 1).Where(x => x > 0);
        var suffix = ExtractFileNamer.GetPageSuffix(pageNumbers, allImages.Count);

        // The name is based on the file the pages came from, or else the configured default name
        var basePath = GetDefaultPath(null, uiImages, null);
        if (string.IsNullOrEmpty(basePath))
        {
            basePath = fallback;
        }
        string folder = "";
        string baseName = UiStrings.ScanFileName;
        if (!string.IsNullOrEmpty(basePath))
        {
            try
            {
                folder = Path.GetDirectoryName(basePath) ?? "";
                baseName = Path.GetFileNameWithoutExtension(basePath);
            }
            catch (ArgumentException)
            {
                // Fall back to the generic name
            }
        }
        return Path.Combine(folder, $"{baseName}_{suffix}.pdf");
    }

    public async Task<bool> SaveImages(ICollection<UiImage> uiImages, ISaveNotify notify)
    {
        using var images = GetSnapshots(uiImages);
        if (!images.Any())
        {
            return false;
        }

        string savePath;
        var defaultFileName = _config.Get(c => c.ImageSettings.DefaultFileName);
        if (_config.Get(c => c.ImageSettings.SkipSavePrompt) &&
            Path.IsPathRooted(defaultFileName))
        {
            savePath = defaultFileName!;
        }
        else
        {
            if (!_dialogHelper.PromptToSaveImage(GetDefaultPath(defaultFileName, uiImages, false), out savePath!))
            {
                return false;
            }
        }

        if (await DoSaveImages(images, notify, savePath))
        {
            MaybeDeleteAfterSaving(uiImages);
            return true;
        }
        return false;
    }

    public async Task<bool> SavePdfOrImages(ICollection<UiImage> uiImages, ISaveNotify notify)
    {
        // Note this path bypasses some of the pdf/image save options (e.g. default file name)
        using var images = GetPdfSaveSnapshots(uiImages, out var capture);
        if (UseDocumentInput())
            return await SaveWithDocumentInput(images, uiImages, notify, DocumentAction.Mixed, capture);


        string savePath;
        var pdfDefaultFileName = await PdfName(images, uiImages, false);
        var imageDefaultFileName = _config.Get(c => c.ImageSettings.DefaultFileName);
        if (_config.Get(c => c.PdfSettings.SkipSavePrompt) && Path.IsPathRooted(pdfDefaultFileName))
        {
            savePath = pdfDefaultFileName!;
        }
        else if (_config.Get(c => c.ImageSettings.SkipSavePrompt) && Path.IsPathRooted(imageDefaultFileName))
        {
            savePath = imageDefaultFileName!;
        }
        else
        {
            var defaultFileName = string.IsNullOrWhiteSpace(pdfDefaultFileName)
                ? imageDefaultFileName
                : pdfDefaultFileName;
            if (!_dialogHelper.PromptToSavePdfOrImage(GetDefaultPath(defaultFileName, uiImages, null), out savePath!))
            {
                return false;
            }
        }

        if (Path.GetExtension(savePath).ToLowerInvariant() == ".pdf"
                ? await DoSavePdf(images, notify, savePath, capture)
                : await DoSaveImages(images, notify, savePath))
        {
            MaybeDeleteAfterSaving(uiImages);
            return true;
        }
        return false;
    }

    public async Task<bool> EmailPdf(ICollection<UiImage> uiImages)
    {
        using var images = GetSnapshots(uiImages);
        if (!images.Any())
        {
            return false;
        }

        if (!_config.User.Has(c => c.EmailSetup.ProviderType))
        {
            // First email attempt; prompt for a provider
            var form = _formFactory.Create<EmailProviderForm>();
            Invoker.Current.Invoke(() => form.ShowModal());
            if (!form.Result)
            {
                return false;
            }
        }

        var invalidChars = new HashSet<char>(Path.GetInvalidFileNameChars());
        var attachmentName = new string(_config.Get(c => c.EmailSettings.AttachmentName)
            .Where(x => !invalidChars.Contains(x)).ToArray());
        if (string.IsNullOrEmpty(attachmentName))
        {
            attachmentName = "Scan.pdf";
        }
        if (!attachmentName.EndsWith(".pdf", StringComparison.InvariantCultureIgnoreCase))
        {
            attachmentName += ".pdf";
        }
        attachmentName = _nameManager.Get(attachmentName,
            new NameContext { DateTime = DateTime.Now, IsFilePath = false });

        if (await DoEmailPdf(images, attachmentName))
        {
            MaybeDeleteAfterSaving(uiImages);
            return true;
        }
        return false;
    }

    private async Task<bool> DoSavePdf(IList<ProcessedImage> images, ISaveNotify notify, string savePath,
        PdfSaveCapture? capture = null)
    {
        var state = capture?.State ?? _imageList.CurrentState;
        // The save dialog already confirms overwriting
        var (success, savedPaths) = await RunSavePdfOperation(savePath, images,
            saveParams: new SaveParams { OverwriteMode = OverwriteMode.Confirmed });
        if (success)
        {
            CompletePdfSave(state, images, savedPaths, capture?.DocumentGeneration);
            notify.PdfSaved(savedPaths);
            return true;
        }
        return false;
    }

    private async Task<bool> DoSaveImages(IList<ProcessedImage> images, ISaveNotify notify, string savePath)
    {
        var op = _operationFactory.Create<SaveImagesOperation>();
        var state = _imageList.CurrentState;
        // The save dialog already confirms overwriting
        if (op.Start(savePath, images, _config.Get(c => c.ImageSettings),
                new SaveParams { OverwriteMode = OverwriteMode.Confirmed }))
        {
            _operationProgress.ShowProgress(op);
        }
        if (await op.Success)
        {
            _imageList.MarkSaved(state, images);
            notify.ImagesSaved(images.Count, op.FirstFileSaved!);
            return true;
        }
        return false;
    }

    private async Task<bool> DoEmailPdf(IList<ProcessedImage> images, string attachmentName)
    {
        var tempFolder = new DirectoryInfo(Path.Combine(Paths.Temp, Path.GetRandomFileName()));
        tempFolder.Create();
        try
        {
            string targetPath = Path.Combine(tempFolder.FullName, attachmentName);
            var state = _imageList.CurrentState;

            if ((await RunSavePdfOperation(targetPath, images, new EmailMessage())).Success)
            {
                _imageList.MarkSaved(state, images);
                return true;
            }
        }
        finally
        {
            tempFolder.Delete(true);
        }
        return false;
    }

    private async Task<(bool Success, IReadOnlyList<string> SavedPaths)> RunSavePdfOperation(string filename,
        IList<ProcessedImage> images, EmailMessage? emailMessage = null, SaveParams? saveParams = null,
        bool literalSinglePdf = false, Func<string, string, bool>? commit = null)
    {
        var op = _operationFactory.Create<SavePdfOperation>();
        if (saveParams != null) op.Destination = Destination;
        op.Commit = commit;
        // A temporary document sent for naming is not yet a user-visible save.
        if (emailMessage == null)
            op.PageWritten = (image, info) =>
            {
                if (!_snapshotPages.TryGetValue(image, out var page)) return;
                page.Result = info;
                if (saveParams != null) ConfirmEncoding(image);
            };

        // If automatic OCR is off, we still pass the OCR params so that pages the user has explicitly run OCR for get
        // their text, but the scope prevents OCR from being run for anything else
        if (op.Start(filename, images, _config.Get(c => c.PdfSettings), _config.ManualOcrParams(), emailMessage,
                saveParams, _config.DesktopPdfOcrScope(), literalSinglePdf))
        {
            _operationProgress.ShowProgress(op);
        }
        return (await op.Success, op.SavedPaths);
    }

    private readonly record struct PdfSaveCapture(UiImageList.StateToken State, int? DocumentGeneration);

    private DisposableList<ProcessedImage> GetPdfSaveSnapshots(ICollection<UiImage> selection, out PdfSaveCapture capture)
    {
        lock (_imageList)
        {
            var allPages = selection.Count > 0 && selection.SequenceEqual(_imageList.Images);
            capture = new PdfSaveCapture(_imageList.CurrentState, allPages ? _imageList.DocumentGeneration : null);
            return GetSnapshots(selection);
        }
    }

    private void CompletePdfSave(UiImageList.StateToken state, IList<ProcessedImage> images,
        IReadOnlyList<string> savedPaths, int? generation)
    {
        lock (_imageList)
        {
            _imageList.MarkSaved(state, images);
            if (generation == _imageList.DocumentGeneration && savedPaths.Count == 1)
                _imageList.OriginalPdfPath = Path.GetFullPath(savedPaths[0]);
        }
    }

    private sealed class SnapshotPage(UiImage page, RotationOptions? settings)
    {
        public UiImage Page { get; } = page;
        public RotationOptions? Settings { get; } = settings;
        public PdfEncodingInfo? Result { get; set; }
    }

    // Clones of the same source can occur twice in the list. Track each save snapshot by identity.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ProcessedImage, SnapshotPage> _snapshotPages = new();

    private void ConfirmEncoding(ProcessedImage snapshot)
    {
        if (_snapshotPages.TryGetValue(snapshot, out var page) &&
            page.Page.ConfirmEncoding(snapshot, page.Result, page.Settings))
            _imageList.RefreshEncodings();
    }

    private DisposableList<ProcessedImage> GetSnapshots(IEnumerable<UiImage> uiImages)
    {
        return uiImages.Select(x =>
        {
            var snapshot = x.GetClonedImage();
            _snapshotPages.Add(snapshot, new SnapshotPage(x, snapshot.ImageContext.Rotation));
            return snapshot;
        }).ToDisposableList();
    }

    private void MaybeDeleteAfterSaving(ICollection<UiImage> uiImages)
    {
        if (_config.Get(c => c.DeleteAfterSaving))
        {
            _imageList.Mutate(new ImageListMutation.DeleteSelected(), ListSelection.From(uiImages));
        }
    }

    private string? GetDefaultPath(string? defaultFileName, ICollection<UiImage> uiImages, bool? pdf)
    {
        if (!string.IsNullOrEmpty(defaultFileName))
        {
            return defaultFileName;
        }
        var originalFilePaths = uiImages
            .Select(x => x.GetImageWeakReference().ProcessedImage.PostProcessingData.OriginalFilePath)
            .WhereNotNull()
            .Where(x => pdf == null || pdf == (Path.GetExtension(x).ToLowerInvariant() == ".pdf"))
            .Distinct()
            .ToList();
        if (originalFilePaths.Count == 1)
        {
            return originalFilePaths[0];
        }
        return null;
    }
}