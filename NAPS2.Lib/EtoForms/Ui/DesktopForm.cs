using System.Collections.Immutable;
using System.ComponentModel;
using System.Threading;
using Eto.Drawing;
using Eto.Forms;
using NAPS2.EtoForms.Desktop;
using NAPS2.EtoForms.Layout;
using NAPS2.EtoForms.Notifications;
using NAPS2.EtoForms.Widgets;
using NAPS2.ImportExport.Images;
using NAPS2.Scan;

namespace NAPS2.EtoForms.Ui;

public abstract class DesktopForm : EtoFormBase
{
    private readonly DesktopKeyboardShortcuts _keyboardShortcuts;
    private readonly NotificationManager _notificationManager;
    private readonly CultureHelper _cultureHelper;
    protected readonly ColorScheme _colorScheme;
    protected readonly IProfileManager _profileManager;
    protected readonly ThumbnailController _thumbnailController;
    private readonly UiThumbnailProvider _thumbnailProvider;
    protected readonly DesktopController _desktopController;
    protected readonly IDesktopScanController _desktopScanController;
    private readonly ImageListActions _imageListActions;
    private readonly DesktopFormProvider _desktopFormProvider;
    private readonly IDesktopSubFormController _desktopSubFormController;
    private readonly ImageTransfer _imageTransfer = new();
    private readonly Lazy<DesktopCommands> _commands;
    private readonly Sidebar _sidebar;
    protected readonly IIconProvider _iconProvider;
    private readonly EditWithController _editWithController;

    protected readonly ListProvider<Command> _scanMenuCommands = new();
    private readonly ListProvider<Command> _languageMenuCommands = new();
    protected readonly ListProvider<Command> _editWithCommands = new();
    protected readonly ListProvider<Command> _manualDuplexPreviewCommands = new();
    protected readonly ListProvider<Command> _autoRecognizeCommands = new();
    private readonly ContextMenu _contextMenu = new();
    private int _badgeRefreshQueued;
    private readonly ActionCommand _pasteAfterCommand;
    private readonly ActionCommand _pasteAtEndCommand;
    private UiImage? _contextMenuImage;

    private readonly NotificationArea _notificationArea;
    protected IListView<UiImage> _listView;
    private ImageListSyncer? _imageListSyncer;
    private Naps2Config? _toolbarPreviewConfig;

    public DesktopForm(
        Naps2Config config,
        DesktopKeyboardShortcuts keyboardShortcuts,
        NotificationManager notificationManager,
        CultureHelper cultureHelper,
        ColorScheme colorScheme,
        IProfileManager profileManager,
        UiImageList imageList,
        ThumbnailController thumbnailController,
        UiThumbnailProvider thumbnailProvider,
        DesktopController desktopController,
        IDesktopScanController desktopScanController,
        ImageListActions imageListActions,
        ImageListViewBehavior imageListViewBehavior,
        DesktopFormProvider desktopFormProvider,
        IDesktopSubFormController desktopSubFormController,
        Lazy<DesktopCommands> commands,
        Sidebar sidebar,
        IIconProvider iconProvider,
        EditWithController editWithController) : base(config)
    {
        Icon = EtoPlatform.Current.IsGtk ? new Icon(1f, Icons.scanner_128.ToEtoImage()) : Icons.favicon.ToEtoIcon();

        _keyboardShortcuts = keyboardShortcuts;
        _notificationManager = notificationManager;
        _cultureHelper = cultureHelper;
        _colorScheme = colorScheme;
        _profileManager = profileManager;
        ImageList = imageList;
        _thumbnailController = thumbnailController;
        _thumbnailProvider = thumbnailProvider;
        _desktopController = desktopController;
        _desktopScanController = desktopScanController;
        _imageListActions = imageListActions;
        _desktopFormProvider = desktopFormProvider;
        _desktopSubFormController = desktopSubFormController;
        _sidebar = sidebar;
        _iconProvider = iconProvider;
        _commands = commands;
        _editWithController = editWithController;

        // These are specific to the context menu, where "Paste" inserts after the image that was right-clicked
        _pasteAfterCommand = new ActionCommand(() => _desktopController.PasteAfter(_contextMenuImage))
        {
            Text = UiStrings.Paste,
            IconName = "paste"
        };
        _pasteAtEndCommand = new ActionCommand(_desktopController.Paste)
        {
            Text = UiStrings.PasteAtEnd
        };

        _desktopFormProvider.DesktopForm = this;
        _keyboardShortcuts.Assign(Commands);
        CreateToolbarsAndMenus();
        UpdateScanButton();
        UpdateEditWithApp();
        UpdateProfilesToolbar();
        InitLanguageDropdown();
        UpdateManualDuplex();
        UpdateAutoRecognize();

        _listView = EtoPlatform.Current.CreateListView(imageListViewBehavior);
        // The thumbnails have badges that depend on OCR results, which can complete in bulk, so we batch the updates
        imageListViewBehavior.BadgesChanged += (_, _) => QueueBadgeRefresh();
        _desktopController.ImportActivityChanged += (_, _) =>
        {
            imageListViewBehavior.SetImportActive(_desktopController.IsImportActive);
            Invoker.Current.InvokeDispatch(() =>
                Commands.SaveOriginalPdf.Enabled = ImageList.Images.Any() && !_desktopController.IsImportActive);
        };
        _listView.Selection = ImageList.Selection;
        _listView.ItemClicked += ListViewItemClicked;
        _listView.Drop += ListViewDrop;
        _listView.SelectionChanged += ListViewSelectionChanged;
        _listView.ImageSize = new Size(_thumbnailController.VisibleSize, _thumbnailController.VisibleSize);
        _listView.ContextMenu = _contextMenu;

        // TODO: Fix Eto so that we don't need to set an item here (otherwise the first time we right click nothing happens)
        _contextMenu.Items.Add(Commands.SelectAll);
        _contextMenu.Opening += OpeningContextMenu;
        EtoPlatform.Current.AttachMouseWheelEvent(_listView.Control, ListViewMouseWheel);
        EtoPlatform.Current.AttachMouseMoveEvent(_listView.Control, ListViewMouseMove);
        EtoPlatform.Current.HandleKeyDown(this, _keyboardShortcuts.Perform);
        EtoPlatform.Current.HandleKeyDown(_listView.Control, _keyboardShortcuts.Perform);

        //
        // Shown += FDesktop_Shown;
        // Closing += FDesktop_Closing;
        // Closed += FDesktop_Closed;
        _thumbnailController.ListView = _listView;
        _thumbnailController.ThumbnailSizeChanged += ThumbnailController_ThumbnailSizeChanged;
        EtoPlatform.Current.AttachDpiDependency(this, scale => _thumbnailController.Oversample = scale);
        ImageList.EncodingChanged += QueueBadgeRefresh;
        ImageList.SelectionChanged += ImageList_SelectionChanged;
        ImageList.ImagesUpdated += ImageList_ImagesUpdated;
        ImageList.ImagesThumbnailInvalidated += ImageList_ImagesThumbnailInvalidated;
        _profileManager.ProfilesUpdated += ProfileManager_ProfilesUpdated;
        _editWithController.AppChanged += EditWithController_AppChanged;
        _notificationArea =new NotificationArea(_notificationManager, LayoutController);
    }

    protected override void BuildLayout()
    {
        FormStateController.AutoLayoutSize = false;
        FormStateController.DefaultClientSize = new Size(1210, 600);
        EtoPlatform.Current.AttachDpiDependency(this, _ =>
            MinimumSize = Size.Round(new SizeF(600, 300) * EtoPlatform.Current.GetLayoutScaleFactor(this)));

        LayoutController.RootPadding = 0;
        var mainContent = L.Overlay(
            // For WinForms, we add 1px of top padding to give us room to draw a border above the listview
            _listView.Control.Padding(top: EtoPlatform.Current.IsWinForms ? 1 : 0),
            L.Column(
                C.Filler(),
                L.Row(
                    GetControlButtons(),
                    C.Filler(),
                    _notificationArea.Content)
            ).Padding(8)
        ).Scale();
        LayoutController.Content = BuildSidebarLayout(mainContent);
    }

    protected bool SidebarHidden => Config.Get(c => c.HiddenButtons).HasFlag(ToolbarButtons.Sidebar);

    protected virtual LayoutElement BuildSidebarLayout(LayoutElement mainContent)
    {
        return L.LeftPanel(
            SidebarHidden ? C.None() : _sidebar.CreateView(this),
            mainContent
        ).SizeConfig(
            () => Config.Get(c => c.SidebarWidth),
            width => Config.User.Set(c => c.SidebarWidth, width),
            Sidebar.MIN_SIDEBAR_WIDTH,
            Sidebar.MIN_CONTENT_WIDTH);
    }

    private void OpeningContextMenu(object? sender, EventArgs e)
    {
        _contextMenu.Items.Clear();
        if (!EtoPlatform.Current.IsMac)
        {
            // TODO: Can't do this on Mac yet as it disables the menu item indefinitely
            Commands.Paste.Enabled = _pasteAfterCommand.Enabled = _pasteAtEndCommand.Enabled =
                _imageTransfer.IsInClipboard() || Clipboard.Instance.ContainsImage;
        }
        if (ImageList.Selection.Any())
        {
            _contextMenuImage = GetContextMenuImage();
            Commands.MoveToPosition.Enabled = ImageList.Selection.Count < ImageList.Images.Count;
            // TODO: Is this memory leaking (because of event handlers) when commands are converted to menuitems?
            _contextMenu.Items.AddRange(
            [
                C.ButtonMenuItem(this, Commands.ViewImage),
                new SeparatorMenuItem(),
                C.ButtonMenuItem(this, Commands.SelectAll),
                C.ButtonMenuItem(this, Commands.Copy),
                C.ButtonMenuItem(this, Commands.RecognizeAgainSelected),
                C.ButtonMenuItem(this, _pasteAfterCommand),
                C.ButtonMenuItem(this, _pasteAtEndCommand),
                new SeparatorMenuItem(),
                C.ButtonMenuItem(this, Commands.MoveToPosition),
                C.ButtonMenuItem(this, Commands.ExtractSelected),
                new SeparatorMenuItem(),
                C.ButtonMenuItem(this, Commands.Undo),
                C.ButtonMenuItem(this, Commands.Redo),
                new SeparatorMenuItem(),
                C.ButtonMenuItem(this, Commands.Delete)
            ]);
        }
        else
        {
            _contextMenu.Items.AddRange(
            [
                C.ButtonMenuItem(this, Commands.SelectAll),
                C.ButtonMenuItem(this, Commands.Paste),
                new SeparatorMenuItem(),
                C.ButtonMenuItem(this, Commands.Undo),
                C.ButtonMenuItem(this, Commands.Redo)
            ]);
        }
    }

    /// <summary>
    /// Gets the image that the context menu was opened on. If the platform can't tell us which one it was, we fall back
    /// to the last selected image.
    /// </summary>
    protected virtual UiImage? GetContextMenuImage()
    {
        var selection = ImageList.Selection;
        return ImageList.Images.LastOrDefault(selection.Contains);
    }

    private void ImageList_SelectionChanged(object? sender, EventArgs e)
    {
        Invoker.Current.InvokeDispatch(() =>
        {
            UpdateToolbar();
            _listView.Selection = ImageList.Selection;
        });
    }

    private void ImageList_ImagesUpdated(object? sender, ImageListEventArgs e)
    {
        Invoker.Current.InvokeDispatch(UpdateToolbar);
    }

    private void ImageList_ImagesThumbnailInvalidated(object? sender, ImageListEventArgs e)
    {
        Invoker.Current.InvokeDispatch(UpdateToolbar);
    }

    private void ProfileManager_ProfilesUpdated(object? sender, EventArgs e)
    {
        UpdateScanButton();
        UpdateProfilesToolbar();
    }

    private void ThumbnailController_ThumbnailSizeChanged(object? sender, EventArgs e)
    {
        SetThumbnailSpacing(_thumbnailController.VisibleSize, EtoPlatform.Current.GetScaleFactor(this));
        UpdateToolbar();
    }

    protected UiImageList ImageList { get; }
    protected DesktopCommands Commands => _commands.Value;

    public void ReassignKeyboardShortcuts()
    {
        _keyboardShortcuts.Assign(Commands);
        UpdateScanButton();
        RecreateToolbarsAndMenus();
    }

    protected virtual void RecreateToolbarsAndMenus() => CreateToolbarsAndMenus();

    /// <summary>
    /// Updates the toolbars to reflect the current toolbar settings (buttons, position, etc.).
    /// </summary>
    public void ApplyToolbarSettings()
    {
        RecreateToolbarsAndMenus();
        PlaceToolbars();
    }

    /// <summary>
    /// Shows the toolbars using the given config (e.g. with uncommitted settings), or the actual config if null.
    /// </summary>
    public void PreviewToolbarSettings(Naps2Config? previewConfig)
    {
        var oldConfig = ToolbarConfig;
        _toolbarPreviewConfig = previewConfig;
        // Recreating the toolbar is relatively slow, so only do it if the buttons have changed
        if (ToolbarConfig.Get(c => c.HiddenButtons) != oldConfig.Get(c => c.HiddenButtons) ||
            ToolbarConfig.Get(c => c.ExtraButtons) != oldConfig.Get(c => c.ExtraButtons))
        {
            RecreateToolbarsAndMenus();
        }
        PlaceToolbars();
    }

    /// <summary>
    /// The config used for toolbar settings, which may include uncommitted settings being previewed.
    /// </summary>
    protected Naps2Config ToolbarConfig => _toolbarPreviewConfig ?? Config;

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        _imageListSyncer = new ImageListSyncer(ImageList, _listView.ApplyDiffs, SynchronizationContext.Current!);
        EtoPlatform.Current.AttachDpiDependency(_listView.Control,
            scale => SetThumbnailSpacing(_thumbnailController.VisibleSize, scale));
        _desktopController.PreInitialize();
        // Set the toolbar state before the form is rendered so it doesn't visibly change
        UpdateToolbar();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await _desktopController.Initialize();
    }

    protected bool UserClosing { get; set; } = true;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_desktopController.PrepareForClosing(UserClosing))
        {
            e.Cancel = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _desktopController.Cleanup();

        // TODO: Make sure we don't have any remaining memory leaks (toolbars? commands?)
        _thumbnailController.ThumbnailSizeChanged -= ThumbnailController_ThumbnailSizeChanged;
        ImageList.EncodingChanged -= QueueBadgeRefresh;
        ImageList.SelectionChanged -= ImageList_SelectionChanged;
        ImageList.ImagesUpdated -= ImageList_ImagesUpdated;
        ImageList.ImagesThumbnailInvalidated -= ImageList_ImagesThumbnailInvalidated;
        _profileManager.ProfilesUpdated -= ProfileManager_ProfilesUpdated;
        _editWithController.AppChanged -= EditWithController_AppChanged;
        _notificationArea.Dispose();
        _imageListSyncer?.Dispose();
    }

    protected virtual void CreateToolbarsAndMenus()
    {
        if (ToolBar == null)
        {
            ToolBar = new ToolBar();
            ConfigureToolbars();
        }
        else
        {
            ToolBar.Items.Clear();
        }

        var hiddenButtons = ToolbarConfig.Get(c => c.HiddenButtons);
        // Separators are only added between non-empty groups of buttons
        bool hasButtons = false;
        bool separatorPending = false;

        if (ShowButton(ToolbarButtons.Scan))
            CreateToolbarButtonWithMenu(Commands.Scan, DesktopToolbarMenuType.Scan, new MenuProvider()
                .Dynamic(_scanMenuCommands)
                .Separator()
                .Append(Commands.NewProfile)
                .Append(Commands.BatchScan)
                .Append(Config.Get(c => c.DisableScannerSharing) ? null : Commands.ScannerSharing));
        if (ShowButton(ToolbarButtons.Profiles))
            CreateToolbarButton(Commands.Profiles);
        if (ShowButton(ToolbarButtons.Recognize))
            CreateToolbarButtonWithMenu(Commands.Recognize, DesktopToolbarMenuType.Recognize, new MenuProvider()
                .Append(Commands.RecognizeAll)
                .Append(Commands.RecognizeAgainSelected)
                .Separator()
                .Append(Commands.ClearTextSelected)
                .Append(Commands.ClearTextAll)
                .Separator()
                .Append(Commands.OcrSettings)
                .Separator()
                .Dynamic(_autoRecognizeCommands));
        if (ShowButton(ToolbarButtons.Import))
            CreateToolbarButton(Commands.Import);
        separatorPending = true;
        if (ShowButton(ToolbarButtons.SavePdf))
            CreateToolbarButtonWithMenu(Commands.SavePdf, DesktopToolbarMenuType.SavePdf, new MenuProvider()
                .Append(Commands.SaveAllPdf)
                .Append(Commands.SaveSelectedPdf)
                .Append(Commands.SaveSeparatePdfs)
                .Append(Commands.SaveOriginalPdf)
                .Separator()
                .Append(Commands.PdfSettings));
        if (ShowButton(ToolbarButtons.ExternalNaming))
        {
            CreateToolbarButton(new ActionCommand(ToggleExternalNaming)
            {
                Text = ExternalNameForm.LabelFor("Обработка\nимени", "File\nnaming"),
                ToolTip = ExternalNameForm.LabelFor("Применять обработку имени файла", "Apply external file naming"),
                IconName = Config.Get(c => c.PdfSettings.ExternalNameEnabled) ? "naming_on" : "naming_off",
                Enabled = !Config.AppLocked.Has(c => c.PdfSettings.ExternalNameEnabled)
            });
        }
        if (ShowButton(ToolbarButtons.SaveOriginalPdf))
            CreateToolbarButton(Commands.SaveOriginalPdf);
        if (ShowButton(ToolbarButtons.SaveSeparatePdfs))
            CreateToolbarButton(Commands.SaveSeparatePdfs);
        if (ShowButton(ToolbarButtons.SaveImages))
            CreateToolbarButtonWithMenu(Commands.SaveImages, DesktopToolbarMenuType.SaveImages, new MenuProvider()
                .Append(Commands.SaveAllImages)
                .Append(Commands.SaveSelectedImages)
                .Separator()
                .Append(Commands.ImageSettings));
        bool compactExtract = ShowButton(ToolbarButtons.ExtractPair);
        if (compactExtract)
            CreateToolbarStackedButtons(Commands.ExtractSelected, Commands.ExtractEachCompact);
        if (!compactExtract && ShowButton(ToolbarButtons.Extract))
            CreateToolbarButtonWithMenu(Commands.ExtractSelected, DesktopToolbarMenuType.Extract, new MenuProvider()
                .Append(Commands.ExtractSeparatePdfs));
        if (!compactExtract && ShowButton(ToolbarButtons.ExtractSeparatePdfs))
            CreateToolbarButton(Commands.ExtractSeparatePdfs);
        if (PlatformCompat.System.CanEmail && ShowButton(ToolbarButtons.EmailPdf))
            CreateToolbarButtonWithMenu(Commands.EmailPdf, DesktopToolbarMenuType.EmailPdf, new MenuProvider()
                .Append(Commands.EmailAll)
                .Append(Commands.EmailSelected)
                .Separator()
                .Append(Commands.EmailSettings)
                .Append(Commands.PdfSettings));
        if (PlatformCompat.System.CanPrint && ShowButton(ToolbarButtons.Print))
            CreateToolbarButton(Commands.Print);
        separatorPending = true;
        if (ShowButton(ToolbarButtons.Image))
            CreateToolbarMenu(Commands.ImageMenu, new MenuProvider()
                .Append(Commands.ViewImage)
                .Separator()
                .Append(Commands.Crop)
                .Append(Commands.BrightCont)
                .Append(Commands.HueSat)
                .Append(Commands.BlackWhite)
                .Append(Commands.Sharpen)
                .Append(Commands.DocumentCorrection)
                .Append(Commands.Compress)
                .Separator()
                .Append(Commands.Split)
                .Append(Commands.Combine)
                .Separator()
                .Dynamic(_editWithCommands)
                .Append(Commands.EditWithPick)
                .Separator()
                .Append(Commands.ResetImage));
        if (ShowButton(ToolbarButtons.Rotate))
            CreateToolbarMenu(Commands.RotateMenu, GetRotateMenuProvider());
        if (ShowButton(ToolbarButtons.RotateButtons))
        {
            // Two columns of stacked buttons: Left/Right and 180/Deskew
            CreateToolbarStackedButtons(Commands.RotateLeftCompact, Commands.RotateRightCompact);
            CreateToolbarStackedButtons(Commands.Rotate180Compact, Commands.DeskewCompact);
        }
        if (ShowButton(ToolbarButtons.Move))
            CreateToolbarStackedButtons(Commands.MoveUp, Commands.MoveDown);
        if (ShowButton(ToolbarButtons.Reorder))
        {
            var menuProvider = new MenuProvider();
            if (!hiddenButtons.HasFlag(ToolbarButtons.ManualDuplex))
            {
                menuProvider
                    .Append(Commands.ManualDuplex)
                    .Dynamic(_manualDuplexPreviewCommands)
                    .Separator();
            }
            if (!hiddenButtons.HasFlag(ToolbarButtons.Interleave))
            {
                menuProvider
                    .Append(Commands.Interleave)
                    .Append(Commands.Deinterleave)
                    .Append(Commands.AltInterleave)
                    .Append(Commands.AltDeinterleave)
                    .Separator();
            }
            menuProvider.SubMenu(Commands.ReverseMenu, new MenuProvider()
                .Append(Commands.ReverseAll)
                .Append(Commands.ReverseSelected));
            CreateToolbarMenu(Commands.ReorderMenu, menuProvider);
        }
        separatorPending = true;
        if (ShowButton(ToolbarButtons.Delete))
            CreateToolbarButton(Commands.Delete);
        if (ShowButton(ToolbarButtons.Clear))
            CreateToolbarButton(Commands.ClearAll);
        separatorPending = true;
        if (ShowButton(ToolbarButtons.Language))
            CreateToolbarMenu(Commands.LanguageMenu, GetLanguageMenuProvider());
        MaybeCreateToolbarStackedButtons(
            Commands.Settings, ShowButton(ToolbarButtons.Settings),
            Commands.About, ShowButton(ToolbarButtons.About));

        bool ShowButton(ToolbarButtons button)
        {
            if (!ToolbarConfig.IsToolbarButtonShown(button)) return false;
            if (separatorPending && hasButtons)
            {
                CreateToolbarSeparator();
            }
            separatorPending = false;
            hasButtons = true;
            return true;
        }
    }

    private void MaybeCreateToolbarStackedButtons(Command command1, bool show1, Command command2, bool show2)
    {
        if (show1 && show2)
        {
            CreateToolbarStackedButtons(command1, command2);
        }
        else if (show1)
        {
            CreateToolbarButton(command1);
        }
        else if (show2)
        {
            CreateToolbarButton(command2);
        }
    }

    public virtual void ShowToolbarMenu(DesktopToolbarMenuType menuType)
    {
    }

    protected MenuProvider GetRotateMenuProvider() =>
        new MenuProvider()
            .Append(Commands.RotateLeft)
            .Append(Commands.RotateRight)
            .Append(Commands.Flip)
            .Append(Commands.Deskew)
            .Append(Commands.CustomRotate);

    protected MenuProvider GetLanguageMenuProvider()
    {
        return new MenuProvider().Dynamic(_languageMenuCommands);
    }

    protected virtual void ConfigureToolbars()
    {
    }

    protected virtual void UpdateProfilesToolbar()
    {
    }

    public virtual void PlaceToolbars()
    {
    }

    protected MenuProvider GetToolbarContextMenuProvider() =>
        new MenuProvider().Append(Commands.CustomizeToolbar);

    public virtual void UpdateListView() => Invalidate();

    protected virtual void CreateToolbarButton(Command command) => throw new InvalidOperationException();

    protected virtual void CreateToolbarButtonWithMenu(Command command, DesktopToolbarMenuType menuType,
        MenuProvider menu) =>
        throw new InvalidOperationException();

    protected virtual void CreateToolbarMenu(Command command, MenuProvider menu) =>
        throw new InvalidOperationException();

    protected virtual void CreateToolbarStackedButtons(Command command1, Command command2) =>
        throw new InvalidOperationException();

    protected virtual void CreateToolbarSeparator() => throw new InvalidOperationException();

    protected SubMenuItem CreateSubMenu(Command menuCommand, MenuProvider menuProvider) =>
        C.SubMenuItem(this, menuCommand, menuProvider);

    protected virtual LayoutElement GetControlButtons()
    {
        return L.Row(GetSidebarButton(), GetZoomButtons());
    }

    protected LayoutElement GetSidebarButton()
    {
        if (Config.Get(c => c.HiddenButtons).HasFlag(ToolbarButtons.Sidebar))
        {
            return C.None();
        }
        var toggleSidebar = C.ImageButton(Commands.ToggleSidebar);
        EtoPlatform.Current.ConfigureZoomButton(toggleSidebar, "application_side_list");
        return toggleSidebar.AlignTrailing();
    }

    protected virtual LayoutElement GetZoomButtons()
    {
        var zoomIn = C.ImageButton(Commands.ZoomIn);
        EtoPlatform.Current.ConfigureZoomButton(zoomIn, "zoom_in");
        var zoomOut = C.ImageButton(Commands.ZoomOut);
        EtoPlatform.Current.ConfigureZoomButton(zoomOut, "zoom_out");
        return L.Row(zoomOut.AlignTrailing(), zoomIn.AlignTrailing()).Spacing(-1);
    }

    private void InitLanguageDropdown()
    {
        _languageMenuCommands.Value = _cultureHelper.GetAvailableCultures().Select(x =>
            new ActionCommand(() => SetCulture(x.langCode))
            {
                MenuText = x.langName
            }).ToImmutableList<Command>();
    }

    // Redraws the thumbnails (and so their badges) shortly after a change. Changes often come in bulk and from other
    // threads, so they're batched into a single refresh on the UI thread.
    internal void QueueBadgeRefresh()
    {
        if (Interlocked.Exchange(ref _badgeRefreshQueued, 1) == 1)
        {
            return;
        }
        Task.Delay(300).ContinueWith(_ => Invoker.Current.InvokeDispatch(() =>
        {
            Interlocked.Exchange(ref _badgeRefreshQueued, 0);
            EtoPlatform.Current.RefreshPageTextBadges(_listView);
        }));
    }

    /// <summary>
    /// Changes the interface language, which recreates the desktop window.
    /// </summary>
    public void ChangeLanguage(string cultureId) => SetCulture(cultureId);

    protected virtual void SetCulture(string cultureId)
    {
        _desktopController.Suspend();
        try
        {
            Config.User.Set(c => c.Culture, cultureId);
            _cultureHelper.SetCulturesFromConfig();
            FormStateController.DoSaveFormState();
            var newDesktop = FormFactory.Create<DesktopForm>();
            newDesktop.Show();
            Application.Instance.MainForm = newDesktop;
            Close();
        }
        finally
        {
            _desktopController.Resume();
        }
        // TODO: If we make any other forms non-modal, we will need to refresh them too
    }

    protected virtual void UpdateToolbar()
    {
        // Top-level toolbar items
        Commands.ImageMenu.Enabled =
            Commands.RotateMenu.Enabled = Commands.MoveUp.Enabled = Commands.MoveDown.Enabled =
                Commands.RotateLeftCompact.Enabled = Commands.RotateRightCompact.Enabled =
                    Commands.Rotate180Compact.Enabled = Commands.DeskewCompact.Enabled =
                        Commands.ClearTextSelected.Enabled =
                            Commands.Delete.Enabled = ImageList.Selection.Any();
        // Extract requires an actual page still in the list, not just a
        // potentially stale selection.
        Commands.ExtractSelected.Enabled =
            ImageList.Selection.Any(image => ImageList.Images.Contains(image));
        Commands.SaveOriginalPdf.Enabled = ImageList.Images.Any() && !_desktopController.IsImportActive;
        Commands.SavePdf.Enabled = Commands.SaveImages.Enabled = Commands.ClearAll.Enabled =
            Commands.ReorderMenu.Enabled =
                Commands.EmailPdf.Enabled = Commands.Print.Enabled = ImageList.Images.Any();

        // "All" dropdown items
        Commands.SaveAllPdf.Text = Commands.SaveAllImages.Text = Commands.EmailAll.Text =
            Commands.ReverseAll.Text = string.Format(MiscResources.AllCount, ImageList.Images.Count);
        Commands.SaveAllPdf.Enabled = Commands.SaveAllImages.Enabled = Commands.SaveAll.Enabled =
            Commands.EmailAll.Enabled = Commands.ReverseAll.Enabled = ImageList.Images.Any();

        // "Selected" dropdown items
        Commands.SaveSelectedPdf.Text = Commands.SaveSelectedImages.Text = Commands.EmailSelected.Text =
            Commands.ReverseSelected.Text = string.Format(MiscResources.SelectedCount, ImageList.Selection.Count);
        Commands.SaveSelectedPdf.Enabled = Commands.SaveSelectedImages.Enabled = Commands.SaveSelected.Enabled =
            Commands.EmailSelected.Enabled = Commands.ReverseSelected.Enabled = ImageList.Selection.Any();

        var count = ImageList.Selection.Count;
        Commands.SaveSeparatePdfs.SetCaptions(DesktopCommands.SaveSeparateLabel, string.Format(ExternalNameForm.LabelFor(
            "Выбранные по одному ({0})", "Selected individually ({0})"), count));
        Commands.ExtractSeparatePdfs.SetCaptions(ExternalNameForm.LabelFor("Извлечь\nпо одному", "Extract\nindividually"), string.Format(ExternalNameForm.LabelFor(
            "Извлечь по одному ({0})", "Extract individually ({0})"), count));
        Commands.ExtractEachCompact.Enabled = Commands.SaveSeparatePdfs.Enabled = Commands.ExtractSeparatePdfs.Enabled = Commands.ExtractSelected.Enabled;

        // Other
        Commands.SelectAll.Enabled = ImageList.Images.Any();
        Commands.Undo.Enabled = ImageList.CanUndo;
        Commands.Redo.Enabled = ImageList.CanRedo;
        // TODO: Set undo/redo text here (e.g. "Undo Brightness/Contrast" instead of just "Undo")
        Commands.ZoomIn.Enabled = ImageList.Images.Any() && _thumbnailController.VisibleSize < ThumbnailSizes.MAX_SIZE;
        Commands.ZoomOut.Enabled = ImageList.Images.Any() && _thumbnailController.VisibleSize > ThumbnailSizes.MIN_SIZE;
        Commands.NewProfile.Enabled =
            !(Config.Get(c => c.NoUserProfiles) && _profileManager.Profiles.Any(x => x.IsLocked));
        Commands.Combine.Enabled = ImageList.Images.Count > 1;
    }

    private void UpdateScanButton()
    {
        var defaultProfile = _profileManager.DefaultProfile;
        UpdateTitle(defaultProfile);
        var commandList = _profileManager.Profiles.Select(profile =>
                new ActionCommand(() => _desktopScanController.ScanWithProfile(profile))
                {
                    MenuText = profile.DisplayName.Replace("&", "&&"),
                    IconName = profile == defaultProfile ? "accept" : null
                })
            .ToImmutableList<Command>();
        for (int i = 0; i < commandList.Count; i++)
        {
            _keyboardShortcuts.AssignProfileShortcut(i + 1, commandList[i]);
        }
        _scanMenuCommands.Value = commandList;
    }

    private void EditWithController_AppChanged(object? sender, EventArgs e) => UpdateEditWithApp();

    private void UpdateEditWithApp()
    {
        if (_editWithController.HasApp)
        {
            _editWithCommands.Value = ImmutableList.Create((Command) Commands.CreateEditWithApp());
        }
        else
        {
            _editWithCommands.Value = ImmutableList<Command>.Empty;
        }
    }

    public void UpdateManualDuplex()
    {
        _manualDuplexPreviewCommands.Value = Config.Get(c => c.ManualDuplexSettings.AlwaysShowPreview)
            ? []
            : [Commands.ManualDuplexPreview];
    }

    private void UpdateAutoRecognize()
    {
        // Automatic OCR is either off, on for pages without text, or on for all scans (including ones that already
        // have text from being run through OCR elsewhere). These act as radio items that can also be unchecked, with
        // the icon acting as the check mark.
        bool auto = Config.Get(c => c.EnableOcr);
        bool allScans = Config.Get(c => c.OcrAllScans);
        bool withoutText = auto && !allScans;
        allScans = auto && allScans;
        _autoRecognizeCommands.Value = ImmutableList.Create<Command>(
            new ActionCommand(() => SetAutoRecognize(!withoutText, false))
            {
                MenuText = UiStrings.AutoOcrWithoutText,
                IconName = withoutText ? "accept" : null
            },
            new ActionCommand(() => SetAutoRecognize(!allScans, true))
            {
                MenuText = UiStrings.AutoOcrAllScans,
                IconName = allScans ? "accept" : null
            });
        // The toolbar button also shows which mode is active
        Commands.Recognize.IconName = allScans ? "text_auto_all" : withoutText ? "text_auto" : "text";
    }

    private void ToggleExternalNaming()
    {
        var settings = Config.Get(c => c.PdfSettings);
        var scope = Config.Get(c => c.RememberPdfSettings) ? Config.User : Config.Run;
        if (!settings.ExternalNameEnabled && string.IsNullOrWhiteSpace(settings.ExternalProgram))
        {
            using var dialog = new ExternalNameForm(Config, settings);
            dialog.ShowModal();
            if (!dialog.Accepted) return;
            scope.Set(c => c.PdfSettings, dialog.ApplyTo(settings) with { ExternalNameEnabled = true });
        }
        else
        {
            scope.Set(c => c.PdfSettings.ExternalNameEnabled, !settings.ExternalNameEnabled);
        }
        Invoker.Current.InvokeDispatch(ApplyToolbarSettings);
    }

    private void SetAutoRecognize(bool auto, bool allScans)
    {
        if (auto && !_desktopController.IsOcrEnabled)
        {
            // OCR needs to be set up (i.e. have a language selected) before it can run automatically
            Commands.OcrSettings.Execute();
            if (!_desktopController.IsOcrEnabled)
            {
                return;
            }
        }
        Config.User.Set(c => c.EnableOcr, auto);
        Config.User.Set(c => c.OcrAllScans, auto && allScans);
        // Updating the command list recreates the menu items, so we need to wait until the click is fully handled
        Invoker.Current.InvokeDispatch(() =>
        {
            UpdateAutoRecognize();
            ApplyToolbarSettings();
        });
    }

    protected virtual void UpdateTitle(ScanProfile? defaultProfile)
    {
        Title = BuildVariant.ApplyToTitle(
            string.Format(UiStrings.Naps2TitleFormat, defaultProfile?.DisplayName ?? UiStrings.Naps2FullName));
    }

    private void ListViewMouseWheel(object? sender, MouseEventArgs e)
    {
        if (e.Modifiers.HasFlag(Keys.Control))
        {
            _thumbnailController.StepSize(e.Delta.Height);
            e.Handled = true;
        }
    }

    private void ListViewMouseMove(object? sender, MouseEventArgs e)
    {
        _notificationManager.StartTimers();
    }

    protected virtual void SetThumbnailSpacing(int thumbnailSize, float scale)
    {
    }

    private void ListViewItemClicked(object? sender, EventArgs e) => _desktopSubFormController.ShowViewerForm();

    private void ListViewSelectionChanged(object? sender, EventArgs e)
    {
        ImageList.UpdateSelection(_listView.Selection);
        UpdateToolbar();
    }

    private void ListViewDrop(object? sender, DropEventArgs args)
    {
        if (args.CustomData != null)
        {
            var data = _imageTransfer.FromBinaryData(args.CustomData);
            if (data.ProcessId == Process.GetCurrentProcess().Id)
            {
                DragMoveImages(args.Position);
            }
            else
            {
                _desktopController.ImportDirect(data, false);
            }
        }
        else if (args.FilePaths != null)
        {
            // Leave the native Windows Drop event before showing a modal import progress dialog.
            var files = args.FilePaths;
            Invoker.Current.InvokeDispatch(() => _desktopController.ImportFiles(files, fromDrop: true));
        }
    }

    private void DragMoveImages(int position)
    {
        if (!ImageList.Selection.Any())
        {
            return;
        }
        if (position != -1)
        {
            _imageListActions.MoveTo(position);
        }
    }

    public virtual void ToggleSidebar()
    {
        _sidebar.ToggleVisibility();
    }
}