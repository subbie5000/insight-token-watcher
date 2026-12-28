using System.Runtime.InteropServices;

namespace InsightTokenWatcher;

/// <summary>Focusable glass element: hover, pressed and keyboard state in one place.</summary>
internal abstract class GlassWidget : GlassControl
{
    private bool _hover, _down;

    protected GlassWidget()
    {
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
    }

    protected Gfx.Press State => !Enabled ? Gfx.Press.Disabled : _down && _hover ? Gfx.Press.Down : _hover ? Gfx.Press.Hover : Gfx.Press.Normal;

    /// <summary>The ring only appears for keyboard users, as Windows does it.</summary>
    protected bool ShowRing => Focused && ShowFocusCues;

    protected void Ring(Graphics g, Size sz, float radius)
    {
        if (ShowRing) Gfx.DrawRound(g, Theme.Text, new RectangleF(1, 1, sz.Width - 2, sz.Height - 2), radius, S(2));
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _down = true;
        Focus();
        Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _down = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is not (Keys.Space or Keys.Enter)) return;
        e.Handled = true;
        OnClick(EventArgs.Empty);
    }
}

internal sealed class GlassButton : GlassWidget
{
    public bool Primary { get; init; }
    public Color Ink { get; set; } = Theme.Text;

    /// <summary>Icon instead of text (<see cref="Control.Text"/> stays the accessible name).</summary>
    public string? Glyph { get; init; }

    public GlassButton() => AccessibleRole = AccessibleRole.PushButton;

    public override void Render(Graphics g, Size sz)
    {
        PaintBehind(g);
        Gfx.Button(g, new RectangleF(0, 0, sz.Width, sz.Height), State, light: Primary);
        var ink = !Enabled ? Theme.Greyed : Primary ? Theme.Ink : Ink;
        Gfx.Text(g, Glyph ?? Text, Glyph is null ? Theme.FStrong : Theme.FIcon, new Rectangle(Point.Empty, sz), ink, TextFormatFlags.HorizontalCenter);
        Ring(g, sz, S(9));
    }
}

/// <summary>Label on the left, switch on the right; the whole line reacts.</summary>
internal sealed class GlassToggle : GlassWidget
{
    private bool _checked;
    public event Action? Toggled;

    public GlassToggle() => AccessibleRole = AccessibleRole.CheckButton;

    public bool Checked
    {
        get => _checked;
        set
        {
            _checked = value;
            Invalidate();
        }
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Checked = !Checked;
        Toggled?.Invoke();
    }

    public override void Render(Graphics g, Size sz)
    {
        PaintBehind(g);
        int w = S(42), h = S(24), d = S(18), pad = S(3);
        var track = new RectangleF(sz.Width - w - S(3), (sz.Height - h) / 2f, w, h);
        if (Checked && Enabled) Gfx.FillRound(g, (Color.FromArgb(155, 207, 11), Color.FromArgb(183, 236, 42)), track, h / 2f);
        else
        {
            Gfx.FillRound(g, Theme.Groove, track, h / 2f);
            Gfx.DrawRound(g, Theme.Edge, RectangleF.Inflate(track, -0.5f, -0.5f), h / 2f);
        }
        var knob = new RectangleF(Checked ? track.Right - d - pad : track.X + pad, track.Y + pad, d, d);
        Gfx.FillRound(g, Enabled ? Theme.LightFill : Theme.GreyFill, knob, d / 2f);
        if (ShowRing) Gfx.DrawRound(g, Theme.Text, RectangleF.Inflate(track, S(2), S(2)), h / 2f + S(2), S(2));
        Gfx.Text(g, Text, Theme.FBody, new Rectangle(0, 0, (int)track.X - S(10), sz.Height), Enabled ? Theme.Text : Theme.Greyed);
    }
}

/// <summary>Value with a chevron; opens its choices as a <see cref="GlassMenu"/>.</summary>
internal sealed class GlassSelect : GlassWidget
{
    private int _index = -1;
    private GlassMenu? _menu;
    private DateTime _closed;

    public List<string> Options { get; } = new();
    public event Action? Changed;

    public GlassSelect() => AccessibleRole = AccessibleRole.ComboBox;

    public int Index
    {
        get => _index;
        set
        {
            if (value < 0 || value >= Options.Count || value == _index) return;
            _index = value;
            Text = Options[value];
            Changed?.Invoke();
        }
    }

    /// <summary>Sets options and value without raising <see cref="Changed"/>.</summary>
    public void Load(IEnumerable<string> options, int index)
    {
        Options.Clear();
        Options.AddRange(options);
        _index = index;
        Text = index >= 0 && index < Options.Count ? Options[index] : "";
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        // the click that closed the open list must not open it again
        if (DateTime.UtcNow - _closed < TimeSpan.FromMilliseconds(250)) return;
        var items = Options.Select((o, i) => new GlassMenu.Item(o, () => Index = i, i == _index)).ToList();
        _menu = GlassMenu.Open(items, RectangleToScreen(ClientRectangle), Width);
        _menu.FormClosed += (_, _) =>
        {
            _closed = DateTime.UtcNow;
            _menu = null;
        };
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Up or Keys.Down)
        {
            Index += e.KeyCode == Keys.Down ? 1 : -1;
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    public override void Render(Graphics g, Size sz)
    {
        PaintBehind(g);
        Gfx.Button(g, new RectangleF(0, 0, sz.Width, sz.Height), State);
        Gfx.Text(g, Text, Theme.FBody, new Rectangle(S(11), 0, sz.Width - S(38), sz.Height), Theme.Text);
        Gfx.Text(g, Theme.Icon(Theme.GlyphDown, "v"), Theme.FIconSmall, new Rectangle(sz.Width - S(26), 0, S(16), sz.Height), Theme.Muted);
        Ring(g, sz, S(9));
    }
}

/// <summary>Text field: the frame; the text itself lives in a <see cref="GlassTextBox"/>.</summary>
internal sealed class GlassField : GlassControl
{
    public GlassTextBox Box { get; } = new();

    public GlassField()
    {
        TabStop = false; // the box takes the focus
        Cursor = Cursors.IBeam;
        Controls.Add(Box);
        Box.GotFocus += (_, _) => Invalidate();
        Box.LostFocus += (_, _) => Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        Box.SetBounds(S(11), (Height - Box.PreferredHeight) / 2, Math.Max(10, Width - S(22)), Box.PreferredHeight);
    }

    public override void Render(Graphics g, Size sz)
    {
        PaintBehind(g);
        var w = Box.Focused ? S(2) : 1;
        var frame = new RectangleF(w / 2f, w / 2f, sz.Width - w - 0.5f, sz.Height - w - 0.5f);
        Gfx.FillRound(g, Theme.Field, frame, S(8));
        Gfx.DrawRound(g, Box.Focused ? Theme.Text : Theme.Border, frame, S(8), w);
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Box.Focus();
    }
}

/// <summary>
/// Native edit control that can sit on glass. GDI writes an alpha of zero, which the glass
/// compositor shows as solid white. So the control never draws to the screen itself: messages
/// that make it draw run with redrawing switched off, and its picture – printed into a
/// <see cref="GlassSurface"/>, where it gets a proper alpha channel – is shown instead. The
/// caret is drawn by us for the same reason.
/// </summary>
internal sealed class GlassTextBox : TextBox
{
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("user32.dll")] private static extern bool ValidateRect(IntPtr hwnd, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool HideCaret(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetCaretPos(out Point p);

    private const int WM_SETREDRAW = 0x0B, WM_PAINT = 0x0F, WM_ERASEBKGND = 0x14, WM_PRINTCLIENT = 0x318;

    private readonly System.Windows.Forms.Timer _blink = new() { Interval = Math.Max(200, SystemInformation.CaretBlinkTime) };
    private GlassSurface? _surface;
    private bool _caret;
    private int _muted;

    public GlassTextBox()
    {
        BorderStyle = BorderStyle.None;
        BackColor = Theme.Field;
        ForeColor = Theme.Text;
        Font = Theme.FBody;
        _blink.Tick += (_, _) =>
        {
            _caret = !_caret;
            Present();
        };
    }

    /// <summary>Messages after which an edit control draws without waiting for WM_PAINT.</summary>
    private static bool Draws(int msg) => msg is
        0x07 or 0x08 or 0x0A or 0x0C or 0x30        // focus, enable, text, font
        or 0x100 or 0x101 or 0x102                  // keys, characters
        or 0x10D or 0x10E or 0x10F or 0x113         // IME, scroll timer
        or 0x200 or 0x201 or 0x202 or 0x203         // mouse selection
        or >= 0x300 and <= 0x304                    // cut, copy, paste, clear, undo
        or 0xB1 or 0xB6 or 0xB7 or 0xC2 or 0xC7 or 0xCC; // selection, scrolling, replace, undo, password char

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_PAINT:
                ValidateRect(Handle, IntPtr.Zero);
                Present();
                return;
            case WM_ERASEBKGND:
                m.Result = 1;
                return;
        }
        if (!Draws(m.Msg) || !Visible)
        {
            base.WndProc(ref m);
            return;
        }
        var msg = m.Msg;
        if (_muted++ == 0) DefWindowProc(Handle, WM_SETREDRAW, 0, 0);
        try
        {
            base.WndProc(ref m);
        }
        finally
        {
            if (--_muted == 0 && IsHandleCreated) DefWindowProc(Handle, WM_SETREDRAW, 1, 0);
        }
        if (msg == 0x07) HideCaret(Handle);
        if (msg is 0x07 or 0x08 or 0x100 or 0x102 or 0x201) // a caret that just moved is visible
        {
            _caret = Focused;
            _blink.Stop();
            _blink.Enabled = Focused;
        }
        if (_muted == 0) Present();
    }

    private void Present()
    {
        if (!IsHandleCreated || !Visible || Width <= 0 || Height <= 0) return;
        _surface ??= new GlassSurface();
        using (var g = _surface.Begin(Size))
        {
            g.Clear(Theme.Field);
            var hdc = g.GetHdc();
            Print(hdc);
            g.ReleaseHdc(hdc);
            if (TextLength == 0)
                Gfx.Text(g, PlaceholderText, Font, new Rectangle(1, 0, Width - 1, Height), Theme.Greyed);
            if (_caret && Focused && GetCaretPos(out var p))
            {
                using var pen = new SolidBrush(Theme.Text);
                g.FillRectangle(pen, p.X, 0, Math.Max(1, SystemInformation.CaretWidth), Height);
            }
        }
        var form = FindForm() as GlassForm;
        var screen = GetDC(Handle);
        _surface.Present(screen, form is { GlassActive: true } ? form.Look.Table : null);
        ReleaseDC(Handle, screen);
    }

    /// <summary>Glass probe: the caret in its visible phase.</summary>
    internal void HoldCaret()
    {
        _blink.Stop();
        _caret = true;
        Present();
    }

    private void Print(IntPtr hdc)
    {
        var m = Message.Create(Handle, WM_PRINTCLIENT, hdc, 4); // PRF_CLIENT
        base.DefWndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _blink.Dispose();
            _surface?.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Scrolling list of names with a note on the right; arrow keys move the selection.</summary>
internal sealed class GlassList : GlassWidget
{
    private const float ItemH = 31;
    private readonly List<(string text, string note, bool dim)> _items = new();
    private int _index = -1, _hot = -1;
    private int _scroll;

    /// <summary>The user picked another line. Return false to keep the old one.</summary>
    public Func<int, bool>? Picking;

    public GlassList() => AccessibleRole = AccessibleRole.List;

    public int Index => _index;

    public void Load(IEnumerable<(string text, string note, bool dim)> items, int index)
    {
        _items.Clear();
        _items.AddRange(items);
        _index = index;
        Reveal();
        Invalidate();
    }

    private int MaxScroll => Math.Max(0, _items.Count * S(ItemH) - Height);

    private void Reveal()
    {
        if (_index >= 0) _scroll = Math.Clamp(_scroll, (_index + 1) * S(ItemH) - Height, _index * S(ItemH));
        _scroll = Math.Clamp(_scroll, 0, MaxScroll);
    }

    private void Pick(int i)
    {
        if (i < 0 || i >= _items.Count || i == _index || Picking?.Invoke(i) == false) return;
        _index = i;
        Reveal();
        Invalidate();
    }

    public override void Render(Graphics g, Size sz)
    {
        PaintBehind(g);
        for (var i = 0; i < _items.Count; i++)
        {
            var r = new Rectangle(0, i * S(ItemH) - _scroll, sz.Width, S(ItemH));
            if (r.Bottom < 0 || r.Y > sz.Height) continue;
            var box = new RectangleF(r.X, r.Y + 1, r.Width - (MaxScroll > 0 ? S(8) : 0), r.Height - 2);
            if (i == _index) Gfx.Surface(g, Theme.SelectVeil, box, S(8));
            else if (i == _hot) Gfx.FillRound(g, Theme.HoverVeil, box, S(8));
            var (text, note, dim) = _items[i];
            var nw = note.Length == 0 ? 0 : Gfx.Measure(g, note, Theme.FTiny) + S(8);
            Gfx.Text(g, text, i == _index ? Theme.FStrong : Theme.FBody, new Rectangle(S(10), r.Y, (int)box.Width - S(20) - nw, r.Height), dim ? Theme.Greyed : Theme.Text);
            if (nw > 0) Gfx.Text(g, note, Theme.FTiny, new Rectangle((int)box.Right - S(10) - nw, r.Y, nw, r.Height), Theme.Muted, TextFormatFlags.Right);
        }
        if (MaxScroll > 0)
        {
            var h = Math.Max(S(24), sz.Height * sz.Height / (_items.Count * S(ItemH)));
            Gfx.FillRound(g, Color.FromArgb(120, 255, 255, 255), new RectangleF(sz.Width - S(4), (sz.Height - h) * _scroll / (float)MaxScroll, S(4), h), S(2));
        }
        Ring(g, sz, S(8));
    }

    private int At(int y) => (y + _scroll) / S(ItemH) is var i && i < _items.Count ? i : -1;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (At(e.Y) == _hot) return;
        _hot = At(e.Y);
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e) { _hot = -1; base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) Pick(At(e.Y)); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _scroll = Math.Clamp(_scroll - e.Delta / 120 * S(ItemH), 0, MaxScroll);
        Invalidate();
    }

    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Up or Keys.Down) Pick(_index + (e.KeyCode == Keys.Down ? 1 : -1));
        else base.OnKeyDown(e);
    }
}
