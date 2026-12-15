using Eto.Forms;
using NAPS2.EtoForms.Desktop;
using NAPS2.EtoForms.Layout;

namespace NAPS2.EtoForms.Ui;

/// <summary>
/// Settings for the image editor and the purely visual redaction outline.
/// </summary>
internal class EditingSettingsPanel : SettingsPanel
{
    private readonly EditWithController _editor;
    private readonly Label _editorName = new();
    private readonly Button _chooseEditor = new() { Text = PreviewEditingText.ChooseEditor };
    private readonly DropDown _outlineMode = new();
    private OpenWithEntry? _pendingEditor;
    private static string T(string ru, string en) => ExternalNameForm.LabelFor(ru, en);
    private readonly DropDown _method = new();
    private readonly DropDown _compression = new();
    private readonly NumericStepper _quality = new() { MinValue = 1, MaxValue = 100, DecimalPlaces = 0 };
    private readonly NumericStepper _fallback = new() { MinValue = 1, MaxValue = 100, DecimalPlaces = 0 };
    private readonly CheckBox _precise = C.CheckBox(T("Повышенная точность исправления перекоса", "Refine deskew angle"));
    private readonly CheckBox _preserve = C.CheckBox(T("Сохранять исходные пиксели при повороте в PDF", "Preserve original pixels when rotating in PDF"));

    public EditingSettingsPanel(IFormBase form, EditWithController editor) : base(form)
    {
        _editor = editor;
        _method.Items.Add(T("Стандартный NAPS2", "NAPS2 default"));
        _method.Items.Add(T("Бикубический", "Bicubic"));
        _method.Items.Add("Lanczos3");
        _method.Items.Add("Lanczos4");
        _compression.Items.Add(T("Как при сканировании", "Use original quality"));
        _compression.Items.Add(T("Как при сканировании +2", "Original quality +2"));
        _compression.Items.Add(T("Указать вручную", "Set manually"));
        _compression.Items.Add(T("Без потерь", "Lossless"));
        _compression.SelectedIndexChanged += (_, _) => UpdateQuality();
        _method.ToolTip = T("Для поворотов на произвольный угол, включая исправление перекоса.", "Used for arbitrary angles, including deskew.");
        _compression.ToolTip = T("При пересчёте пикселей для PDF. Источники без потерь сохраняются без потерь.", "For rotated PDF bitmaps. Lossless sources stay lossless.");
        _quality.ToolTip = T("Качество JPEG в ручном режиме.", "Manual JPEG quality.");
        _fallback.ToolTip = T("Если качество импортированного изображения определить не удалось.", "Used if imported JPEG quality is unknown.");
        _precise.ToolTip = T("Уточнять найденный угол с шагом 0,01°.", "Refine the angle in steps of 0.01°.");
        _preserve.ToolTip = T("По возможности задавать угол средствами PDF. Отдельный поворот на 90°, 180° или 270° сохраняется средствами PDF и при выключенной настройке.", "Use PDF rotation when possible. A standalone 90°, 180° or 270° rotation uses PDF rotation even when this option is off.");
        _outlineMode.Items.Add(new ListItem { Text = PreviewEditingText.OutlineDuringDrag });
        _outlineMode.Items.Add(new ListItem { Text = PreviewEditingText.OutlineNone });
        _outlineMode.Items.Add(new ListItem { Text = PreviewEditingText.OutlineUntilApply });
        _chooseEditor.Click += (_, _) =>
        {
            var chosen = _editor.PickApp();
            if (chosen != null)
            {
                _pendingEditor = chosen;
                _editorName.Text = chosen.Name;
            }
        };
        UpdateValues(Config);
    }

    public override string Title => PreviewEditingText.SettingsTitle;

    public override string IconName => "pencil";

    public override LayoutElement BuildScrollableLayout() =>
        L.Column(
            L.GroupBox(PreviewEditingText.EditorGroup,
                L.Column(
                    L.Row(C.Label(PreviewEditingText.CurrentEditor), _editorName),
                    _chooseEditor
                )
            ),
            L.GroupBox(PreviewEditingText.OutlineGroup, _outlineMode),
            L.GroupBox(T("Поворот и исправление перекоса", "Rotation and deskew"), L.Column(
                C.Label(T("Метод интерполяции", "Interpolation")), _method,
                C.Label(T("Качество JPEG после поворота в PDF", "JPEG quality after rotation in PDF")),
                L.Row(_compression.Scale(), _quality.Width(75), C.Label("%")),
                L.Row(C.Label(T("Если качество неизвестно", "If quality is unknown")), C.Filler(), _fallback.Width(75), C.Label("%")),
                _preserve, _precise))
        );

    private void UpdateQuality()
    {
        _quality.Enabled = _compression.SelectedIndex == 2 && !Config.AppLocked.Has(c => c.RotationQuality);
        _fallback.Enabled = _compression.SelectedIndex is 0 or 1 && !Config.AppLocked.Has(c => c.ImportedQuality);
    }

    private void UpdateValues(Naps2Config config)
    {
        var rotation = config.RotationOptions();
        _method.SelectedIndex = rotation.Method;
        _precise.Checked = rotation.Precise;
        _preserve.Checked = rotation.Preserve;
        _compression.SelectedIndex = rotation.Compression;
        _quality.Value = rotation.Quality;
        _fallback.Value = rotation.Fallback;
        _method.Enabled = !Config.AppLocked.Has(c => c.RotationMethod);
        _precise.Enabled = !Config.AppLocked.Has(c => c.PreciseDeskew);
        _preserve.Enabled = !Config.AppLocked.Has(c => c.PreservePdfPixels);
        _compression.Enabled = !Config.AppLocked.Has(c => c.RotationCompression);
        UpdateQuality();
        _pendingEditor = null;
        _editorName.Text = config.Get(c => c.EditWithAppName) ?? PreviewEditingText.NotSelected;
        _outlineMode.SelectedIndex = (int) config.Get(c => c.RedactionOutlineMode);
        _outlineMode.Enabled = !config.AppLocked.Has(c => c.RedactionOutlineMode);
        _chooseEditor.Enabled = !config.AppLocked.Has(c => c.EditWithAppPath);
    }

    public override void Save()
    {
        var transact = Config.User.BeginTransaction();
        transact.SetIfChanged(Config, c => c.RedactionOutlineMode,
            (RedactionOutlineMode) Math.Max(0, _outlineMode.SelectedIndex));
        transact.SetIfChanged(Config, c => c.RotationMethod, _method.SelectedIndex);
        transact.SetIfChanged(Config, c => c.PreciseDeskew, _precise.Checked == true);
        transact.SetIfChanged(Config, c => c.PreservePdfPixels, _preserve.Checked == true);
        transact.SetIfChanged(Config, c => c.RotationCompression, _compression.SelectedIndex);
        transact.SetIfChanged(Config, c => c.RotationQuality, (int)_quality.Value);
        transact.SetIfChanged(Config, c => c.ImportedQuality, (int)_fallback.Value);
        transact.Commit();

        if (_pendingEditor != null)
        {
            _editor.SelectApp(_pendingEditor);
            _pendingEditor = null;
        }
    }

    public override void RestoreDefaults() => UpdateValues(Config.DefaultsOnly);
}
