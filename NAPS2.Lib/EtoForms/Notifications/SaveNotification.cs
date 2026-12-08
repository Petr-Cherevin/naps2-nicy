namespace NAPS2.EtoForms.Notifications;

public class SaveNotification : NotificationModel
{
    public SaveNotification(string title, string path, IReadOnlyList<string>? pdfFiles = null)
    {
        Title = title;
        Path = path;
        PdfFiles = pdfFiles;
    }

    public string Title { get; }
    public string Path { get; }
    public IReadOnlyList<string>? PdfFiles { get; }

    public override NotificationView CreateView()
    {
        return new SaveNotificationView(this);
    }
}