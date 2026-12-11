using System.Threading;
using Eto.Drawing;
using Eto.Forms;
using NAPS2.EtoForms.Layout;

namespace NAPS2.EtoForms.Ui;

internal sealed class QrSearchDialog : Dialog
{
    private readonly Label _page = new();
    private bool _finished;

    internal QrSearchDialog(CancellationTokenSource skip)
    {
        Title = ExternalNameForm.LabelFor("Поиск QR-кода…", "Searching for QR codes…");
        Resizable = false;
        ShowInTaskbar = false;
        var button = C.Button(ExternalNameForm.LabelFor("Пропустить поиск", "Skip search"), () => Close());
        AbortButton = button;
        Content = new StackLayout
        {
            Padding = new Padding(16),
            Spacing = 12,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Items = { _page, button }
        };
        Shown += (_, _) =>
        {
            if (_finished) Close();
        };
        Closed += (_, _) =>
        {
            if (!_finished) skip.Cancel();
        };
    }

    internal void SetPage(int number, int count) =>
        _page.Text = ExternalNameForm.LabelFor($"Страница {number} из {count}", $"Page {number} of {count}");

    internal void Finish()
    {
        _finished = true;
        if (Visible) Close();
    }
}
