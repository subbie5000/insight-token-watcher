using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace InsightTokenWatcher;

/// <summary>
/// "Glass": a window as a translucent pane over the desktop. DWM blurs what lies behind it;
/// <see cref="GlassSurface"/> gives the dark surfaces an alpha below 1 so the blur shows
/// through, while text, bars and icons stay opaque.
///
/// The blur comes from the accent policy (SetWindowCompositionAttribute). It is undocumented,
/// but it is the only backdrop that works for a window that never gets activated: the
/// documented system backdrops (DWMWA_SYSTEMBACKDROP_TYPE, acrylic/mica) fall back to a solid
/// colour while the window is inactive – and a hover popup always is (measured on build 26200).
/// </summary>
internal static class Glass
{
    /// <summary>Switched on by the app (setting and <see cref="Supported"/>); read when a window gets its handle.</summary>
    public static bool Enabled { get; set; }

    private static double Linear(double v)
    {
        v /= 255;
        return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }

    internal static double Luminance(double r, double g, double b) => 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
    internal static double Luminance(Color c) => Luminance(c.R, c.G, c.B);

    internal static double Contrast(Color text, double under) => (Luminance(text) + 0.05) / (under + 0.05);

    /// <summary>The grey level (0..255) with the given relative luminance.</summary>
    internal static double ToLevel(double luminance) =>
        255 * (luminance <= 0.0031308 ? luminance * 12.92 : 1.055 * Math.Pow(luminance, 1 / 2.4) - 0.055);

    /// <summary>
    /// How bright the screen is in the given areas: the 95th percentile of the luminance, so a
    /// white window counts even if it only covers part of them. The pixels are read into memory
    /// for this one number and discarded. Null when the screen cannot be read (locked, secure
    /// desktop) or no area lies on a screen.
    /// </summary>
    public static double? ScreenLuminance(IEnumerable<Rectangle> areas)
    {
        var values = new List<double>();
        var screen = SystemInformation.VirtualScreen;
        try
        {
            foreach (var area in areas)
            {
                var r = Rectangle.Intersect(area, screen);
                if (r.Width < 2 || r.Height < 2) continue;
                using var bmp = new Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                using (var g = Graphics.FromImage(bmp))
                    g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                var data = bmp.LockBits(new Rectangle(Point.Empty, r.Size), System.Drawing.Imaging.ImageLockMode.ReadOnly,
                    System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                try
                {
                    var row = new int[r.Width];
                    var step = Math.Max(1, Math.Min(r.Width, r.Height) / 6);
                    for (var y = 0; y < r.Height; y += step)
                    {
                        Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, r.Width);
                        for (var x = 0; x < r.Width; x += step)
                            values.Add(Luminance((row[x] >> 16) & 0xFF, (row[x] >> 8) & 0xFF, row[x] & 0xFF));
                    }
                }
                finally
                {
                    bmp.UnlockBits(data);
                }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ArgumentException or ExternalException)
        {
            return null;
        }
        if (values.Count == 0) return null;
        values.Sort();
        return values[Math.Min(values.Count - 1, (int)(values.Count * 0.95))];
    }

    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy { public int AccentState, AccentFlags, GradientColor, AnimationId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionAttributeData { public int Attribute; public IntPtr Data; public int SizeOfData; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionAttributeData data);

    /// <summary>
    /// Windows 11 22H2 (build 22621) and later: older builds lag when a window with this blur is
    /// moved. Off when the user disabled transparency effects, in high-contrast mode and in
    /// remote sessions – there the popup keeps its opaque look.
    /// </summary>
    public static bool Supported => _supported ??= Detect();
    private static bool? _supported;

    private static bool Detect()
    {
        try
        {
            if (Environment.OSVersion.Version.Build < 22621) return false;
            if (SystemInformation.HighContrast || SystemInformation.TerminalServerSession) return false;
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("EnableTransparency") is int v && v != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    /// <summary>Requests the blurred backdrop for a window. True when both calls succeeded.</summary>
    public static bool Apply(IntPtr hwnd, out string log)
    {
        // the whole client area counts as frame: DWM then honours the alpha channel we paint
        var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        var extend = DwmExtendFrameIntoClientArea(hwnd, ref margins);

        var accent = new AccentPolicy
        {
            AccentState = ACCENT_ENABLE_ACRYLICBLURBEHIND,
            GradientColor = 0x01000000 // AABBGGRR: no tint of its own – ours comes from the surfaces
        };
        var size = Marshal.SizeOf<AccentPolicy>();
        var ptr = Marshal.AllocHGlobal(size);
        int ok;
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new CompositionAttributeData { Attribute = WCA_ACCENT_POLICY, Data = ptr, SizeOfData = size };
            ok = SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
        log = $"extend=0x{extend:X} accent={ok}";
        return extend == 0 && ok != 0;
    }
}

/// <summary>
/// How translucent one window is. The opacities follow the brightness behind it: over a dark
/// desktop the glass is clearly translucent, over a white window it closes up so far that the
/// weakest text keeps 4.6:1. One instance per window – overview and settings can sit over
/// different backgrounds.
/// </summary>
internal sealed class GlassLook
{
    /// <summary>The surfaces from dark to light with the text that has to stay legible on them.</summary>
    private static readonly (string name, Color color, float min, Color[] texts)[] Surfaces =
    {
        ("pane", Theme.Bg, 0.52f, new[] { Theme.Muted }),
        ("panel", Theme.Panel, 0.64f, new[] { Theme.Muted, Theme.Warn, Theme.Bad, Theme.Greyed }),
        ("raised", Theme.Raised, 0.70f, new[] { Theme.Text, Theme.Muted, Theme.Warn, Theme.Bad })
    };

    private readonly float[] _alpha = new float[Surfaces.Length];

    public GlassLook() => Adapt(1); // until measured: assume the worst case, a white window

    /// <summary>Relative luminance (0..1) the current opacities were computed for.</summary>
    public double Backdrop { get; private set; } = -1;

    /// <summary>
    /// Opacity per brightness (0..255) of a surface pixel. The surfaces lie on one line of
    /// neutral greys; between two of them the opacity is interpolated, so gradients and
    /// anti-aliased panel corners stay smooth.
    /// </summary>
    public byte[] Table { get; } = new byte[256];

    /// <summary>The line through colour space, see <see cref="GlassSurface"/>. It starts at black.</summary>
    public static readonly Color[] Line = Surfaces.Select(s => s.color).Prepend(Color.Black).ToArray();

    /// <summary>Sets the opacities for a backdrop of the given luminance. False when nothing
    /// changed noticeably (no repaint needed).</summary>
    public bool Adapt(double luminance)
    {
        luminance = Math.Clamp(luminance, 0, 1);
        var grey = Glass.ToLevel(luminance);
        var next = Surfaces.Select(s => Solve(s.color, grey, s.min, s.texts)).ToArray();
        for (var i = 1; i < next.Length; i++) next[i] = Math.Max(next[i], next[i - 1]);
        if (Backdrop >= 0 && !next.Where((a, i) => Math.Abs(a - _alpha[i]) > 0.015f).Any()) return false;
        next.CopyTo(_alpha, 0);
        Backdrop = luminance;
        // Black is opaque: text on light buttons must not be see-through, and the groove of a bar
        // has to stay darker than its panel, also over a white window.
        var knots = Surfaces.Select((s, i) => (at: GlassSurface.Brightness(s.color), alpha: (double)_alpha[i])).Prepend((at: 0, alpha: 1.0)).ToArray();
        for (var v = 0; v < 256; v++)
        {
            var k = Math.Max(1, Array.FindIndex(knots, x => x.at >= v) is var i && i < 0 ? knots.Length - 1 : i);
            var t = Math.Clamp((v - knots[k - 1].at) / (double)(knots[k].at - knots[k - 1].at), 0, 1);
            Table[v] = (byte)Math.Round(255 * (knots[k - 1].alpha + (knots[k].alpha - knots[k - 1].alpha) * t));
        }
        return true;
    }

    private static float Solve(Color surface, double grey, float min, Color[] texts)
    {
        bool Enough(double alpha)
        {
            double C(double v) => v * alpha + grey * (1 - alpha);
            var under = Glass.Luminance(C(surface.R), C(surface.G), C(surface.B));
            return texts.All(t => Glass.Contrast(t, under) >= 4.6);
        }
        if (Enough(min)) return min;
        double lo = min, hi = 1;
        for (var i = 0; i < 14; i++)
        {
            var mid = (lo + hi) / 2;
            if (Enough(mid)) hi = mid; else lo = mid;
        }
        return (float)hi;
    }

    /// <summary>Opacities and the weakest text contrast for the current backdrop (render harness, probe).</summary>
    public string Report()
    {
        var grey = Glass.ToLevel(Backdrop);
        var min = Surfaces.SelectMany((s, i) =>
        {
            double C(double v) => v * _alpha[i] + grey * (1 - _alpha[i]);
            var under = Glass.Luminance(C(s.color.R), C(s.color.G), C(s.color.B));
            return s.texts.Select(t => Glass.Contrast(t, under));
        }).Min();
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"luminance={Backdrop:0.00} opacity {string.Join(" ", Surfaces.Select((s, i) => $"{s.name}={_alpha[i]:0.00}"))} min contrast={min:0.00} (expect >= 4.5)");
    }
}

/// <summary>
/// Frame buffer for the glass look: a 32-bit DIB a control paints into with its normal (opaque)
/// drawing code. <see cref="Present"/> then derives the alpha channel from each pixel's colour –
/// pixels in a surface colour (pane, panel, raised element) become translucent with that
/// surface's opacity, everything else (text, bars, icons) stays opaque – and copies the buffer
/// to the window including that alpha. Text keeps its ClearType rendering, because it is drawn
/// onto an opaque surface first.
/// </summary>
internal sealed class GlassSurface : IDisposable
{
    // Colour distance to the nearest surface: up to Near a pixel is that surface; from Far on it
    // is content. In between (anti-aliased edges of text and shapes) the alpha ramps – no seams.
    private const double Near = 10, Far = 48;
    private const int SRCCOPY = 0x00CC0020;

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
        public int Colors;
    }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfo bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();

    private IntPtr _dc, _bitmap, _previous, _bits;
    private Size _size;
    private int[] _pixels = Array.Empty<int>();

    /// <summary>How much a colour (32×32×32) is content: 0 = on the line of the surface colours,
    /// 255 = far away from it and therefore opaque.</summary>
    private static readonly byte[] Content = BuildContent();

    private static byte[] BuildContent()
    {
        var line = GlassLook.Line.Select(c => new double[] { c.R, c.G, c.B }).ToArray();
        var table = new byte[32 * 32 * 32];
        for (var i = 0; i < table.Length; i++)
        {
            double[] c = { (i >> 10) * 8 + 4, ((i >> 5) & 31) * 8 + 4, (i & 31) * 8 + 4 };
            var best = double.MaxValue;
            for (var s = 1; s < line.Length; s++)
            {
                double[] p = line[s - 1], d = line[s].Zip(p, (q, o) => q - o).ToArray();
                var t = Math.Clamp(d.Select((x, k) => x * (c[k] - p[k])).Sum() / d.Sum(x => x * x), 0, 1);
                best = Math.Min(best, Math.Sqrt(d.Select((x, k) => Math.Pow(c[k] - p[k] - t * x, 2)).Sum()));
            }
            table[i] = (byte)Math.Round(255 * Math.Clamp((best - Near) / (Far - Near), 0, 1));
        }
        return table;
    }

    private static int Brightness(int r, int g, int b) => (r * 77 + g * 150 + b * 29) >> 8;
    public static int Brightness(Color c) => Brightness(c.R, c.G, c.B);

    /// <summary>Graphics over the buffer (dispose it before <see cref="Present"/>).</summary>
    public Graphics Begin(Size size)
    {
        if (size != _size || _dc == IntPtr.Zero)
        {
            Release();
            var info = new BitmapInfo
            {
                Size = 40, Width = size.Width, Height = -size.Height, // negative = top-down
                Planes = 1, BitCount = 32
            };
            _dc = CreateCompatibleDC(IntPtr.Zero);
            _bitmap = CreateDIBSection(_dc, ref info, 0, out _bits, IntPtr.Zero, 0);
            if (_dc == IntPtr.Zero || _bitmap == IntPtr.Zero)
                throw new InvalidOperationException("Glass buffer could not be created.");
            _previous = SelectObject(_dc, _bitmap);
            _size = size;
            _pixels = new int[size.Width * size.Height];
        }
        return Graphics.FromHdc(_dc);
    }

    /// <summary>Applies the alpha channel and copies the frame to <paramref name="target"/>.</summary>
    /// <param name="table"><see cref="GlassLook.Table"/>; null = opaque window.</param>
    public void Present(IntPtr target, byte[]? table)
    {
        if (table is not null) ApplyAlpha(table); else GdiFlush();
        BitBlt(target, 0, 0, _size.Width, _size.Height, _dc, 0, 0, SRCCOPY);
    }

    /// <summary>The finished frame as premultiplied ARGB pixels (render harness).</summary>
    public int[] Frame(byte[] table)
    {
        ApplyAlpha(table);
        return _pixels;
    }

    private void ApplyAlpha(byte[] table)
    {
        GdiFlush();
        var n = _pixels.Length;
        Marshal.Copy(_bits, _pixels, 0, n);
        var px = _pixels;
        for (var i = 0; i < n; i++)
        {
            var p = px[i];
            int b = p & 0xFF, g = (p >> 8) & 0xFF, r = (p >> 16) & 0xFF;
            int content = Content[((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3)];
            var a = 255;
            if (content < 255)
            {
                a = table[Brightness(r, g, b)];
                a += (255 - a) * content / 255;
            }
            // premultiplied, as DWM expects it
            px[i] = a == 255
                ? p | unchecked((int)0xFF000000)
                : (a << 24) | (r * a / 255 << 16) | (g * a / 255 << 8) | (b * a / 255);
        }
        Marshal.Copy(px, 0, _bits, n);
    }

    private void Release()
    {
        if (_dc == IntPtr.Zero) return;
        if (_previous != IntPtr.Zero) SelectObject(_dc, _previous);
        if (_bitmap != IntPtr.Zero) DeleteObject(_bitmap);
        DeleteDC(_dc);
        _dc = _bitmap = _previous = _bits = IntPtr.Zero;
        _size = Size.Empty;
    }

    public void Dispose() => Release();
}
