using NAPS2.Pdf;

namespace NAPS2.EtoForms.Widgets;

internal sealed record EncodingBadge(PdfEncodingInfo Info, bool Saved)
{
    internal string Tooltip()
    {
        static string T(string ru, string en) => Ui.ExternalNameForm.LabelFor(ru, en);
        string mode = Info.Jpeg ? "JPEG" : T("сжатие без потерь", "lossless compression");
        var lines = new List<string>
        {
            (Saved ? T("В сохранённом PDF — ", "Saved PDF — ") :
                T("При сохранении ожидается — ", "Expected on save — ")) + mode
        };
        var edits = new List<string>();
        if (Info.Rotated) edits.Add(T("поворот", "rotation"));
        if (Info.Cropped) edits.Add(T("обрезка", "crop"));
        if (Info.Redacted) edits.Add(T("цензурирование", "redaction"));
        if (Info.Other) edits.Add(T("обработка изображения", "image editing"));
        if (Info.Pdf) edits.Add(T("растрирование PDF", "PDF rasterization"));
        if (edits.Count == 0) edits.Add(T("повторное кодирование изображения", "image re-encoding"));
        lines.Add(T("Причина — ", "Reason — ") + string.Join(", ", edits));
        if (Info.Method is int method)
            lines.Add(T("Интерполяция — ", "Interpolation — ") + (method switch
            {
                1 => T("бикубическая", "bicubic"), 2 => "Lanczos3", 3 => "Lanczos4",
                _ => T("стандартная NAPS2", "NAPS2 default")
            }));
        else if (Info.Rotated) lines.Add(T("Без интерполяции", "No interpolation"));
        if (Info.Jpeg)
        {
            lines.Add(T("Исходное качество — ", "Source quality — ") +
                (Info.OriginalQuality > 0 ? $"{Info.OriginalQuality}%" : T("неизвестно", "unknown")));
            lines.Add(T("Качество JPEG — ", "JPEG quality — ") +
                (Info.Quality > 0 ? $"{Info.Quality}%" : T("по умолчанию", "default")));
        }
        return string.Join(Environment.NewLine, lines);
    }
}
