using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using InsightTokenWatcher.Core;

namespace InsightTokenWatcher.Linux;

/// <summary>
/// The overview, same layout as the Windows PopupCanvas: the recommendation on top, below it one
/// line per account in panels. A click opens a row in place. What is said and in which order
/// comes from <see cref="Overview"/>; this class only draws it.
/// </summary>
internal sealed class PopupCanvas : Control
{
    public const double LogicalWidth = 560;

    private const double Pad = 16, HeaderH = 126, FooterH = 36, ButtonSize = 33;
    private const double PanelPad = 7, PanelGap = 9, CaptionH = 27, RowH = 31, CellPad = 14;
    private const double NameW = 128, ValueW = 52, WhenW = 134, CellGap = 9;
    private const double LineH = 20, TimelineH = 50, OpenInset = 7;

    private enum Zone { None, Header, Pin, Refresh, Settings, Row, Measure, Edit, Add, Scrollbar }

    private sealed record Item(double Y, double H, OverviewRow? Row, OverviewGroup? Caption);

    private IReadOnlyList<AccountView> _views = Array.Empty<AccountView>();
    private Overview _overview = Overview.Build(Array.Empty<AccountView>(), DateTimeOffset.UtcNow);
    private readonly List<Item> _items = new();
    private readonly List<(double y, double h)> _panels = new();
    private readonly Dictionary<Guid, DateTimeOffset> _asked = new(); // "measure now" was clicked at
    private Guid? _open;
    private RowDetail _detail = new(null, Array.Empty<string>());
    private double _contentH;

    private double _scroll, _scrollTarget, _grabScroll;
    private readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private Zone _hover, _pressed;
    private int _hoverItem = -1, _pressedItem = -1;
    private Point _lastMouse, _grab;
    private bool _moving, _moveEngaged, _dragging;
    private DateTime _stamp = DateTime.Now;

    public bool Pinned { get; set; }
    public bool IsDragging => _dragging || _moving;

    public event Action? RefreshAllClicked, SettingsClicked, PinClicked;
    public event Action<Guid>? MeasureClicked, EditClicked;
    public event Action<PixelPoint>? PopupMoved;

    /// <summary>A row was opened or closed: the popup needs another height.</summary>
    public event Action? HeightChanged;

    public PopupCanvas()
    {
        _anim.Tick += (_, _) =>
        {
            var d = _scrollTarget - _scroll;
            _scroll += d * 0.3;
            if (Math.Abs(d) < 0.6)
            {
                _scroll = _scrollTarget;
                _anim.Stop();
            }
            InvalidateVisual();
        };
    }

    // ================================================================== data

    public double TitleBandHeight => HeaderH;
    public double DesiredHeight => HeaderH + _contentH + FooterH;
    internal Overview Overview => _overview;

    public void SetData(IReadOnlyList<AccountView> views)
    {
        _views = views;
        _stamp = DateTime.Now;
        Rebuild();
    }

    /// <summary>Texts depend on the clock: rebuilt with every tick, not only with new data.</summary>
    public void Rebuild()
    {
        var now = DateTimeOffset.UtcNow;
        _overview = Overview.Build(_views, now);
        foreach (var v in _views) // answered, or given up on after half a minute
            if (_asked.TryGetValue(v.Config.Id, out var at) && (v.Snapshot?.AtUtc >= at || now - at > TimeSpan.FromSeconds(30)))
                _asked.Remove(v.Config.Id);

        var opened = _overview.Rows.FirstOrDefault(r => r.View.Config.Id == _open);
        if (opened is null) _open = null;
        else _detail = Overview.Detail(opened, now);

        _items.Clear();
        _panels.Clear();
        double y = 0;
        foreach (var group in _overview.Groups)
        {
            if (y > 0) y += PanelGap;
            var top = y;
            y += PanelPad;
            _items.Add(new Item(y, CaptionH, null, group));
            y += CaptionH;
            foreach (var row in group.Rows)
            {
                var h = RowH + (row.View.Config.Id == _open ? OpenExtra() : 0);
                _items.Add(new Item(y, h, row, null));
                y += h;
            }
            y += PanelPad;
            _panels.Add((top, y - top));
        }
        _contentH = _views.Count == 0 ? ButtonSize + 14 : y;
        ClampScroll();
        if (_hover is Zone.Row or Zone.Measure or Zone.Edit) // another account may lie under the resting mouse now
            _hover = HitTest(_lastMouse, out _hoverItem);
        InvalidateVisual();
    }

    private double OpenExtra() => 6 + (_detail.Timeline is null ? 0 : TimelineH) + _detail.Lines.Count * LineH + 10 + ButtonSize + 13;

    /// <summary>The user asked for fresh values: the rows say so until the answer is there.</summary>
    public void MarkAsked(Guid? id)
    {
        foreach (var v in _views)
            if (id is null || v.Config.Id == id)
                _asked[v.Config.Id] = DateTimeOffset.UtcNow;
        InvalidateVisual();
    }

    public void Toggle(Guid id)
    {
        _open = _open == id ? null : id;
        Rebuild();
        HeightChanged?.Invoke();
        if (_open is null || _items.FirstOrDefault(i => i.Row?.View.Config.Id == id) is not { } item) return;
        // the opened block must be visible, also in a popup that had to be cut to the screen height
        var body = BodyRect.Height;
        if (item.Y + item.H > _scroll + body) _scroll = item.Y + item.H - body;
        if (item.Y < _scroll) _scroll = item.Y;
        _scrollTarget = _scroll;
        ClampScroll();
    }

    /// <summary>The popup was closed: it opens again with all rows closed.</summary>
    public void CloseRow()
    {
        _open = null;
        _scroll = _scrollTarget = 0;
        Rebuild();
    }

    // ================================================================== geometry

    private Size Area => VisualRoot is PopupWindow w ? new Size(w.Width - 2 * PopupWindow.Frame, w.Height - 2 * PopupWindow.Frame) : Bounds.Size;
    private Rect BodyRect => new(0, HeaderH, Area.Width, Math.Max(0, Area.Height - HeaderH - FooterH));
    private double MaxScroll => Math.Max(0, Math.Round(_contentH - BodyRect.Height, 3));

    private void ClampScroll()
    {
        _scroll = Math.Clamp(_scroll, 0, MaxScroll);
        _scrollTarget = Math.Clamp(_scrollTarget, 0, MaxScroll);
    }

    private static (Rect pin, Rect refresh, Rect settings) HeaderButtons(double w)
    {
        var last = new Rect(w - Pad - ButtonSize, 20, ButtonSize, ButtonSize);
        const double step = ButtonSize + 7;
        return (last.Translate(new Vector(-2 * step, 0)), last.Translate(new Vector(-step, 0)), last);
    }

    private static (Rect measure, Rect edit) RowButtons(double top, double h)
    {
        var y = top + h - 13 - ButtonSize;
        return (new Rect(Pad + CellPad, y, 112, ButtonSize), new Rect(Pad + CellPad + 120, y, 152, ButtonSize));
    }

    private static Rect AddButton => new(Pad + 9, HeaderH, 160, ButtonSize);

    private Rect Thumb()
    {
        var body = BodyRect;
        var h = Math.Max(28, body.Height * body.Height / Math.Max(1, _contentH));
        var w = _hover == Zone.Scrollbar || _dragging ? 6 : 4;
        return new Rect(body.Right - 5 - w, body.Top + (body.Height - h) * (MaxScroll <= 0 ? 0 : _scroll / MaxScroll), w, h);
    }

    private Zone HitTest(Point p, out int item)
    {
        item = -1;
        var w = Area.Width;
        var (pin, refresh, settings) = HeaderButtons(w);
        if (pin.Contains(p)) return Zone.Pin;
        if (refresh.Contains(p)) return Zone.Refresh;
        if (settings.Contains(p)) return Zone.Settings;
        var body = BodyRect;
        if (p.Y < body.Top) return Zone.Header;
        if (_views.Count == 0) return AddButton.Contains(p) ? Zone.Add : Zone.None;
        if (!body.Contains(p)) return Zone.None;
        if (MaxScroll > 0 && p.X >= body.Right - 13) return Zone.Scrollbar;
        if (p.X < Pad || p.X >= w - Pad) return Zone.None;

        var top = body.Top - Math.Round(_scroll);
        for (var i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            if (it.Row is null || p.Y < top + it.Y || p.Y >= top + it.Y + it.H) continue;
            item = i;
            if (it.Row.View.Config.Id != _open || p.Y < top + it.Y + RowH) return Zone.Row;
            var (measure, edit) = RowButtons(top + it.Y, it.H);
            return measure.Contains(p) ? Zone.Measure : edit.Contains(p) ? Zone.Edit : Zone.None;
        }
        return Zone.None;
    }

    // ================================================================== painting

    public override void Render(DrawingContext g)
    {
        var w = Area.Width;
        // Avalonia only reports the pointer where something was drawn: cover the whole canvas
        g.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        var body = BodyRect;
        using (g.PushClip(body))
        {
            var top = body.Top - Math.Round(_scroll);
            foreach (var (y, h) in _panels) Ui.Surface(g, Ui.PanelVeil, new Rect(Pad, top + y, w - 2 * Pad, h), 12);
            for (var i = 0; i < _items.Count; i++)
            {
                var it = _items[i];
                var y = top + it.Y;
                if (y > body.Bottom || y + it.H < body.Top) continue;
                if (it.Caption is not null) DrawCaption(g, it.Caption, y, w, first: i == 0);
                else DrawRow(g, it.Row!, i, y, it.H, w);
            }
        }
        if (_views.Count == 0)
        {
            Ui.Button(g, AddButton, _hover == Zone.Add, _pressed == Zone.Add, light: true);
            Ui.Line(g, "Konto hinzufügen", Ui.FBody, AddButton, Ui.Ink, true, Ui.Align.Center);
        }

        DrawHeader(g, w);
        DrawFooter(g);
        if (MaxScroll > 0) Ui.Round(g, _hover == Zone.Scrollbar || _dragging ? Ui.Muted : Ui.Measuring, Thumb(), 3);
    }

    private void DrawHeader(DrawingContext g, double w)
    {
        var h = _overview.Headline;
        const double x = Pad + 9;
        var right = w - Pad;
        var (pin, refresh, settings) = HeaderButtons(w);
        Ui.Line(g, h.Small, Ui.FBody, new Rect(x, 20, pin.X - x - 8, 18), Ui.Muted);
        Ui.Line(g, h.Big, Ui.FBig, new Rect(x - 1, 38, (h.Big.Length > 16 ? right : pin.X) - x, 50), Ui.Text, true);
        var lead = Ui.Line(g, h.Lead, Ui.FBody, new Rect(x, 90, right - x, 20), Ui.OkText, true);
        Ui.Line(g, h.Rest, Ui.FBody, new Rect(x + lead, 90, right - x - lead, 20), Ui.Muted);

        DrawIcon(g, pin, Pinned ? IconFactory.Glyph.Pinned : IconFactory.Glyph.Pin, Zone.Pin, Pinned);
        DrawIcon(g, refresh, IconFactory.Glyph.Refresh, Zone.Refresh);
        DrawIcon(g, settings, IconFactory.Glyph.Settings, Zone.Settings);
    }

    private void DrawIcon(DrawingContext g, Rect r, IconFactory.Glyph glyph, Zone zone, bool on = false)
    {
        Ui.Button(g, r, _hover == zone, _pressed == zone, lime: on);
        g.DrawImage(IconFactory.GlyphBitmap(glyph, on ? Ui.InkColor : Colors.White), r.Deflate((r.Width - 17) / 2));
    }

    private void DrawFooter(DrawingContext g)
    {
        var r = new Rect(Pad + 9, Area.Height - FooterH, Area.Width - 2 * (Pad + 9), FooterH);
        var hint = _hover switch
        {
            Zone.Header or Zone.Pin when Pinned => "Angeheftet, der Pin löst das Fenster",
            Zone.Pin => "Anheften: das Fenster bleibt offen",
            Zone.Refresh => "Alle Konten jetzt messen",
            Zone.Settings => "Einstellungen",
            Zone.Header => "Ziehen verschiebt das Fenster",
            _ when _views.Count == 0 => "Schlüssel und Tokens bleiben auf diesem PC",
            Zone.Row => _hoverItem >= 0 && _items[_hoverItem].Row?.View.Config.Id == _open ? "Klick schließt die Einzelheiten" : "Klick zeigt Einzelheiten",
            _ => "Werte zeigen, was noch frei ist"
        };
        Ui.Line(g, hint, Ui.FTiny, r, Ui.Muted);
        if (_views.Count > 0) Ui.Line(g, $"Stand {_stamp:HH:mm}", Ui.FTiny, r, Ui.Muted, align: Ui.Align.Right);
    }

    /// <summary>Column positions: name | bar | value | model | when.</summary>
    private (double name, double bar, double barW, double value, double model, double when) Columns(double w)
    {
        const double left = Pad + CellPad;
        var when = w - left - WhenW;
        var model = _overview.ModelScope is null ? when : when - CellGap - ValueW;
        var value = model - CellGap - ValueW;
        const double bar = left + NameW + CellGap;
        return (left, bar, value - CellGap - bar, value, model, when);
    }

    private void DrawCaption(DrawingContext g, OverviewGroup group, double y, double w, bool first)
    {
        var c = Columns(w);
        Ui.Line(g, group.Title, Ui.FBody, new Rect(c.name, y, c.value - c.name, CaptionH), Ui.Text, true);
        if (!first || group.Rows.All(r => r.IsBalance || r.Value.Length == 0)) return;
        Ui.Line(g, "Woche", Ui.FTiny, new Rect(c.value, y, ValueW, CaptionH), Ui.Muted, align: Ui.Align.Right);
        if (_overview.ModelScope is { } scope)
            Ui.Line(g, scope, Ui.FTiny, new Rect(c.model, y, ValueW, CaptionH), Ui.Muted, align: Ui.Align.Right);
    }

    private void DrawRow(DrawingContext g, OverviewRow row, int index, double y, double h, double w)
    {
        var id = row.View.Config.Id;
        var open = id == _open;
        const double lineX = Pad + OpenInset;
        if (open) Ui.Surface(g, Ui.OpenVeil, new Rect(lineX, y + 1, w - 2 * lineX, h - 4), 10);
        if (_hover == Zone.Row && _hoverItem == index) Ui.Round(g, Ui.HoverVeil, new Rect(lineX, y + 1, w - 2 * lineX, RowH - 2), 8);

        var c = Columns(w);
        var tight = row.State == RowState.Tight;
        var blocked = row.State == RowState.Blocked;
        var quiet = row.Greyed ? Ui.Greyed : Ui.Muted;
        var strong = row.Greyed || row.Old && !blocked ? Ui.Greyed : Ui.Text;
        Rect Cell(double x, double width) => new(x, y, width, RowH);

        Ui.Line(g, row.View.Config.Name, Ui.FBody, Cell(c.name, NameW), strong, true);
        var measuring = _asked.ContainsKey(id);
        if (row.IsBalance)
        {
            Ui.Line(g, row.Value, Ui.FBody, Cell(c.bar, c.value + ValueW - c.bar), blocked ? Ui.Bad : strong, true, Ui.Align.Right);
        }
        else if (row.Free is { } free)
        {
            var bar = new Rect(c.bar, y + (RowH - 8) / 2, c.barW, 8);
            if (measuring) Ui.Stripes(g, bar, Ui.Measuring, 3, 9);
            else Ui.Bar(g, bar, free, row.Greyed || row.Old ? Ui.GreyFill : tight ? Ui.WarnFill : Ui.BarFill);
            Ui.Line(g, row.Value, Ui.FBody, Cell(c.value, ValueW), free <= 0 && !row.Greyed ? Ui.Bad : strong, true, Ui.Align.Right);
        }
        Ui.Line(g, row.ModelValue, Ui.FSmall, Cell(c.model, ValueW), row.ModelFree <= 0 && !row.Greyed ? Ui.Bad : quiet, align: Ui.Align.Right);
        Ui.Line(g, measuring ? "misst …" : row.When, Ui.FSmall, Cell(c.when, WhenW),
            measuring ? Ui.Muted : tight || row.State == RowState.Unmeasured && !row.Greyed ? Ui.Warn : quiet, align: Ui.Align.Right);

        if (open) DrawDetail(g, y, h, w);
    }

    private void DrawDetail(DrawingContext g, double top, double h, double w)
    {
        const double x = Pad + CellPad;
        double width = w - 2 * x, y = top + RowH + 6;
        if (_detail.Timeline is { } t)
        {
            DrawTimeline(g, t, x, y, width);
            y += TimelineH;
        }
        for (var i = 0; i < _detail.Lines.Count; i++, y += LineH)
            Ui.Line(g, _detail.Lines[i], Ui.FSmall, new Rect(x, y, width, LineH), i == 0 ? Ui.Text : Ui.Muted);

        var (measure, edit) = RowButtons(top, h);
        Ui.Button(g, measure, _hover == Zone.Measure, _pressed == Zone.Measure, light: true);
        Ui.Line(g, "Neu messen", Ui.FBody, measure, Ui.Ink, true, Ui.Align.Center);
        Ui.Button(g, edit, _hover == Zone.Edit, _pressed == Zone.Edit);
        Ui.Line(g, "Konto bearbeiten", Ui.FBody, edit, Ui.Text, true, Ui.Align.Center);
    }

    /// <summary>From now to the reset: usable part light, the part without quota striped.</summary>
    private static void DrawTimeline(DrawingContext g, Timeline t, double x, double y, double width)
    {
        const double h = 12, gap = 3;
        var used = t.EmptyShare >= 1 ? width : t.EmptyShare <= 0 ? 0 : Math.Max(h, width * t.EmptyShare);
        Ui.Round(g, Ui.BarFill, new Rect(x, y, used, h), h / 2);
        var rest = used == 0 ? x : x + used + gap;
        if (rest < x + width - h) Ui.Stripes(g, new Rect(rest, y, x + width - rest, h), Ui.SignalWarn, 2, 7);

        Rect At(double left, double w) => new(left, y + h + 6, w + 1, 18);
        double rw = Ui.Measure(t.Right, Ui.FSmall), lw = Ui.Measure(t.Left, Ui.FSmall), mw = Ui.Measure(t.Middle, Ui.FSmall);
        Ui.Line(g, t.Right, Ui.FSmall, At(x + width - rw, rw), Ui.Muted);
        // the forecast label sits under the point it names, but never on its neighbours
        var mx = Math.Min(x + used + gap, x + width - rw - 14 - mw);
        Ui.Line(g, t.Middle, Ui.FSmall, At(mx, mw), Ui.Warn);
        if (t.Middle.Length == 0 || x + lw + 10 <= mx) Ui.Line(g, t.Left, Ui.FSmall, At(x, lw), Ui.Muted);
    }

    // ================================================================== input

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (MaxScroll <= 0) return;
        _scrollTarget = Math.Clamp(_scrollTarget - e.Delta.Y * 62, 0, MaxScroll);
        _anim.Start();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _grab = e.GetPosition(this);
        _pressed = HitTest(_grab, out _pressedItem);
        if (_pressed == Zone.Header)
        {
            _moving = true; // engages past the drag threshold
            _moveEngaged = false;
        }
        else if (_pressed == Zone.Scrollbar)
        {
            var thumb = Thumb();
            var body = BodyRect;
            if (_grab.Y < thumb.Y || _grab.Y > thumb.Bottom)
                _scroll = _scrollTarget = Math.Clamp((_grab.Y - body.Top - thumb.Height / 2) / Math.Max(1, body.Height - thumb.Height) * MaxScroll, 0, MaxScroll);
            _dragging = true;
            _grabScroll = _scroll;
        }
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = _lastMouse = e.GetPosition(this);
        if (_moving)
        {
            if (!_moveEngaged)
            {
                if (Math.Abs(p.X - _grab.X) < 4 && Math.Abs(p.Y - _grab.Y) < 4) return;
                // dragging parks the popup: auto-pin so it survives losing the focus
                _moveEngaged = true;
                Pinned = true;
                InvalidateVisual();
            }
            if (VisualRoot is Window f)
            {
                var now = f.PointToScreen(p);
                var start = f.PointToScreen(_grab);
                f.Position += now - start;
            }
            return;
        }
        if (_dragging)
        {
            _scroll = _scrollTarget = Math.Clamp(_grabScroll + (p.Y - _grab.Y) * MaxScroll / Math.Max(1, BodyRect.Height - Thumb().Height), 0, MaxScroll);
            InvalidateVisual();
            return;
        }
        var zone = HitTest(p, out var item);
        if (zone == _hover && item == _hoverItem) return;
        _hover = zone;
        _hoverItem = item;
        Cursor = new Cursor(zone switch
        {
            Zone.Header => StandardCursorType.SizeAll,
            Zone.None or Zone.Scrollbar => StandardCursorType.Arrow,
            _ => StandardCursorType.Hand
        });
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        // On release the button is no longer "pressed" (Avalonia reports the state after the
        // event) – an IsLeftButtonPressed check would return here on every click.
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        var pressed = _pressed;
        _pressed = Zone.None;
        InvalidateVisual();
        if (_moving || _dragging)
        {
            var moved = _moving && _moveEngaged;
            _moving = _dragging = _moveEngaged = false;
            if (moved && VisualRoot is Window f) PopupMoved?.Invoke(f.Position);
            return;
        }
        var zone = HitTest(e.GetPosition(this), out var item);
        if (zone != pressed || item != _pressedItem) return;
        var id = item >= 0 ? _items[item].Row!.View.Config.Id : Guid.Empty;
        switch (zone)
        {
            case Zone.Refresh: RefreshAllClicked?.Invoke(); break;
            case Zone.Settings or Zone.Add: SettingsClicked?.Invoke(); break;
            case Zone.Pin: PinClicked?.Invoke(); break;
            case Zone.Row: Toggle(id); break;
            case Zone.Measure: MeasureClicked?.Invoke(id); break;
            case Zone.Edit: EditClicked?.Invoke(id); break;
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!IsDragging) ResetHover();
    }

    public void ResetHover()
    {
        _hover = Zone.None;
        _hoverItem = -1;
        InvalidateVisual();
    }

    // ================================================================== render harness

    internal bool IsScrollable => MaxScroll > 0;
    internal Point PinButtonPoint() => HeaderButtons(Area.Width).pin.Center;

    internal void ScrollTo(double y)
    {
        _scroll = _scrollTarget = y;
        ClampScroll();
        InvalidateVisual();
    }

    /// <summary>Middle of a row, or of a button in the opened row.</summary>
    internal Point PointOf(string account, bool measure = false, bool edit = false)
    {
        var it = _items.First(i => i.Row?.View.Config.Name == account);
        var top = HeaderH - _scroll + it.Y;
        var (m, ed) = RowButtons(top, it.H);
        return measure ? m.Center : edit ? ed.Center : new Point(60, top + RowH / 2);
    }
}
