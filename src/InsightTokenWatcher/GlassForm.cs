using System.Runtime.InteropServices;

namespace InsightTokenWatcher;

/// <summary>Borderless window with the glass look: blurred backdrop, rounded corners, shadow and an
/// opacity that follows what lies behind it. Opaque where Windows cannot do it.</summary>
internal class GlassForm : Form
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_BORDER_COLOR = 34, DWMWCP_ROUND = 2;
    protected static readonly bool IsWin11 = Environment.OSVersion.Version.Build >= 22000;

    private readonly System.Windows.Forms.Timer _adapt = new() { Interval = 1000 };

    public GlassLook Look { get; } = new();

    /// <summary>The backdrop is on: controls paint translucent surfaces.</summary>
    public bool GlassActive { get; private set; }

    /// <summary>Show without taking the focus (glass probe on a screen someone is working at).</summary>
    public bool Quiet { get; init; }

    protected override bool ShowWithoutActivation => Quiet;

    /// <summary>What the backdrop request returned (diagnostics).</summary>
    public string GlassLog { get; private set; } = "";

    protected GlassForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        _adapt.Tick += (_, _) => AdaptGlass(around: true);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (IsWin11) cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        GlassActive = false;
        if (!IsWin11) return;
        var corner = DWMWCP_ROUND;
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        var border = ColorTranslator.ToWin32(Theme.Border);
        DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref border, sizeof(int));
        var log = "";
        GlassActive = Glass.Enabled && Glass.Apply(Handle, out log); // refused → the opaque look stays
        GlassLog = log;
    }

    /// <summary>The glass setting changed. The backdrop belongs to the window, so it gets a new one.</summary>
    public void ReapplyGlass()
    {
        if (IsHandleCreated) RecreateHandle();
        Invalidate(true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (!GlassActive) base.OnPaintBackground(e); // the controls cover the window; an opaque erase would flash
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (IsWin11 || Width <= 0 || Height <= 0) return;
        using var path = Gfx.Round(new RectangleF(0, 0, Width, Height), Theme.S(10));
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        _adapt.Enabled = Visible;
    }

    /// <summary>
    /// Opacity from the brightness behind the window. Hidden: measured on its future area.
    /// Visible: on a ring just outside it (its own pixels must not count).
    /// </summary>
    public void AdaptGlass(bool around)
    {
        if (around && !GlassActive) return;
        var b = Bounds;
        int off = Theme.S(12), th = Theme.S(14); // beyond the drop shadow
        var areas = around
            ? new[]
            {
                new Rectangle(b.Left, b.Top - off - th, b.Width, th), new Rectangle(b.Left, b.Bottom + off, b.Width, th),
                new Rectangle(b.Left - off - th, b.Top, th, b.Height), new Rectangle(b.Right + off, b.Top, th, b.Height)
            }
            : new[] { b };
        // unreadable screen (locked, secure desktop): keep what we have
        if (Glass.ScreenLuminance(areas) is { } luminance && Look.Adapt(luminance)) Invalidate(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _adapt.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// Owner-drawn control on a <see cref="GlassForm"/>. Subclasses paint opaque colours in
/// <see cref="Render"/>; on glass the frame gets its alpha channel before it reaches the window.
/// </summary>
internal abstract class GlassControl : Control
{
    private GlassSurface? _surface;

    protected static int S(float v) => Theme.S(v);

    protected GlassControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= 0x02000000; // WS_CLIPCHILDREN: never paint over child controls
            return cp;
        }
    }

    /// <summary>Paints the complete control (screen, glass buffer or offscreen bitmap).</summary>
    public abstract void Render(Graphics g, Size sz);

    /// <summary>What a child control sees behind itself: the panes and panels without any text.</summary>
    protected virtual void RenderBackdrop(Graphics g, Size sz) => Gfx.Pane(g, sz);

    /// <summary>Paints the part of the parent that lies behind this control.</summary>
    protected void PaintBehind(Graphics g)
    {
        if (Parent is not GlassControl p)
        {
            g.Clear(Theme.Bg);
            return;
        }
        var state = g.Save();
        g.TranslateTransform(-Left, -Top);
        p.RenderBackdrop(g, p.ClientSize);
        g.Restore(state);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var sz = ClientSize;
        if (sz.Width <= 0 || sz.Height <= 0) return;
        var form = FindForm() as GlassForm;
        _surface ??= new GlassSurface();
        using (var g = _surface.Begin(sz))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Render(g, sz);
        }
        var hdc = e.Graphics.GetHdc();
        try
        {
            _surface.Present(hdc, form is { GlassActive: true } ? form.Look.Table : null);
        }
        finally
        {
            e.Graphics.ReleaseHdc(hdc);
        }
    }

    /// <summary>The glass frame as premultiplied ARGB (render harness).</summary>
    internal int[] GlassFrame(Size sz, GlassLook look)
    {
        _surface ??= new GlassSurface();
        using (var g = _surface.Begin(sz))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Render(g, sz);
        }
        return _surface.Frame(look.Table);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _surface?.Dispose();
        base.Dispose(disposing);
    }
}
