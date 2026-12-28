using Avalonia.Controls;
using Avalonia.Media.Imaging;
using InsightTokenWatcher.Core;
using SkiaSharp;

namespace InsightTokenWatcher.Linux;

/// <summary>Tray and app icon, drawn with Skia (no icon files needed). The tray icon is the one of
/// the Windows app: a light tile with the average free percentage, an amber or red dot for tight
/// or blocked accounts, a grey tile without data. The launcher/window icon is the brand ring.</summary>
internal static class IconFactory
{
    public static WindowIcon WindowIcon(int size = 128) =>
        new(ToStream(size, canvas => DrawBrand(canvas, size)));

    public static WindowIcon TrayIcon(int? free, TrayDot dot) => new(TrayIconPng(free, dot));

    /// <summary>The PNG the tray receives (also inspected by the render harness).</summary>
    internal static MemoryStream TrayIconPng(int? free, TrayDot dot, int size = 32) =>
        ToStream(size, canvas => DrawTray(canvas, size, free, dot));

    /// <summary>Launcher/menu icon: the brand ring (lime arc), never a live percentage.</summary>
    internal static SKBitmap AppIconPng(int size)
    {
        var bmp = new SKBitmap(size, size);
        using var c = new SKCanvas(bmp);
        c.Clear(SKColors.Transparent);
        DrawBrand(c, size);
        return bmp;
    }

    /// <summary>Renders a drawing laid out for <paramref name="size"/> px into a 256 px PNG. The
    /// canvas is scaled: before, a 32 px tray icon sat in the top-left corner of a transparent
    /// 256 px bitmap, so the tray showed it at an eighth of its size.</summary>
    private static MemoryStream ToStream(int size, Action<SKCanvas> draw)
    {
        const int px = 256;
        using var bmp = new SKBitmap(px, px);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(px / (float)size);
        draw(canvas);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        var ms = new MemoryStream();
        data.SaveTo(ms);
        ms.Position = 0;
        return ms;
    }

    private static void DrawTray(SKCanvas c, float s, int? free, TrayDot dot)
    {
        using var tile = new SKPaint
        {
            IsAntialias = true,
            Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, s),
                free is null
                    ? new[] { new SKColor(150, 158, 167), new SKColor(128, 136, 146) }
                    : new[] { SKColors.White, new SKColor(221, 226, 230) },
                SKShaderTileMode.Clamp)
        };
        c.DrawRoundRect(0, 0, s, s, s * 0.25f, s * 0.25f, tile);

        // the dot takes the upper right corner: the digits move down and get a little smaller
        var text = free?.ToString() ?? "–";
        using var paint = new SKPaint
        {
            IsAntialias = true, Color = SKColors.Black, Typeface = SKTypeface.FromFamilyName("DejaVu Sans", SKFontStyle.Bold),
            TextSize = s * ((text.Length >= 3 ? 0.46f : 0.64f) - (dot == TrayDot.None ? 0 : 0.06f))
        };
        var box = new SKRect();
        paint.MeasureText(text, ref box);
        c.Save();
        c.Translate(s / 2, s / 2 + (dot == TrayDot.None ? 0 : s * 0.12f));
        c.Scale(Math.Min(1f, s * 0.90f / Math.Max(1f, box.Width)), 1);
        c.DrawText(text, -box.MidX, -box.MidY, paint);
        c.Restore();

        if (dot == TrayDot.None) return;
        var r = Math.Max(5f, s * 0.30f) / 2;
        using var edge = new SKPaint { IsAntialias = true, Color = SKColors.Black };
        var rim = s * 0.04f;
        c.DrawCircle(s - r - rim, r + rim, r + rim, edge);
        using var fill = new SKPaint { IsAntialias = true, Color = dot == TrayDot.Blocked ? new SKColor(240, 82, 72) : new SKColor(242, 163, 43) };
        c.DrawCircle(s - r - rim, r + rim, r, fill);
    }

    /// <summary>Brand mark (launcher/window icon): dark disc, grey track, lime 250° arc – the
    /// ring of the app icon, readable on light and dark launchers.</summary>
    private static void DrawBrand(SKCanvas c, int size)
    {
        var s = (float)size;
        using (var bg = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = new SKColor(20, 22, 27, 235) })
            c.DrawCircle(s / 2f, s / 2f, s * 0.5f, bg);
        using (var track = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = s * 0.15f, Color = new SKColor(70, 76, 88) })
            c.DrawCircle(s / 2f, s / 2f, s * 0.42f, track);
        using var arc = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = s * 0.15f,
            Color = new SKColor(168, 225, 12), StrokeCap = SKStrokeCap.Round
        };
        using var path = new SKPath();
        path.AddArc(new SKRect(s * 0.08f, s * 0.08f, s * 0.92f, s * 0.92f), -90, 250);
        c.DrawPath(path, arc);
    }

    private static readonly Dictionary<(Glyph, uint), Bitmap> Glyphs = new();

    /// <summary>A header glyph as a bitmap: rasterised once per colour, not per frame.</summary>
    public static Bitmap GlyphBitmap(Glyph glyph, Avalonia.Media.Color color)
    {
        if (Glyphs.TryGetValue((glyph, color.ToUInt32()), out var bmp)) return bmp;
        using var png = ToStream(32, c => DrawGlyph(c, 0, 0, 32, glyph, new SKColor(color.R, color.G, color.B, color.A)));
        return Glyphs[(glyph, color.ToUInt32())] = new Bitmap(png);
    }

    /// <summary>Header button glyphs, drawn as vectors (no icon font on Linux). They end up at
    /// about 19 px, so the shapes are simple and the strokes strong: thin, detached strokes
    /// read as "sun" instead of gear and "A" instead of pin at that size.</summary>
    public static void DrawGlyph(SKCanvas c, float x, float y, float size, Glyph glyph, SKColor color)
    {
        var sw = Math.Max(1.6f, size * 0.10f);
        using var stroke = new SKPaint
        {
            IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = sw, Color = color,
            StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round
        };
        using var fill = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = color };
        float X(float f) => x + size * f;
        float Y(float f) => y + size * f;

        switch (glyph)
        {
            case Glyph.Refresh:
            {
                // open circle with a solid arrowhead at its end
                var r = new SKRect(X(0.16f), Y(0.16f), X(0.84f), Y(0.84f));
                using var arc = new SKPath();
                arc.AddArc(r, -20, 285);
                using var ringStroke = stroke.Clone();
                ringStroke.StrokeWidth = sw * 1.2f; // a thin circle goes grainy at 19 px
                c.DrawPath(arc, ringStroke);
                // arc ends at -20° + 285° = 265° (just left of 12 o'clock), moving right
                var a = 265f * MathF.PI / 180f;
                var ex = X(0.5f) + size * 0.34f * MathF.Cos(a);
                var ey = Y(0.5f) + size * 0.34f * MathF.Sin(a);
                using var head = new SKPath();
                head.MoveTo(ex + size * 0.20f, ey + size * 0.02f);
                head.LineTo(ex - size * 0.04f, ey - size * 0.17f);
                head.LineTo(ex - size * 0.04f, ey + size * 0.19f);
                head.Close();
                c.DrawPath(head, fill);
                break;
            }
            case Glyph.Settings:
            {
                // gear: ring with six teeth that sit ON the ring, hole in the middle (eight
                // teeth crumble at this size)
                var cx = X(0.5f);
                var cy = Y(0.5f);
                using var tooth = new SKPaint
                {
                    IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = size * 0.18f, Color = color,
                    StrokeCap = SKStrokeCap.Butt
                };
                for (var i = 0; i < 6; i++)
                {
                    var a = i * MathF.PI / 3 + MathF.PI / 6;
                    c.DrawLine(cx + size * 0.27f * MathF.Cos(a), cy + size * 0.27f * MathF.Sin(a),
                        cx + size * 0.44f * MathF.Cos(a), cy + size * 0.44f * MathF.Sin(a), tooth);
                }
                using var ring = new SKPaint
                {
                    IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = size * 0.13f, Color = color
                };
                c.DrawCircle(cx, cy, size * 0.25f, ring);
                break;
            }
            case Glyph.Pin:
            case Glyph.Pinned:
            {
                // pushpin seen from the side: cap, body widening to a plate, needle
                using var body = new SKPath();
                body.MoveTo(X(0.36f), Y(0.14f));
                body.LineTo(X(0.64f), Y(0.14f));
                body.LineTo(X(0.60f), Y(0.44f));
                body.LineTo(X(0.76f), Y(0.60f));
                body.LineTo(X(0.24f), Y(0.60f));
                body.LineTo(X(0.40f), Y(0.44f));
                body.Close();
                if (glyph == Glyph.Pinned) c.DrawPath(body, fill);
                c.DrawPath(body, stroke);
                c.DrawLine(X(0.5f), Y(0.62f), X(0.5f), Y(0.90f), stroke);
                break;
            }
        }
    }

    public enum Glyph { Refresh, Settings, Pin, Pinned }
}
