using Eto.Drawing;
using Eto.Forms;
using NAPS2.EtoForms.Layout;

namespace NAPS2.EtoForms.Notifications;

public class SaveNotificationView : LinkNotificationView
{
    private readonly SaveNotification _save;

    public SaveNotificationView(SaveNotification model)
        : base(model, model.Title, model.PdfFiles == null ? Path.GetFileName(model.Path) : UiStrings.OpenFolder,
            model.PdfFiles == null ? model.Path : Path.GetDirectoryName(model.Path), Path.GetDirectoryName(model.Path))
    {
        _save = model;
        StartTimeoutOnShow = model.PdfFiles != null;
        HideTimeout = StartTimeoutOnShow ? 2 * HIDE_SHORT : HIDE_SHORT;
    }

    protected override LayoutElement SecondaryContent => _save.PdfFiles is { } files
        ? L.Column(new FileLinks(files, BackgroundColor), base.SecondaryContent)
        : base.SecondaryContent;

    private sealed class FileLinks(IReadOnlyList<string> files, Color background) : LayoutColumn([])
    {
        private readonly List<(LinkButton Link, LayoutVisibility Visible)> _rows = [];
        private readonly Label _remaining = C.NoWrap("");
        private readonly LayoutVisibility _showRemaining = new(false);

        public override void Materialize(LayoutContext context)
        {
            if (Children.Count == 0)
            {
                _remaining.BackgroundColor = background;
                Children.Add(_remaining.Visible(_showRemaining));
            }
            var size = context.Window == null ? new Size(600, 300)
                : EtoPlatform.Current.GetClientSize(context.Window, true);
            double scale = Math.Max(1, context.Scale);
            double line = _remaining.Font.MeasureString("Ag").Height + context.DefaultSpacing + 2;
            // Keep the popup compact (half the viewport at most) and reserve room for
            // the title, padding and folder action before allocating rows for names.
            int slots = Math.Max(2, (int)((size.Height / scale * 0.5 - 24) / line) - 2);
            int visible = files.Count <= slots ? files.Count : slots - 1;
            double width = Math.Max(100, Math.Min(320, size.Width / scale - 90));
            while (_rows.Count < visible)
            {
                var path = files[_rows.Count];
                var link = C.Link("", () => ProcessHelper.OpenFile(path));
                link.ToolTip = Path.GetFileName(path);
                link.BackgroundColor = background;
                var visibility = new LayoutVisibility(true);
                Children.Insert(_rows.Count, link.Visible(visibility));
                _rows.Add((link, visibility));
            }
            for (int i = 0; i < _rows.Count; i++)
            {
                var (link, visibility) = _rows[i];
                visibility.IsVisible = i < visible;
                if (visibility.IsVisible) link.Text = FitName(link.Font, Path.GetFileName(files[i]), width);
            }
            int more = files.Count - visible;
            _showRemaining.IsVisible = more > 0;
            if (more > 0) _remaining.Text = string.Format(Ui.ExternalNameForm.LabelFor("Ещё файлов: {0}", "{0} more"), more);
            base.Materialize(context);
        }

        private static string FitName(Font font, string name, double width)
        {
            if (font.MeasureString(name).Width <= width) return name;
            var elements = System.Globalization.StringInfo.ParseCombiningCharacters(name);
            int low = 0, high = elements.Length - 1;
            string best = "…";
            while (low <= high)
            {
                int keep = (low + high) / 2;
                int tail = (keep + 1) / 2;
                var candidate = name[..elements[keep / 2]] + "…" +
                    (tail > 0 ? name[elements[elements.Length - tail]..] : "");
                if (font.MeasureString(candidate).Width <= width)
                {
                    best = candidate;
                    low = keep + 1;
                }
                else high = keep - 1;
            }
            return best;
        }
    }
}
