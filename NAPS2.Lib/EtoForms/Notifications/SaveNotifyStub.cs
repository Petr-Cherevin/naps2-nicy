namespace NAPS2.EtoForms.Notifications;

public class SaveNotifyStub : ISaveNotify
{
    public void PdfSaved(string path, int fileCount = 1)
    {
    }

    public void ImagesSaved(int imageCount, string path)
    {
    }
}