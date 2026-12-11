using System.Runtime.InteropServices;
using System.Text;
using NAPS2.EtoForms;
using NAPS2.EtoForms.WinForms;
using NAPS2.EtoForms.Layout;
using NAPS2.EtoForms.Notifications;

internal static class Program
{
    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint threadId, WindowCallback callback, IntPtr parameter);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr GetDlgItem(IntPtr dialog, int item);
    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [STAThread]
    private static void Main()
    {
        EtoPlatform.Current = new WinFormsEtoPlatform();
        EtoPlatform.Current.ColorScheme.Config = NAPS2.Config.Naps2Config.Stub();
        using var application = EtoPlatform.Current.CreateApplication();
        foreach (var key in new[] { "profile_simplex", "profile_duplex", "save_original_pdf", "naming_on", "naming_off" })
        {
            foreach (var scale in new[] { 1, 2 })
            {
                using var icon = EtoPlatform.Current.IconProvider.GetIcon(key, IconScenario.SmallToolbar, scale);
                if (icon == null || icon.Width != 16 * scale || icon.Height != 16 * scale)
                    throw new InvalidOperationException($"Missing profile icon: {key} at {scale}x");
            }
        }
        CheckPdfNotifications();
        var helper = new EtoDialogHelper(null!, null!, null!);
        string initialFolder = Path.GetFullPath(AppContext.BaseDirectory);
        foreach (bool accept in new[] { false, true })
        {
            bool opened = false;
            using var timer = new System.Windows.Forms.Timer { Interval = 300 };
            timer.Tick += (_, _) => EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
            {
                var name = new StringBuilder(64);
                GetClassName(window, name, name.Capacity);
                if (name.ToString() != "#32770" || !IsWindowVisible(window)) return true;
                var button = GetDlgItem(window, accept ? 1 : 2);
                if (button == IntPtr.Zero) return true;
                opened = true;
                PostMessage(button, 0x00F5 /* BM_CLICK */, IntPtr.Zero, IntPtr.Zero);
                return false;
            }, IntPtr.Zero);
            timer.Start();
            bool result = helper.ChoosePdfFolder(initialFolder, out var selected);
            timer.Stop();
            if (!opened || result != accept ||
                (accept ? !string.Equals(Path.TrimEndingDirectorySeparator(selected!),
                    Path.TrimEndingDirectorySeparator(initialFolder), StringComparison.OrdinalIgnoreCase) : selected != null))
                throw new InvalidOperationException($"Unexpected folder picker result: {result}, {selected}");
            Console.WriteLine(accept ? "Folder selection confirmed" : "Folder selection cancelled");
        }
    }

    private static void CheckPdfNotifications()
    {
        var config = NAPS2.Config.Naps2Config.Stub();
        var manager = new NotificationManager(EtoPlatform.Current.ColorScheme, config);
        var notify = new Notify(manager, new NAPS2.Images.UiImageList());
        var previousCulture = System.Globalization.CultureInfo.CurrentUICulture;
        System.Globalization.CultureInfo.CurrentUICulture = new("ru");
        try
        {
            foreach (var count in new[] { 1, 3, 20 })
            {
                var files = Enumerable.Range(1, count).Select(i => Path.Combine(AppContext.BaseDirectory,
                    i == 1 && count == 20 ? new string('Д', 80) + "_17.pdf" : $"sample_{i}.pdf")).ToArray();
                notify.PdfSaved(files);
                var model = (SaveNotification)manager.Notifications.Single();
                using var view = model.CreateView();
                view.Manager = manager;
                using var window = new Eto.Forms.Form { ClientSize = new Eto.Drawing.Size(450, count == 3 ? 520 : 200) };
                var layout = new LayoutController();
                layout.Bind(window);
                layout.Content = view.CreateContent();
                window.Show();
                System.Windows.Forms.Application.DoEvents();
                var container = (System.Windows.Forms.Control)layout.Container.ControlObject;
                var labels = container.Controls.Cast<System.Windows.Forms.Control>().Where(c => c.Visible)
                    .Select(c => c.Text).ToArray();
                int shown = labels.Count(label => label.EndsWith(".pdf"));
                bool correctNames = count == 20
                    ? shown > 0 && shown < count && labels.Contains($"Ещё файлов: {count - shown}") &&
                      labels.Any(label => label.StartsWith("Д") && label.Contains('…') && label.EndsWith("_17.pdf"))
                    : files.All(file => labels.Contains(Path.GetFileName(file))) && shown == count;
                if (!correctNames || !labels.Contains("Открыть папку") ||
                    (count > 1 && !labels.Contains($"Сохранено PDF: {count}")))
                    throw new InvalidOperationException("Unexpected notification contents: " + string.Join(", ", labels));
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                while (manager.Notifications.Contains(model) && elapsed.Elapsed.TotalSeconds < 13)
                {
                    System.Windows.Forms.Application.DoEvents();
                    Thread.Sleep(20);
                }
                if (manager.Notifications.Contains(model) || elapsed.Elapsed.TotalSeconds < 9)
                    throw new InvalidOperationException("Incorrect PDF notification timeout: " + elapsed.Elapsed);
                window.Close();
            }
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = previousCulture;
        }
    }
}
