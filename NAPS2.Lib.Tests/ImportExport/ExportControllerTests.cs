using NAPS2.EtoForms;
using NAPS2.EtoForms.Notifications;
using NAPS2.ImportExport;
using NAPS2.ImportExport.Email;
using NAPS2.ImportExport.Images;
using NAPS2.Lib.Tests.Automation;
using NAPS2.Pdf;
using NAPS2.Sdk.Tests;
using NAPS2.Sdk.Tests.Asserts;
using NSubstitute;
using Xunit;

namespace NAPS2.Lib.Tests.ImportExport;

public class ExportControllerTests : ContextualTests
{
    private readonly DialogHelper _dialogHelper;
    private readonly IOverwritePrompt _overwritePrompt;
    private readonly ISaveNotify _notify;
    private readonly Naps2Config _config;
    private readonly UiImageList _imageList = new();
    private readonly ExportController _controller;
    private readonly List<string> _namingLog = [];
    private IEmailProviderFactory? _emailProviderFactory;

    public ExportControllerTests()
    {
        _dialogHelper = Substitute.For<DialogHelper>();
        _overwritePrompt = Substitute.For<IOverwritePrompt>();
        _notify = Substitute.For<ISaveNotify>();
        _config = Naps2Config.Stub();

        var nameManager = new NameManager();
        var operationFactory = Substitute.For<IOperationFactory>();
        operationFactory.Create<SavePdfOperation>().Returns(_ =>
            new SavePdfOperation(new PdfExporter(ScanningContext), _overwritePrompt, nameManager,
                _emailProviderFactory));
        operationFactory.Create<SaveImagesOperation>().Returns(_ =>
            new SaveImagesOperation(_overwritePrompt, ImageContext, nameManager));

        _controller = new ExportController(_dialogHelper, operationFactory, Substitute.For<IFormFactory>(),
            Substitute.For<OperationProgress>(), _config, _imageList, nameManager) { WriteNamingLog = _namingLog.Add };
    }

    private void AssertNotified(params string[] paths) =>
        _notify.Received(1).PdfSaved(Arg.Is<IReadOnlyList<string>>(actual => actual.SequenceEqual(paths)));

    private static string Year => DateTime.Now.ToString("yyyy");

    private List<UiImage> CreateUiImages(params byte[][] images) =>
        CreateScannedImages(images).Select(x => new UiImage(x)).ToList();

    private void SetDialogPath(string path)
    {
        _dialogHelper.PromptToSavePdf(Arg.Any<string?>(), out Arg.Any<string?>()).Returns(x =>
        {
            x[1] = path;
            return true;
        });
        _dialogHelper.PromptToSaveImage(Arg.Any<string?>(), out Arg.Any<string?>()).Returns(x =>
        {
            x[1] = path;
            return true;
        });
    }

    [Fact]
    public async Task OriginalPdf_AppendScanAndOverwriteOpenedDocument()
    {
        var path = P("opened.pdf");
        SetDialogPath(path);
        Assert.True(await _controller.SavePdf(CreateUiImages(ImageResources.dog), _notify));
        var receive = new NAPS2.EtoForms.Desktop.DesktopImagesController(_imageList).ReceiveScannedImage();
        var import = new ImportOperation(new FileImporter(ScanningContext));
        import.Start([path], receive, new ImportParams(), _imageList.BeginFileImport([path], false));
        Assert.True(await import.Success);
        Assert.Equal(path, _imageList.OriginalPdfPath);
        _dialogHelper.ClearReceivedCalls();
        _config.Run.Set(c => c.PdfSettings.SinglePagePdfs, true);
        _imageList.Mutate(new ListMutation<UiImage>.Append(CreateUiImages(ImageResources.dog_gray).Single()));
        Assert.True(await _controller.SaveOriginalPdf(_notify));
        _dialogHelper.DidNotReceiveWithAnyArgs().PromptToSavePdf(default, out _);
        PdfAsserts.AssertImages(path, ImageResources.dog, ImageResources.dog_gray);
        Assert.False(_imageList.HasUnsavedChanges);

        Assert.Null(_imageList.BeginFileImport([P("another.pdf")], false));
        Assert.Null(_imageList.OriginalPdfPath);
        var combined = P("combined_$(n).pdf");
        SetDialogPath(combined);
        Assert.True(await _controller.SaveOriginalPdf(_notify));
        Assert.Equal(combined, _imageList.OriginalPdfPath);
        PdfAsserts.AssertImages(combined, ImageResources.dog, ImageResources.dog_gray);
    }

    [Fact]
    public async Task SaveAllPdf_RemembersFinalPathAndOverwritesAfterRotation()
    {
        foreach (var image in CreateUiImages(ImageResources.dog, ImageResources.dog_gray))
            _imageList.Mutate(new ListMutation<UiImage>.Append(image));
        var path = P("combined.pdf");
        SetDialogPath(path);
        Assert.True(await _controller.SavePdf(_imageList.Images, _notify));
        Assert.Equal(path, _imageList.OriginalPdfPath);

        var firstPage = ListSelection.From(new[] { _imageList.Images[0] });
        SetDialogPath(P("extracted.pdf"));
        Assert.True(await _controller.ExtractPdf(firstPage, _notify));
        Assert.Equal(path, _imageList.OriginalPdfPath);

        var before = ReadFirstPageSize(path);
        _dialogHelper.ClearReceivedCalls();
        _imageList.Mutate(new ImageListMutation.RotateFlip(90), firstPage);
        Assert.True(await _controller.SaveOriginalPdf(_notify));
        _dialogHelper.DidNotReceiveWithAnyArgs().PromptToSavePdf(default, out _);
        PdfAsserts.AssertPageCount(2, path);
        var after = ReadFirstPageSize(path);
        Assert.NotEqual(before.Width, before.Height);
        Assert.Equal(before.Width, after.Height, 2);
        Assert.Equal(before.Height, after.Width, 2);
    }

    private static (double Width, double Height) ReadFirstPageSize(string path)
    {
        using var pdf = PdfSharpCore.Pdf.IO.PdfReader.Open(path, PdfSharpCore.Pdf.IO.PdfDocumentOpenMode.InformationOnly);
        var page = pdf.Pages[0];
        return page.Rotate % 180 == 0 ? (page.Width.Point, page.Height.Point) : (page.Height.Point, page.Width.Point);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeparatePdfs_ContinuesQrNamingAfterMissingCode(bool extract)
    {
        var folder = P("qr-batch");
        _config.Run.Set(c => c.PdfSettings.DefaultFileName, Path.Combine(folder, "fallback.pdf"));
        _config.Run.Set(c => c.PdfSettings.SkipSavePrompt, true);
        _config.Run.Set(c => c.PdfSettings.ExternalNameEnabled, true);
        _config.Run.Set(c => c.PdfSettings.ExternalInput, "qr");
        // Both handlers echo the synthetic QR value supplied on stdin.
        bool windows = OperatingSystem.IsWindows();
        _config.Run.Set(c => c.PdfSettings.ExternalProgram,
            windows ? Path.Combine(Environment.SystemDirectory, "findstr.exe") : "/bin/cat");
        _config.Run.Set(c => c.PdfSettings.ExternalArguments, windows ? "^" : "");
        var pages = new[] { MakeQrPage("first-qr"), CreateUiImages(ImageResources.dog).Single(), MakeQrPage("last-qr") };
        foreach (var page in pages) _imageList.Mutate(new ListMutation<UiImage>.Append(page));

        Assert.True(await _controller.SaveSeparatePdfs(pages, _notify, extract));
        var files = Directory.GetFiles(folder, "*.pdf");
        Assert.Equal(3, files.Length);
        Assert.Contains(Path.Combine(folder, "first-qr.pdf"), files);
        Assert.Contains(Path.Combine(folder, "last-qr.pdf"), files);
        PdfAsserts.AssertImages(files.Single(path => !path.EndsWith("-qr.pdf")), ImageResources.dog);
    }

    [Theory]
    [InlineData(true, "page-count", null, "1")]
    [InlineData(true, "document", "document.pdf", "document.pdf")]
    [InlineData(true, "document", null, null)]
    [InlineData(true, null, null, null)]
    [InlineData(true, "unknown", null, null)]
    [InlineData(false, "qr", null, null)]
    public async Task NonQrNamingNeverRendersPages(bool enabled, string mode, string document, string expected)
    {
        bool windows = OperatingSystem.IsWindows();
        var settings = new PdfSettings
        {
            ExternalNameEnabled = enabled,
            ExternalInput = mode,
            ExternalProgram = windows ? Path.Combine(Environment.SystemDirectory, "findstr.exe") : "/bin/cat",
            ExternalArguments = windows ? "^" : ""
        };
        // A placeholder page can be counted, but cannot be rendered for QR.
        var diagnostics = new List<string>();
        var names = await ExternalPdfName.GetNames(settings, [null!], document, diagnostics.Add);
        Assert.Empty(diagnostics);
        if (expected == null) Assert.Empty(names);
        else Assert.Equal(expected, Assert.Single(names));
    }

    [Theory]
    [InlineData(false, "found")]
    [InlineData(true, "found")]
    [InlineData(false, "missing")]
    [InlineData(false, "empty")]
    public async Task QrDiagnosticsPrecedeCancelledSaveDialog(bool extract, string outcome)
    {
        bool windows = OperatingSystem.IsWindows();
        _config.Run.Set(c => c.PdfSettings.ExternalNameEnabled, true);
        _config.Run.Set(c => c.PdfSettings.ExternalInput, "qr");
        _config.Run.Set(c => c.PdfSettings.ExternalProgram, windows
            ? Path.Combine(Environment.SystemDirectory, outcome == "empty" ? "cmd.exe" : "findstr.exe")
            : outcome == "empty" ? "/bin/sh" : "/bin/cat");
        _config.Run.Set(c => c.PdfSettings.ExternalArguments,
            windows ? (outcome == "empty" ? "/d /c more >nul" : "^") : outcome == "empty" ? "-c \"cat >/dev/null\"" : "");
        var page = outcome == "missing" ? CreateUiImages(ImageResources.dog).Single() : MakeQrPage("sample-name");
        string[] beforeDialog = [];
        _dialogHelper.PromptToSavePdf(Arg.Any<string?>(), out Arg.Any<string?>()).Returns(_ =>
        {
            beforeDialog = _namingLog.ToArray();
            return false;
        });
        Assert.False(extract ? await _controller.ExtractPdf([page], _notify) : await _controller.SavePdf([page], _notify));
        Assert.Contains("Начат поиск QR для имени PDF", beforeDialog);
        Assert.Contains(outcome switch
        {
            "missing" => "QR не найден",
            "empty" => "QR найден, обработчик вернул пустое имя",
            _ => "QR найден, обработчик вернул имя: sample-name"
        }, beforeDialog);
        _notify.DidNotReceiveWithAnyArgs().PdfSaved(default!);
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, false, 2)]
    [InlineData(false, true, 1)]
    public async Task QrSearchHonorsPageLimitAndFirstMatch(bool limit, bool first, int expected)
    {
        var settings = _config.Get(c => c.PdfSettings);
        Assert.True(settings.LimitQrPages);
        Assert.Equal(3, settings.QrPageLimit);
        Assert.True(settings.LimitQrTime);
        Assert.Equal(5, settings.QrSeconds);
        Assert.False(settings.FirstQrOnly);
        settings.LimitQrPages = limit;
        settings.LimitQrTime = false;
        settings.FirstQrOnly = first;
        using var a = MakeQrPage("alpha");
        using var b = MakeQrPage("beta");
        using var one = a.GetClonedImage();
        using var two = b.GetClonedImage();
        var log = new List<string>();
        var codes = await QrNameSearch.ReadAsync(settings, [one, one, one, two], log.Add);
        Assert.Equal(expected, codes.Length);
        Assert.Contains("alpha", codes);
        if (expected == 2) Assert.Contains("beta", codes);
        Assert.Equal(first ? 1 : limit ? 3 : 4, log.Count(x => x.Contains("Начат поиск QR")));
    }

    [Theory]
    [InlineData(false, 2, "4,3")]
    [InlineData(true, 1, "1,4,3")]
    [InlineData(true, 3, "1,2,3,4")]
    public async Task QrSearchChecksLastPagesInReverseWithoutRepeatingPages(bool searchFirst, int firstCount, string expectedOrder)
    {
        var settings = new PdfSettings
        {
            LimitQrPages = searchFirst,
            QrPageLimit = firstCount,
            LimitQrLastPages = true,
            QrLastPageLimit = 2,
            LimitQrTime = false
        };
        using var qr = MakeQrPage("code");
        using var page = qr.GetClonedImage();
        var log = new List<string>();
        await QrNameSearch.ReadAsync(settings, [page, page, page, page], log.Add);
        Assert.Equal(expectedOrder.Split(',').Select(n => $"Страница {n} из 4 — Начат поиск QR для имени PDF"),
            log.Where(x => x.Contains("Начат поиск QR")));
    }

    [Fact]
    public async Task SkipQrSearchDoesNotOpenAnyPages()
    {
        using var skip = new System.Threading.CancellationTokenSource();
        skip.Cancel();
        var log = new List<string>();
        Assert.Empty(await QrNameSearch.ReadAsync(new PdfSettings(), [null!], log.Add, skip.Token));
        Assert.Contains("Поиск QR пропущен пользователем", log);
    }

    private UiImage MakeQrPage(string value)
    {
        const int size = 160;
        var bits = new ZXing.QrCode.QRCodeWriter().encode(value, ZXing.BarcodeFormat.QR_CODE, size, size);
        var gray = new byte[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
            gray[y * size + x] = bits[x, y] ? (byte)0 : (byte)255;
        var image = ImageContext.Create(size, size, ImagePixelFormat.RGB24);
        new NAPS2.Images.Bitwise.CopyBitwiseImageOp().Perform(gray,
            new PixelInfo(size, size, SubPixelType.Gray), image);
        return new UiImage(ScanningContext.CreateProcessedImage(image));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeparatePdfs_ChoosesFolderOnceAndKeepsExistingFiles(bool automatic)
    {
        var folder = P("batch");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "scan.pdf"), "existing");
        _config.Run.Set(c => c.PdfSettings.DefaultFileName, Path.Combine(folder, "scan.pdf"));
        _config.Run.Set(c => c.PdfSettings.SkipSavePrompt, automatic);
        _dialogHelper.ChoosePdfFolder(folder, out Arg.Any<string?>()).Returns(call =>
        {
            call[1] = folder;
            return true;
        });
        var images = CreateUiImages(ImageResources.dog, ImageResources.dog_gray);
        foreach (var image in images) _imageList.Mutate(new ListMutation<UiImage>.Append(image));
        Assert.True(await _controller.SaveSeparatePdfs(images, _notify, false));
        _dialogHelper.Received(automatic ? 0 : 1).ChoosePdfFolder(folder, out Arg.Any<string?>());
        _dialogHelper.DidNotReceiveWithAnyArgs().PromptToSavePdf(default, out _);
        AssertNotified(Path.Combine(folder, "scan.1.pdf"), Path.Combine(folder, "scan.2.pdf"));
        Assert.Equal("existing", File.ReadAllText(Path.Combine(folder, "scan.pdf")));
        PdfAsserts.AssertImages(Path.Combine(folder, "scan.1.pdf"), ImageResources.dog);
        PdfAsserts.AssertImages(Path.Combine(folder, "scan.2.pdf"), ImageResources.dog_gray);
        Assert.Equal(2, _imageList.Images.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractSeparatePdfs_RemovesPagesOnlyAfterSaving(bool accept)
    {
        var images = CreateUiImages(ImageResources.dog, ImageResources.dog_gray);
        foreach (var image in images) _imageList.Mutate(new ListMutation<UiImage>.Append(image));
        var folder = P("separate");
        _dialogHelper.ChoosePdfFolder(Arg.Any<string?>(), out Arg.Any<string?>()).Returns(call =>
        {
            call[1] = accept ? folder : null;
            return accept;
        });
        Assert.Equal(accept, await _controller.SaveSeparatePdfs(images, _notify, true));
        Assert.Equal(accept ? 0 : 2, _imageList.Images.Count);
        if (accept) Assert.Equal(2, Directory.GetFiles(folder, "*.pdf").Length);
        else Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task SavePdf_FromDialog()
    {
        SetDialogPath(P("test.pdf"));

        Assert.True(await _controller.SavePdf(CreateUiImages(ImageResources.dog, ImageResources.dog_gray), _notify));

        PdfAsserts.AssertImages(P("test.pdf"), ImageResources.dog, ImageResources.dog_gray);
        AssertNotified(P("test.pdf"));
    }

    [Fact]
    public async Task SavePdf_FromDialog_Existing()
    {
        // The save dialog already confirmed overwriting
        File.WriteAllText(P("test.pdf"), "blah");
        SetDialogPath(P("test.pdf"));

        Assert.True(await _controller.SavePdf(CreateUiImages(ImageResources.dog), _notify));

        _overwritePrompt.DidNotReceiveWithAnyArgs().ConfirmOverwrite(default!);
        PdfAsserts.AssertImages(P("test.pdf"), ImageResources.dog);
    }

    [Fact]
    public async Task SavePdf_FromDialog_Placeholders()
    {
        File.WriteAllText(P($"test_{Year}_1.pdf"), "blah");
        SetDialogPath(P("test_$(YYYY)_$(n).pdf"));

        Assert.True(await _controller.SavePdf(CreateUiImages(ImageResources.dog), _notify));

        Assert.Equal("blah", File.ReadAllText(P($"test_{Year}_1.pdf")));
        PdfAsserts.AssertImages(P($"test_{Year}_2.pdf"), ImageResources.dog);
        AssertNotified(P($"test_{Year}_2.pdf"));
    }

    [Fact]
    public async Task SavePdf_SkipSavePrompt()
    {
        File.WriteAllText(P("test1.pdf"), "blah");
        _config.Run.Set(c => c.PdfSettings.SkipSavePrompt, true);
        _config.Run.Set(c => c.PdfSettings.DefaultFileName, P("test$(n).pdf"));

        Assert.True(await _controller.SavePdf(CreateUiImages(ImageResources.dog), _notify));

        _dialogHelper.DidNotReceiveWithAnyArgs().PromptToSavePdf(default, out _);
        Assert.Equal("blah", File.ReadAllText(P("test1.pdf")));
        PdfAsserts.AssertImages(P("test2.pdf"), ImageResources.dog);
    }

    [Fact]
    public async Task SavePdf_SinglePagePdfs()
    {
        _config.Run.Set(c => c.PdfSettings.SinglePagePdfs, true);
        SetDialogPath(P("test.pdf"));

        Assert.True(await _controller.SavePdf(CreateUiImages(ImageResources.dog, ImageResources.dog_gray), _notify));

        PdfAsserts.AssertImages(P("test.1.pdf"), ImageResources.dog);
        PdfAsserts.AssertImages(P("test.2.pdf"), ImageResources.dog_gray);
        AssertNotified(P("test.1.pdf"), P("test.2.pdf"));
    }

    [Fact]
    public async Task SaveImages_FromDialog()
    {
        SetDialogPath(P("test.jpg"));

        Assert.True(await _controller.SaveImages(CreateUiImages(ImageResources.dog), _notify));

        ImageAsserts.Similar(ImageResources.dog, ImageContext.Load(P("test.jpg")));
        _notify.Received().ImagesSaved(1, P("test.jpg"));
    }

    [Fact]
    public async Task SaveImages_FromDialog_Existing()
    {
        // The save dialog already confirmed overwriting
        File.WriteAllText(P("test.jpg"), "blah");
        SetDialogPath(P("test.jpg"));

        Assert.True(await _controller.SaveImages(CreateUiImages(ImageResources.dog), _notify));

        _overwritePrompt.DidNotReceiveWithAnyArgs().ConfirmOverwrite(default!);
        ImageAsserts.Similar(ImageResources.dog, ImageContext.Load(P("test.jpg")));
    }

    [Fact]
    public async Task SaveImages_FromDialog_Multiple()
    {
        SetDialogPath(P("test.jpg"));

        Assert.True(await _controller.SaveImages(CreateUiImages(ImageResources.dog, ImageResources.dog_gray),
            _notify));

        ImageAsserts.Similar(ImageResources.dog, ImageContext.Load(P("test.1.jpg")));
        ImageAsserts.Similar(ImageResources.dog_gray, ImageContext.Load(P("test.2.jpg")));
        _notify.Received().ImagesSaved(2, P("test.1.jpg"));
    }

    [Fact]
    public async Task SaveImages_SkipSavePrompt()
    {
        _config.Run.Set(c => c.ImageSettings.SkipSavePrompt, true);
        _config.Run.Set(c => c.ImageSettings.DefaultFileName, P("test_$(YYYY)_$(n).jpg"));

        Assert.True(await _controller.SaveImages(CreateUiImages(ImageResources.dog, ImageResources.dog_gray),
            _notify));

        ImageAsserts.Similar(ImageResources.dog, ImageContext.Load(P($"test_{Year}_1.jpg")));
        ImageAsserts.Similar(ImageResources.dog_gray, ImageContext.Load(P($"test_{Year}_2.jpg")));
    }

    [Fact]
    public async Task EmailPdf_AttachmentNamePlaceholders()
    {
        var emailProviderFactory = new MockEmailProviderFactory(message =>
        {
            Assert.Single(message.Attachments);
            Assert.Equal($"scan_{Year}.pdf", message.Attachments[0].AttachmentName);
            PdfAsserts.AssertImages(message.Attachments[0].FilePath, ImageResources.dog);
        });
        _emailProviderFactory = emailProviderFactory;
        _config.User.Set(c => c.EmailSetup.ProviderType, EmailProviderType.System);
        _config.Run.Set(c => c.EmailSettings.AttachmentName, "scan_$(YYYY)");

        Assert.True(await _controller.EmailPdf(CreateUiImages(ImageResources.dog)));

        emailProviderFactory.CheckAsserts();
        emailProviderFactory.VerifyExactlyOneMessageSent();
    }
}
