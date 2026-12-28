using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using InsightTokenWatcher.Core;

namespace InsightTokenWatcher;

/// <summary>Tray icon: a light tile with the average free percentage in dark digits – readable at
/// 16 px on a dark and on a light taskbar. A dot in the corner signals tight (amber) or blocked
/// (red) accounts; without data the tile is grey.</summary>
internal static class IconFactory
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Bitmap Render(int? free, TrayDot dot, int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        var tile = new RectangleF(0, 0, size, size);
        Gfx.FillRound(g, free is null ? Theme.GreyFill : Theme.LightFill, tile, size * 0.25f);

        var text = free?.ToString() ?? "–";
        // the dot takes the upper right corner: the digits move down and get a little smaller
        var share = (text.Length >= 3 ? 0.50f : 0.70f) - (dot == TrayDot.None ? 0 : 0.06f);
        using var family = new FontFamily("Segoe UI");
        using var ink = new SolidBrush(Theme.Ink);
        // centre the drawn digits, not the font's line box
        using var path = new GraphicsPath();
        path.AddString(text, family, (int)FontStyle.Bold, size * share, PointF.Empty, StringFormat.GenericTypographic);
        var box = path.GetBounds();
        var scale = Math.Min(1f, size * 0.90f / Math.Max(1f, box.Width));
        using var m = new Matrix();
        m.Translate(size / 2f, size / 2f + (dot == TrayDot.None ? 0 : size * 0.12f));
        m.Scale(scale, 1);
        m.Translate(-box.X - box.Width / 2f, -box.Y - box.Height / 2f);
        path.Transform(m);
        g.FillPath(ink, path);

        if (dot == TrayDot.None) return bmp;
        var d = Math.Max(5f, size * 0.30f);
        var r = new RectangleF(size - d, 0, d, d);
        using var edge = new SolidBrush(Theme.Ink);
        g.FillEllipse(edge, RectangleF.Inflate(r, size * 0.04f, size * 0.04f));
        using var fill = new SolidBrush(dot == TrayDot.Blocked ? Theme.SignalBad : Theme.SignalWarn);
        g.FillEllipse(fill, r);
        return bmp;
    }

    /// <summary>Creates an icon; call <see cref="Destroy"/> on the handle once it has been replaced.</summary>
    public static Icon Create(int? free, TrayDot dot, int size, out IntPtr handle)
    {
        using var bmp = Render(free, dot, size);
        handle = bmp.GetHicon();
        return Icon.FromHandle(handle);
    }

    public static void Destroy(IntPtr handle)
    {
        if (handle != IntPtr.Zero) DestroyIcon(handle);
    }
}
