using Eto.Forms;
using NAPS2.EtoForms.Layout;

namespace NAPS2.EtoForms.Notifications;

public class SaveNotificationView : LinkNotificationView
{
    private readonly LinkButton? _folderLink;

    public SaveNotificationView(SaveNotification model)
        : base(model, model.Title, model.PdfCount switch
        {
            0 => Path.GetFileName(model.Path),
            1 => Ui.ExternalNameForm.LabelFor("Открыть файл", "Open file"),
            _ => UiStrings.OpenFolder
        }, model.PdfCount > 1 ? Path.GetDirectoryName(model.Path) : model.Path, Path.GetDirectoryName(model.Path))
    {
        HideTimeout = model.PdfCount > 0 ? 2 * HIDE_SHORT : HIDE_SHORT;
        StartTimeoutOnShow = model.PdfCount > 0;
        if (model.PdfCount == 1)
        {
            _folderLink = C.Link(UiStrings.OpenFolder, OpenFolder);
        }
    }

    protected override void BeforeCreateContent()
    {
        base.BeforeCreateContent();
        if (_folderLink != null) _folderLink.BackgroundColor = BackgroundColor;
    }

    protected override LayoutElement SecondaryContent => _folderLink == null
        ? base.SecondaryContent
        : L.Row(base.SecondaryContent, _folderLink);
}
