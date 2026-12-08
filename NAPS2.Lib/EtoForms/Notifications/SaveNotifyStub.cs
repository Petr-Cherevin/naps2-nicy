namespace NAPS2.EtoForms.Notifications;

public class SaveNotifyStub : ISaveNotify
{
    public void PdfSaved(IReadOnlyList<string> paths)
    {
    }

    public void ImagesSaved(int imageCount, string path)
    {
    }
}