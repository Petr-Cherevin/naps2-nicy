namespace NAPS2.EtoForms.Notifications;

public class SaveNotification : NotificationModel
{
    public SaveNotification(string title, string path, int pdfCount = 0)
    {
        Title = title;
        Path = path;
        PdfCount = pdfCount;
    }

    public string Title { get; }
    public string Path { get; }
    public int PdfCount { get; }

    public override NotificationView CreateView()
    {
        return new SaveNotificationView(this);
    }
}