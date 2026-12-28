using InsightTokenWatcher.Core;

namespace InsightTokenWatcher;

/// <summary>Non-activating popup host near the tray. Auto-hides unless pinned.</summary>
internal sealed class PopupForm : GlassForm
{
    private readonly System.Windows.Forms.Timer _hideTimer = new() { Interval = 150 };
    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 20000 };
    private Point _anchor;
    private DateTime _lastInsideUtc;

    /// <summary>User-parked position (drag). When set and visible on any screen, it wins over the tray anchor.</summary>
    public Point? PreferredLocation { get; set; }

    public PopupCanvas Canvas { get; } = new() { Dock = DockStyle.Fill };

    public PopupForm()
    {
        ShowInTaskbar = false;
        TopMost = true;
        Controls.Add(Canvas);
        Canvas.HeightChanged += () => { if (Visible) ApplyBounds(); };
        _hideTimer.Tick += (_, _) => CheckHide();
        _clock.Tick += (_, _) => Canvas.Rebuild();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x00000080; // WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW (no Alt-Tab entry)
            return cp;
        }
    }

    public void SetData(IReadOnlyList<AccountView> views)
    {
        Canvas.SetData(views);
        if (Visible) ApplyBounds();
    }

    /// <summary>Show anchored at the tray-icon position. Repositions only if not yet visible.</summary>
    public void ShowAt(Point anchor)
    {
        if (!Visible)
        {
            _anchor = anchor;
            ApplyBounds();
            // still hidden: the screen under the future bounds is exactly what will be behind the glass
            AdaptGlass(around: false);
            Show();
        }
        _lastInsideUtc = DateTime.UtcNow;
        _hideTimer.Start();
        _clock.Start();
    }

    public void KeepAlive() => _lastInsideUtc = DateTime.UtcNow;

    /// <summary>
    /// The user dropped the popup at <paramref name="dropped"/>. If it hangs out of the screen
    /// there, it is pulled in NOW, while the user is looking at it – not at the next data
    /// refresh seconds later. Returns where it really sits; that is what gets remembered.
    /// </summary>
    public Point Park(Point dropped)
    {
        PreferredLocation = dropped;
        ApplyBounds();
        PreferredLocation = Location;
        return Location;
    }

    public void HidePopup()
    {
        _hideTimer.Stop();
        _clock.Stop();
        Canvas.Pinned = false;
        Hide();
        Canvas.ResetHover();
        Canvas.CloseRow();
    }

    private void ApplyBounds()
    {
        if (Canvas.IsDragging) return; // don't yank the form mid-drag
        var w = Theme.S(PopupCanvas.LogicalWidth);

        // parked by the user via drag: keep that spot (on the monitor it was dropped on) unless
        // the monitor is gone
        if (PreferredLocation is { } p)
        {
            var screens = Screen.AllScreens.Select(s => (s.Bounds, s.WorkingArea)).ToList();
            if (PopupPlacement.Parked(p, w, Canvas.DesiredHeight, Canvas.TitleBandHeight, screens, 0.9) is { } parked)
            {
                SetBounds(parked.X, parked.Y, parked.Width, parked.Height);
                return;
            }
        }

        var screen = Screen.FromPoint(_anchor);
        var wa = screen.WorkingArea;
        var full = screen.Bounds;
        var h = Math.Min(Canvas.DesiredHeight, (int)(wa.Height * 0.9));
        var gap = Theme.S(10);

        int x, y;
        if (wa.Bottom < full.Bottom) { x = _anchor.X - w / 2; y = wa.Bottom - h - gap; }   // taskbar bottom
        else if (wa.Top > full.Top) { x = _anchor.X - w / 2; y = wa.Top + gap; }           // taskbar top
        else if (wa.Left > full.Left) { x = wa.Left + gap; y = _anchor.Y - h / 2; }        // taskbar left
        else if (wa.Right < full.Right) { x = wa.Right - w - gap; y = _anchor.Y - h / 2; } // taskbar right
        else { x = _anchor.X - w / 2; y = _anchor.Y - h - gap; }                           // auto-hide taskbar

        x = Math.Clamp(x, wa.Left + gap, Math.Max(wa.Left + gap, wa.Right - w - gap));
        y = Math.Clamp(y, wa.Top + gap, Math.Max(wa.Top + gap, wa.Bottom - h - gap));
        SetBounds(x, y, w, h);
    }

    private void CheckHide()
    {
        if (Canvas.Pinned || Canvas.IsDragging)
        {
            _lastInsideUtc = DateTime.UtcNow;
            return;
        }
        var p = Cursor.Position;
        // popup plus a bridge down to the tray icon, so moving from icon to popup never closes it
        var anchorBox = new Rectangle(_anchor.X - Theme.S(30), _anchor.Y - Theme.S(30), Theme.S(60), Theme.S(60));
        var zone = Rectangle.Union(Bounds, anchorBox);
        zone.Inflate(Theme.S(8), Theme.S(8));
        if (zone.Contains(p))
        {
            _lastInsideUtc = DateTime.UtcNow;
            return;
        }
        if ((DateTime.UtcNow - _lastInsideUtc).TotalMilliseconds > 450)
            HidePopup();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hideTimer.Dispose();
            _clock.Dispose();
        }
        base.Dispose(disposing);
    }
}
