using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace InsightTokenWatcher.Linux;

/// <summary>Same palette as the Windows app (Theme.cs) and the drawing helpers built on it.</summary>
internal static class Ui
{
    public static readonly Color Bg = Color.FromRgb(17, 19, 23);
    public static readonly Color InkColor = Color.FromRgb(16, 18, 22);

    private static IBrush B(byte r, byte g, byte b) => new SolidColorBrush(Color.FromRgb(r, g, b)).ToImmutable();
    private static IBrush Veil(byte a, byte grey = 255) => new SolidColorBrush(Color.FromArgb(a, grey, grey, grey)).ToImmutable();
    private static IBrush Fill(Color top, Color bottom) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(top, 0), new GradientStop(bottom, 1) }
    }.ToImmutable();
    private static IBrush WhiteFill(byte top, byte bottom) => Fill(Color.FromArgb(top, 255, 255, 255), Color.FromArgb(bottom, 255, 255, 255));

    // surfaces
    public static readonly IBrush PanelVeil = Veil(17), HoverVeil = Veil(20), OpenVeil = Veil(13), Edge = Veil(30), Rim = Veil(15);
    public static readonly IBrush Groove = Veil(180, 0);

    // text
    public static readonly IBrush Text = B(246, 247, 248), Muted = B(211, 216, 222), Greyed = B(176, 183, 192), OkText = B(196, 240, 74),
        Warn = B(255, 197, 101), Bad = B(255, 189, 183), Ink = new SolidColorBrush(InkColor).ToImmutable();

    // fills
    public static readonly IBrush BarFill = Fill(Colors.White, Color.FromRgb(188, 197, 205)),
        WarnFill = Fill(Color.FromRgb(255, 218, 148), Color.FromRgb(242, 163, 43)),
        GreyFill = Fill(Color.FromRgb(150, 158, 167), Color.FromRgb(128, 136, 146)),
        LimeFill = Fill(Color.FromRgb(211, 247, 107), Color.FromRgb(168, 225, 12)),
        LightFill = Fill(Colors.White, Color.FromRgb(221, 226, 230));
    public static readonly IBrush SignalWarn = B(242, 163, 43), Measuring = Veil(150);
    private static readonly IBrush ButtonNormal = WhiteFill(32, 14), ButtonHover = WhiteFill(58, 34), ButtonDown = Veil(56, 0);

    // ---- fonts: the desktop's own family; sizes as on Windows (its glyphs run a little wider) ----
    public const double FBig = 34, FBody = 13, FSmall = 12, FTiny = 11.5;

    public static TextLayout Layout(string text, double size, IBrush brush, bool strong = false, double maxWidth = double.PositiveInfinity) =>
        new(text, new Typeface(FontFamily.Default, FontStyle.Normal, strong ? FontWeight.SemiBold : FontWeight.Normal), size, brush,
            textTrimming: TextTrimming.CharacterEllipsis, maxWidth: maxWidth, maxLines: 1);

    public enum Align { Left, Center, Right }

    /// <summary>One line, vertically centred in <paramref name="r"/>. Returns its width.</summary>
    public static double Line(DrawingContext g, string text, double size, Rect r, IBrush brush, bool strong = false, Align align = Align.Left)
    {
        if (text.Length == 0 || r.Width <= 0) return 0;
        using var tl = Layout(text, size, brush, strong, r.Width);
        var x = align switch { Align.Right => r.Right - tl.Width, Align.Center => r.X + (r.Width - tl.Width) / 2, _ => r.X };
        tl.Draw(g, new Point(x, r.Y + (r.Height - tl.Height) / 2));
        return tl.Width;
    }

    public static double Measure(string text, double size, bool strong = false)
    {
        using var tl = Layout(text, size, Text, strong);
        return tl.Width;
    }

    // ---- shapes ----
    public static void Round(DrawingContext g, IBrush brush, Rect r, double radius)
    {
        if (r.Width > 0 && r.Height > 0) g.DrawRectangle(brush, null, r, radius, radius);
    }

    public static void Surface(DrawingContext g, IBrush veil, Rect r, double radius)
    {
        Round(g, veil, r, radius);
        g.DrawRectangle(null, new Pen(Rim, 1), r.Deflate(0.5), radius, radius);
        g.DrawLine(new Pen(Edge, 1), new Point(r.X + radius, r.Y + 0.5), new Point(r.Right - radius, r.Y + 0.5));
    }

    public static void Button(DrawingContext g, Rect r, bool hover, bool down, bool light = false, bool lime = false)
    {
        if (light || lime)
        {
            Round(g, lime ? LimeFill : LightFill, r, 9);
            if (hover) Round(g, down ? Edge : Veil(60), r, 9);
            return;
        }
        Round(g, down ? ButtonDown : hover ? ButtonHover : ButtonNormal, r, 9);
        g.DrawRectangle(null, new Pen(Edge, 1), r.Deflate(0.5), 9, 9);
    }

    /// <summary>Rounded bar in a groove; the fill never gets shorter than it is high, so 2 % stays visible.</summary>
    public static void Bar(DrawingContext g, Rect r, double fraction, IBrush fill)
    {
        Round(g, Groove, r, r.Height / 2);
        var f = Math.Clamp(fraction, 0, 1);
        if (f > 0) Round(g, fill, r.WithWidth(Math.Max(r.Height, r.Width * f)), r.Height / 2);
    }

    /// <summary>Diagonal stripes in a rounded shape: a gap in the timeline, a running measurement.</summary>
    public static void Stripes(DrawingContext g, Rect r, IBrush brush, double width, double step)
    {
        if (r.Width < 1) return;
        Round(g, Groove, r, r.Height / 2);
        var pen = new Pen(brush, width);
        using (g.PushClip(new RoundedRect(r, r.Height / 2)))
            for (var x = r.X - r.Height; x < r.Right + r.Height; x += step)
                g.DrawLine(pen, new Point(x, r.Bottom + 1), new Point(x + r.Height + 1, r.Y - 1));
        g.DrawRectangle(null, new Pen(brush, 1), r.Deflate(0.5), r.Height / 2, r.Height / 2);
    }
}
