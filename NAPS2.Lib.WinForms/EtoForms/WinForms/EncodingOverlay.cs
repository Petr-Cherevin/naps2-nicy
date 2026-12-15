using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using NAPS2.EtoForms.Widgets;

namespace NAPS2.EtoForms.WinForms;

internal sealed class EncodingOverlay(ListView view) : IDisposable
{
    private sealed record Hit(Rectangle Bounds, EncodingBadge Badge);
    private readonly ConditionalWeakTable<ListViewItem, Hit> _hits = new();
    private readonly Dictionary<(bool Jpeg, bool Saved), Bitmap> _icons = new();
    private readonly ToolTip _tip = new() { AutoPopDelay = 15000, ShowAlways = true };
    private Hit? _active;

    public void Draw(Graphics graphics, ListViewItem item, EncodingBadge? badge, Rectangle bounds)
    {
        if (badge == null)
        {
            _hits.Remove(item);
            return;
        }
        var key = (badge.Info.Jpeg, badge.Saved);
        if (!_icons.TryGetValue(key, out var icon))
            _icons[key] = icon = CreateIcon(key.Jpeg, key.Saved);
        graphics.DrawImage(icon, bounds);
        // Keep the hit rectangle relative to its item across scrolling and reordering.
        bounds.Offset(-item.Bounds.X, -item.Bounds.Y);
        _hits.AddOrUpdate(item, new Hit(bounds, badge));
    }

    public void Hover(Point point)
    {
        var item = view.GetItemAt(point.X, point.Y);
        if (item != null && _hits.TryGetValue(item, out var hit) &&
            hit.Bounds.Contains(point.X - item.Bounds.X, point.Y - item.Bounds.Y))
        {
            if (_active == hit) return;
            _active = hit;
            _tip.SetToolTip(view, hit.Badge.Tooltip());
        }
        else Clear();
    }

    public void Clear()
    {
        if (_active == null) return;
        _active = null;
        _tip.SetToolTip(view, null);
    }

    private static Bitmap CreateIcon(bool jpeg, bool saved)
    {
        var bitmap = new Bitmap(96, 96);
        using (var g = Graphics.FromImage(bitmap)) DrawGlyph(g, jpeg);
        if (saved) return bitmap;
        using (bitmap) return Fade(bitmap);
    }

    private static void DrawGlyph(Graphics g, bool jpeg)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Point[] page = [new(12, 5), new(60, 5), new(84, 29), new(84, 91), new(12, 91)];
        using var fill = new SolidBrush(jpeg ? Color.FromArgb(242, 125, 12) : Color.FromArgb(31, 159, 227));
        using var border = new Pen(jpeg ? Color.FromArgb(171, 75, 4) : Color.FromArgb(0, 98, 171), 4);
        g.FillPolygon(fill, page);
        g.DrawPolygon(border, page);
        g.FillPolygon(Brushes.White, new Point[] { new(59, 9), new(59, 30), new(80, 30) });
        using var pen = new Pen(Color.White, 9) { StartCap = LineCap.Round };
        g.DrawArc(pen, 26, 34, 43, 43, 18, 286);
        g.FillPolygon(Brushes.White, new Point[] { new(71, 27), new(70, 53), new(46, 44) });
    }

    private static Bitmap Fade(Bitmap bitmap)
    {
        // Apply opacity to the complete glyph so that the white arrow stays legible.
        var faded = new Bitmap(96, 96);
        using var output = Graphics.FromImage(faded);
        using var attrs = new ImageAttributes();
        attrs.SetColorMatrix(new ColorMatrix { Matrix33 = 0.48f });
        output.DrawImage(bitmap, new Rectangle(0, 0, 96, 96), 0, 0, 96, 96, GraphicsUnit.Pixel, attrs);
        return faded;
    }

    public void Dispose()
    {
        foreach (var icon in _icons.Values) icon.Dispose();
        _tip.Dispose();
    }
}
