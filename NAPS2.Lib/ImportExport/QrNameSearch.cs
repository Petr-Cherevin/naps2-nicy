using System.Threading;
using Eto.Forms;
using NAPS2.EtoForms.Ui;
using NAPS2.Pdf;
using NAPS2.Scan;

namespace NAPS2.ImportExport;

internal static class QrNameSearch
{
    // A native render or a ZXing call may still be unwinding after the caller has stopped waiting.
    private static readonly SemaphoreSlim Decoder = new(1, 1);

    internal static async Task<string[]> ReadAsync(PdfSettings settings, IList<ProcessedImage> pages,
        Action<string>? report, CancellationToken skip = default)
    {
        int first = settings.LimitQrPages
            ? Math.Min(pages.Count, Math.Max(1, settings.QrPageLimit))
            : settings.LimitQrLastPages ? 0 : pages.Count;
        int last = settings.LimitQrLastPages
            ? Math.Min(pages.Count - first, Math.Max(1, settings.QrLastPageLimit))
            : 0;
        var indices = Enumerable.Range(0, first)
            .Concat(Enumerable.Range(pages.Count - last, last).Reverse());
        var values = new HashSet<string>(StringComparer.Ordinal);
        using var manual = CancellationTokenSource.CreateLinkedTokenSource(skip);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(manual.Token);
        if (settings.LimitQrTime) stop.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.QrSeconds, 1, 3600)));
        var token = stop.Token;
        var delay = Task.Delay(1000, token);
        QrSearchDialog? progress = null;
        Task? dialog = null;
        try
        {
            foreach (int i in indices)
            {
                token.ThrowIfCancellationRequested();
                string prefix = pages.Count > 1 ? $"Страница {i + 1} из {pages.Count} — " : "";
                report?.Invoke(prefix + "Начат поиск QR для имени PDF");
                progress?.SetPage(i + 1, pages.Count);
                var pending = ReadPageAsync(pages[i], settings.FirstQrOnly, token).WaitAsync(token);
                if (progress == null && await Task.WhenAny(pending, delay) == delay && !pending.IsCompleted &&
                    !token.IsCancellationRequested && Application.Instance?.MainForm != null)
                {
                    progress = new QrSearchDialog(manual);
                    progress.SetPage(i + 1, pages.Count);
                    dialog = progress.ShowModalAsync();
                }
                var (codes, details) = await pending;
                token.ThrowIfCancellationRequested();
                foreach (var detail in details) report?.Invoke(prefix + detail);
                report?.Invoke(prefix + (codes.Length == 0 ? "QR не найден" : $"QR прочитан, значений: {codes.Length}"));
                if (settings.FirstQrOnly && codes.Length > 0)
                {
                    report?.Invoke("Поиск остановлен после первого QR-кода");
                    return [codes[0]];
                }
                values.UnionWith(codes);
            }
            if (first + last < pages.Count)
                report?.Invoke($"QR: достигнут лимит страниц ({first + last} из {pages.Count})");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (manual.IsCancellationRequested)
            {
                report?.Invoke("Поиск QR пропущен пользователем");
                return [];
            }
            report?.Invoke($"QR: достигнут лимит времени ({settings.QrSeconds} сек.)");
        }
        finally
        {
            if (progress != null)
            {
                progress.Finish();
                if (dialog != null) await dialog;
                progress.Dispose();
            }
        }
        return values.ToArray();
    }

    private static async Task<(string[] Codes, List<string> Details)> ReadPageAsync(
        ProcessedImage page, bool firstOnly, CancellationToken token)
    {
        // Own a reference independently of the save operation, even when the dialog is cancelled.
        using var snapshot = page.Clone();
        await Decoder.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var details = new List<string>();
                using var rendered = snapshot.Render();
                token.ThrowIfCancellationRequested();
                var codes = BarcodeDetector.ReadNamingQrCodes(rendered, details.Add, token, firstOnly).ToArray();
                var transforms = snapshot.TransformState.Transforms;
                // Undo only the final rotation. Never bypass redactions or crops.
                if (codes.Length == 0 && transforms.LastOrDefault() is RotationTransform)
                {
                    token.ThrowIfCancellationRequested();
                    details.Add("QR: повторный поиск до поворота");
                    using var before = snapshot.WithTransformState(new TransformState(transforms.RemoveAt(transforms.Count - 1)));
                    using var original = before.Render();
                    token.ThrowIfCancellationRequested();
                    codes = BarcodeDetector.ReadNamingQrCodes(original, details.Add, token, firstOnly).ToArray();
                }
                details.Add($"QR: время обработки страницы {timer.ElapsedMilliseconds} мс");
                return (codes, details);
            }, token).ConfigureAwait(false);
        }
        finally
        {
            Decoder.Release();
        }
    }
}
