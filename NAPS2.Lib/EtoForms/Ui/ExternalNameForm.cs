using System.Globalization;
using NAPS2.Pdf;
using Eto.Drawing;
using Eto.Forms;
using NAPS2.EtoForms.Layout;

namespace NAPS2.EtoForms.Ui;

internal sealed class ExternalNameForm : EtoDialogBase
{
    private readonly TextBox _program = new(), _arguments = new();
    private readonly DropDown _input = new();
    private readonly CheckBox _limitPages = C.CheckBox(LabelFor("Проверять первые страницы", "Search first pages"));
    private readonly NumericStepper _pages = new() { MinValue = 1, MaxValue = 100000, DecimalPlaces = 0 };
    private readonly CheckBox _limitLastPages = C.CheckBox(LabelFor("Проверять последние страницы", "Search last pages"));
    private readonly NumericStepper _lastPages = new() { MinValue = 1, MaxValue = 100000, DecimalPlaces = 0 };
    private readonly CheckBox _limitTime = C.CheckBox(LabelFor("Ограничить время поиска (сек.)", "Limit search time (seconds)"));
    private readonly NumericStepper _seconds = new() { MinValue = 1, MaxValue = 3600, DecimalPlaces = 0 };
    private readonly CheckBox _first = C.CheckBox(LabelFor("Прекратить поиск после первого QR-кода", "Stop after the first QR code"));
    internal static string LabelFor(string ru, string en) =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? ru : en;

    public ExternalNameForm(Naps2Config config, PdfSettings settings) : base(config)
    {
        Title = LabelFor("Имя файла из внешней программы", "Name from external program");
        _program.Text = settings.ExternalProgram ?? "";
        _arguments.Text = settings.ExternalArguments ?? "";
        _input.Items.Add(LabelFor("Значение QR-кода", "QR code value"));
        _input.Items.Add(LabelFor("Количество сохраняемых страниц", "Number of pages being saved"));
        _input.Items.Add(LabelFor("Сохраняемый документ", "Document being saved"));
        _input.SelectedIndex = settings.ExternalInput switch { "page-count" => 1, "document" => 2, "qr" => 0, _ => -1 };
        _limitPages.Checked = settings.LimitQrPages;
        _pages.Value = settings.QrPageLimit;
        _limitLastPages.Checked = settings.LimitQrLastPages;
        _lastPages.Value = settings.QrLastPageLimit;
        _limitTime.Checked = settings.LimitQrTime;
        _seconds.Value = settings.QrSeconds;
        _first.Checked = settings.FirstQrOnly;
        _input.SelectedIndexChanged += (_, _) => UpdateLimits();
        _limitPages.CheckedChanged += (_, _) => UpdateLimits();
        _limitLastPages.CheckedChanged += (_, _) => UpdateLimits();
        _limitTime.CheckedChanged += (_, _) => UpdateLimits();
        UpdateLimits();
    }

    private void UpdateLimits()
    {
        bool qr = _input.SelectedIndex == 0;
        _limitPages.Enabled = _limitLastPages.Enabled = _limitTime.Enabled = _first.Enabled = qr;
        _pages.Enabled = qr && _limitPages.Checked == true;
        _lastPages.Enabled = qr && _limitLastPages.Checked == true;
        _seconds.Enabled = qr && _limitTime.Checked == true;
    }

    internal PdfSettings ApplyTo(PdfSettings settings) => settings with
    {
        ExternalProgram = ProgramPath,
        ExternalArguments = Arguments,
        ExternalInput = Input,
        LimitQrPages = _limitPages.Checked == true,
        QrPageLimit = (int)_pages.Value,
        LimitQrLastPages = _limitLastPages.Checked == true,
        QrLastPageLimit = (int)_lastPages.Value,
        LimitQrTime = _limitTime.Checked == true,
        QrSeconds = (int)_seconds.Value,
        FirstQrOnly = _first.Checked == true
    };

    public bool Accepted { get; private set; }
    public string ProgramPath => _program.Text.Trim();
    public string Arguments => _arguments.Text;
    public string Input => _input.SelectedIndex switch { 1 => "page-count", 2 => "document", _ => "qr" };

    private void Browse(bool script)
    {
        using var picker = new OpenFileDialog();
        if (picker.ShowDialog(this) != DialogResult.Ok) return;
        if (script) _arguments.Text = "\"" + picker.FileName + "\"";
        else _program.Text = picker.FileName;
    }

    protected override void BuildLayout()
    {
        FormStateController.DefaultClientSize = new Size(680, 445);
        Resizable = true;
        LayoutController.Content = L.Column(
            C.Label(LabelFor("Программа", "Program")),
            L.Row(_program.Scale(), C.Button(LabelFor("Обзор…", "Browse…"), () => Browse(false))),
            C.Label(LabelFor("Аргументы", "Arguments")),
            L.Row(_arguments.Scale(), C.Button(LabelFor("Скрипт…", "Script…"), () => Browse(true))),
            C.Label(LabelFor("Передавать в программу", "Send to program")), _input,
            L.GroupBox(LabelFor("Поиск QR-кода", "QR search"), L.Column(
                L.Row(_limitPages, C.Filler(), _pages.Width(95)),
                L.Row(_limitLastPages, C.Filler(), _lastPages.Width(95)),
                L.Row(_limitTime, C.Filler(), _seconds.Width(95)),
                _first)),
            C.Label(LabelFor("Пример результата", "Example result")), new TextBox { Text = "2026-2-291", ReadOnly = true },
            C.Filler(), L.Row(C.Filler(), L.OkCancel(C.OkButton(this, Accept), C.CancelButton(this))));
    }

    private bool Accept()
    {
        if (!Path.IsPathFullyQualified(ProgramPath) || !File.Exists(ProgramPath))
        {
            MessageBox.Show(this, LabelFor("Выберите файл программы.", "Select a program file."));
            return false;
        }
        if (_input.SelectedIndex < 0)
        {
            MessageBox.Show(this, LabelFor("Выберите данные для передачи.", "Select the input to send."));
            return false;
        }
        return Accepted = true;
    }
}
