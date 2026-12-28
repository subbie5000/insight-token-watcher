using System.Drawing.Text;

namespace InsightTokenWatcher;

/// <summary>Palette, sizes and fonts – the same on glass and on the opaque fallback.</summary>
internal static class Theme
{
    // ---- surfaces, dark to light (translucent on glass, see GlassLook) ----
    public static readonly Color Bg = Color.FromArgb(17, 19, 23);         // the pane
    public static readonly Color Panel = Color.FromArgb(32, 35, 40);      // group panel on it
    public static readonly Color Raised = Color.FromArgb(56, 60, 66);     // button, selected or opened row
    public static readonly Color Field = Color.FromArgb(11, 12, 14);      // text field, set into its panel
    public static readonly Color Border = Color.FromArgb(62, 66, 74);

    // white and black veils the surfaces are built from
    public static readonly Color PanelVeil = Color.FromArgb(17, 255, 255, 255);
    public static readonly Color HoverVeil = Color.FromArgb(20, 255, 255, 255);
    public static readonly Color OpenVeil = Color.FromArgb(13, 255, 255, 255);
    public static readonly Color SelectVeil = Color.FromArgb(34, 255, 255, 255);
    public static readonly Color Edge = Color.FromArgb(30, 255, 255, 255);   // light catching an upper edge
    public static readonly Color Rim = Color.FromArgb(15, 255, 255, 255);    // outline of a surface
    public static readonly Color Groove = Color.FromArgb(180, 0, 0, 0);      // bar track, switched-off toggle

    // ---- text ----
    public static readonly Color Text = Color.FromArgb(246, 247, 248);
    public static readonly Color Muted = Color.FromArgb(211, 216, 222);
    public static readonly Color Greyed = Color.FromArgb(176, 183, 192);     // account that cannot be measured
    public static readonly Color OkText = Color.FromArgb(196, 240, 74);
    public static readonly Color Warn = Color.FromArgb(255, 197, 101);
    public static readonly Color Bad = Color.FromArgb(255, 189, 183);
    public static readonly Color Ink = Color.Black;                          // text on light elements (opaque on glass, see GlassLook)

    // ---- fills (top, bottom) ----
    public static readonly (Color, Color) BarFill = (Color.White, Color.FromArgb(188, 197, 205));
    public static readonly (Color, Color) WarnFill = (Color.FromArgb(255, 218, 148), Color.FromArgb(242, 163, 43));
    public static readonly (Color, Color) GreyFill = (Color.FromArgb(150, 158, 167), Color.FromArgb(128, 136, 146));
    public static readonly (Color, Color) LimeFill = (Color.FromArgb(211, 247, 107), Color.FromArgb(168, 225, 12));
    public static readonly (Color, Color) LightFill = (Color.White, Color.FromArgb(221, 226, 230));
    public static readonly Color SignalWarn = Color.FromArgb(242, 163, 43);
    public static readonly Color SignalBad = Color.FromArgb(240, 82, 72);

    // ---- DPI ----
    private static float? _dpiScale;

    /// <summary>System DPI factor (96 dpi = 1.0). Can be forced for offscreen rendering.</summary>
    public static float DpiScale
    {
        get
        {
            if (_dpiScale is null)
            {
                using var g = Graphics.FromHwnd(IntPtr.Zero);
                _dpiScale = Math.Max(1f, g.DpiX / 96f);
            }
            return _dpiScale.Value;
        }
    }

    public static void ForceScale(float scale) => _dpiScale = scale;

    public static int S(float logicalPx) => (int)Math.Round(logicalPx * DpiScale);

    // ---- fonts (pixel units, scaled manually → identical on every DPI) ----
    private static readonly Dictionary<string, Font> Fonts = new();

    private static HashSet<string>? _families;
    private static bool Has(string family)
    {
        if (_families is null)
        {
            using var fc = new InstalledFontCollection();
            _families = fc.Families.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        return _families.Contains(family);
    }

    private static Font Px(float logicalPx, string family)
    {
        var key = $"{logicalPx}|{family}|{DpiScale}";
        if (!Fonts.TryGetValue(key, out var f))
            Fonts[key] = f = new Font(family, logicalPx * DpiScale, FontStyle.Regular, GraphicsUnit.Pixel);
        return f;
    }

    private const string Regular = "Segoe UI", Semibold = "Segoe UI Semibold";

    // the display cut has tighter letters at large sizes (Windows 11 only)
    private static string Display => Has("Segoe UI Variable Display Semib") ? "Segoe UI Variable Display Semib" : Semibold;

    public static Font FBig => Px(38, Display);
    public static Font FHeading => Px(21, Display);
    public static Font FTitle => Px(18, Display);
    public static Font FStrong => Px(13.5f, Semibold);
    public static Font FBody => Px(13.5f, Regular);
    public static Font FSmall => Px(12.5f, Regular);
    public static Font FTiny => Px(12, Regular);

    // ---- icons: "Segoe Fluent Icons" (Windows 11) or "Segoe MDL2 Assets" (Windows 10) ----
    private static string? IconFamily => Has("Segoe Fluent Icons") ? "Segoe Fluent Icons" : Has("Segoe MDL2 Assets") ? "Segoe MDL2 Assets" : null;

    public static Font FIcon => Px(15, IconFamily ?? Regular);
    public static Font FIconSmall => Px(11, IconFamily ?? Regular);

    /// <summary>The glyph, or a letter on systems without an icon font.</summary>
    public static string Icon(string glyph, string fallback) => IconFamily is null ? fallback : glyph;

    public const string GlyphRefresh = "\uE72C", GlyphSettings = "\uE713", GlyphPin = "\uE718", GlyphPinned = "\uE840",
        GlyphClose = "\uE711", GlyphDown = "\uE70D", GlyphCheck = "\uE73E";
}
