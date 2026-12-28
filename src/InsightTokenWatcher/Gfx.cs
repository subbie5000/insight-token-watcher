using System.Drawing.Drawing2D;

namespace InsightTokenWatcher;

internal static class Gfx
{
    private static int S(float v) => Theme.S(v);

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        var d = Math.Max(1f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void FillRound(Graphics g, Color c, RectangleF r, float radius)
    {
        using var path = Round(r, radius);
        using var b = new SolidBrush(c);
        g.FillPath(b, path);
    }

    public static void FillRound(Graphics g, (Color top, Color bottom) c, RectangleF r, float radius)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        using var path = Round(r, radius);
        // one pixel larger than the shape: a gradient wraps around exactly at its edge
        using var b = new LinearGradientBrush(RectangleF.Inflate(r, 1, 1), c.top, c.bottom, LinearGradientMode.Vertical);
        g.FillPath(b, path);
    }

    public static void DrawRound(Graphics g, Color c, RectangleF r, float radius, float width = 1f)
    {
        using var path = Round(r, radius);
        using var pen = new Pen(c, width);
        g.DrawPath(pen, path);
    }

    /// <summary>The window pane: dark, a little lighter at the top like glass catching light.</summary>
    public static void Pane(Graphics g, Size sz)
    {
        using (var bg = new SolidBrush(Theme.Bg)) g.FillRectangle(bg, 0, 0, sz.Width, sz.Height);
        var h = S(120);
        using (var light = new LinearGradientBrush(new Rectangle(0, -1, sz.Width, h + 3), Color.FromArgb(24, 255, 255, 255),
                   Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical))
            g.FillRectangle(light, 0, 0, sz.Width, h);
        using var rim = new Pen(Color.FromArgb(70, 255, 255, 255));
        g.DrawLine(rim, S(9), 0.5f, sz.Width - S(9), 0.5f);
    }

    /// <summary>A surface set into or onto the pane: veil, outline and a lit upper edge.</summary>
    public static void Surface(Graphics g, Color veil, RectangleF r, float radius)
    {
        FillRound(g, veil, r, radius);
        DrawRound(g, Theme.Rim, RectangleF.Inflate(r, -0.5f, -0.5f), radius);
        using var edge = new Pen(Theme.Edge);
        g.DrawLine(edge, r.X + radius, r.Y + 0.5f, r.Right - radius, r.Y + 0.5f);
    }

    public enum Press { Normal, Hover, Down, Disabled }

    /// <summary>Glass button face. <paramref name="light"/>: the main action, dark text on a light face.</summary>
    public static void Button(Graphics g, RectangleF r, Press state, bool light = false, bool lime = false)
    {
        var radius = S(9);
        if (lime || light && state != Press.Disabled)
        {
            var (top, bottom) = lime ? Theme.LimeFill : Theme.LightFill;
            FillRound(g, state == Press.Down ? (bottom, bottom) : state == Press.Hover ? (top, top) : (top, bottom), r, radius);
            return;
        }
        if (state == Press.Down)
        {
            FillRound(g, Color.FromArgb(56, 0, 0, 0), r, radius);
            DrawRound(g, Theme.Rim, RectangleF.Inflate(r, -0.5f, -0.5f), radius);
            return;
        }
        var (a, b) = state switch { Press.Hover => (58, 34), Press.Disabled => (14, 8), _ => (32, 14) };
        FillRound(g, (Color.FromArgb(a, 255, 255, 255), Color.FromArgb(b, 255, 255, 255)), r, radius);
        DrawRound(g, Theme.Edge, RectangleF.Inflate(r, -0.5f, -0.5f), radius);
        using var lit = new Pen(Color.FromArgb(state == Press.Disabled ? 14 : 50, 255, 255, 255));
        g.DrawLine(lit, r.X + radius, r.Y + 0.5f, r.Right - radius, r.Y + 0.5f);
    }

    /// <summary>Rounded bar in a groove; the fill never gets shorter than it is high, so 2 % stays visible.</summary>
    public static void Bar(Graphics g, RectangleF r, double fraction, (Color, Color) fill)
    {
        var radius = r.Height / 2f;
        FillRound(g, Theme.Groove, r, radius);
        var f = (float)Math.Clamp(fraction, 0, 1);
        if (f > 0) FillRound(g, fill, r with { Width = Math.Max(r.Height, r.Width * f) }, radius);
    }

    /// <summary>Diagonal stripes in a rounded shape: a gap in the timeline, a running measurement.</summary>
    public static void Stripes(Graphics g, RectangleF r, float radius, Color stripe, float width, float step)
    {
        if (r.Width < 1) return;
        using var path = Round(r, radius);
        FillRound(g, Theme.Groove, r, radius);
        var state = g.Save();
        g.SetClip(path, CombineMode.Intersect);
        using (var pen = new Pen(stripe, width))
            for (var x = r.X - r.Height; x < r.Right + r.Height; x += step)
                g.DrawLine(pen, x, r.Bottom + 1, x + r.Height + 1, r.Y - 1);
        g.Restore(state);
        DrawRound(g, stripe, RectangleF.Inflate(r, -0.5f, -0.5f), radius);
    }

    public const TextFormatFlags TextBase =
        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter |
        TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.NoPrefix;

    /// <summary>One line, vertically centred in <paramref name="r"/>.</summary>
    public static void Text(Graphics g, string s, Font f, Rectangle r, Color c, TextFormatFlags extra = 0) =>
        TextRenderer.DrawText(g, s, f, r, c, TextBase | extra);

    public static int Measure(Graphics g, string s, Font f) =>
        TextRenderer.MeasureText(g, s, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
}
