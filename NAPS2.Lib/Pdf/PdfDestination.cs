using System.Threading;
using NAPS2.EtoForms;
using NAPS2.EtoForms.Ui;

namespace NAPS2.Pdf;

/// <summary>Check before OCR, then replace only after a complete PDF is available.</summary>
internal sealed class PdfDestination
{
    private readonly Func<string, Exception, string?> _resolve;

    internal PdfDestination(Func<string, Exception, string?> resolve) => _resolve = resolve;

    internal PdfDestination(Naps2Config config, DialogHelper dialogs)
    {
        _resolve = (path, error) => Invoker.Current.InvokeGet(() =>
        {
            using var form = new ChoiceForm(config)
            {
                Title = T("Не удалось сохранить PDF", "Could not save PDF"),
                Message = Path.GetFileName(path) + Environment.NewLine + Describe(path, error),
                Choices = [T("Повторить", "Retry"), T("Сохранить как…", "Save as…")]
            };
            form.ShowModal();
            if (form.SelectedChoice == 0) return path;
            return form.SelectedChoice == 1 && dialogs.PromptToSavePdf(path, out var other) ? other : null;
        });
    }

    private static string T(string ru, string en) => ExternalNameForm.LabelFor(ru, en);

    internal static string Describe(string path, Exception error)
    {
        int code = error.HResult & 0xffff;
        if (code is 32 or 33 || (!OperatingSystem.IsWindows() && code == 11))
            return T("Файл занят другой программой. Закройте документ в программе просмотра и нажмите «Повторить».",
                "The file is in use. Close the document in the PDF viewer and click Retry.");
        if (code is 112 or 39 || (!OperatingSystem.IsWindows() && code == 28))
            return T("На диске недостаточно места. Освободите место или выберите другой диск.",
                "Not enough disk space. Free some space or choose another drive.");
        if (error is UnauthorizedAccessException)
        {
            if (File.Exists(path) && new FileInfo(path).IsReadOnly)
                return T("Файл доступен только для чтения. Снимите этот атрибут или выберите другое имя.",
                    "The file is read-only. Clear the attribute or choose a different name.");
            return T("Нет прав на запись. Выберите другую папку.", "Write access denied. Choose another folder.");
        }
        return T("Не удалось записать файл. Проверьте путь и доступность папки.",
            "Could not write the file. Check the path and folder availability.");
    }

    internal async Task<string?> WriteAsync(string path, Func<string, Task<bool>>? generate,
        CancellationToken token = default, string? prepared = null, bool overwrite = true,
        Func<string, string, bool>? commit = null)
    {
        string? owned = null;
        string? ready = prepared;
        try
        {
            while (!token.IsCancellationRequested)
            {
                string? local = null;
                try
                {
                    path = Path.GetFullPath(path);
                    var folder = Path.GetDirectoryName(path)!;
                    Directory.CreateDirectory(folder);
                    if (File.Exists(path))
                    {
                        if (!overwrite) throw new IOException("Destination already exists");
                        if (new FileInfo(path).IsReadOnly) throw new UnauthorizedAccessException();
                        using var check = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
                    }
                    if (ready == null)
                    {
                        owned = Path.Combine(folder, $".naps2-{Guid.NewGuid():N}.pdf");
                        using (File.Open(owned, FileMode.CreateNew, FileAccess.Write)) { }
                        if (!await generate!(owned)) return null;
                        ready = owned;
                    }
                    // If Save As changes volumes, preserve the completed file until commit succeeds.
                    var source = ready;
                    if (Path.GetDirectoryName(ready) != folder)
                    {
                        local = Path.Combine(folder, $".naps2-{Guid.NewGuid():N}.pdf");
                        await Task.Run(() => File.Copy(ready, local), token);
                        source = local;
                    }
                    token.ThrowIfCancellationRequested();
                    if (commit != null)
                    {
                        if (!commit(source, path)) return null;
                    }
                    else File.Move(source, path, overwrite);
                    return path;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.ErrorException($"PDF: {path}", ex);
                    if (token.IsCancellationRequested) return null;
                    var next = _resolve(path, ex);
                    if (next == null) return null;
                    if (next != path) overwrite = true;
                    path = next;
                }
                finally
                {
                    Cleanup(local);
                    if (ready == null) Cleanup(owned);
                }
            }
            return null;
        }
        finally
        {
            Cleanup(owned);
        }
    }

    private static void Cleanup(string? path)
    {
        if (path == null) return;
        try { File.Delete(path); }
        catch (Exception ex) { Log.ErrorException("PDF temporary file cleanup", ex); }
    }
}
