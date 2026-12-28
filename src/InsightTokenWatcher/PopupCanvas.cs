using InsightTokenWatcher.Core;

namespace InsightTokenWatcher;

/// <summary>
/// The overview: the recommendation on top, below it one line per account in panels (gets
/// tight | fine | blocked). A click opens a row in place – timeline, reason, actions – so
/// nothing ever covers the other accounts. One owner-drawn surface with its own scrolling.
/// What is said and in which order comes from <see cref="Overview"/>; this class only draws it.
/// </summary>
internal sealed class PopupCanvas : GlassControl
{
    public const float LogicalWidth = 520;

    private const float Pad = 16, HeaderH = 126, FooterH = 36, ButtonSize = 33;
    private const float PanelPad = 7, PanelGap = 9, CaptionH = 27, RowH = 31, CellPad = 14;
    private const float NameW = 116, ValueW = 48, WhenW = 120, CellGap = 9;
    private const float LineH = 20, TimelineH = 50, OpenInset = 7;

    private enum Zone { None, Header, Pin, Refresh, Settings, Row, Measure, Edit, Add, Scrollbar }

    /// <summary>One line in the scrolling part, y relative to its top.</summary>
    private sealed record Item(int Y, int H, OverviewRow? Row, OverviewGroup? Caption);
    private sealed record Panel(int Y, int H);

    private IReadOnlyList<AccountView> _views = Array.Empty<AccountView>();
    private Overview _overview = Overview.Build(Array.Empty<AccountView>(), DateTimeOffset.UtcNow);
    private readonly List<Item> _items = new();
    private readonly List<Panel> _panels = new();
    private readonly Dictionary<Guid, DateTimeOffset> _asked = new(); // "measure now" was clicked at
    private Guid? _open;
    private RowDetail _detail = new(null, Array.Empty<string>());
    private int _contentH;

    private float _scroll, _scrollTarget;
    private readonly System.Windows.Forms.Timer _anim = new() { Interval = 15 };
    private Zone _hover, _pressed;
    private int _hoverItem = -1, _pressedItem = -1;
    private Point _lastMouse, _grab;
    private bool _moving, _moveEngaged, _dragging;
    private float _grabScroll;

    public bool Pinned { get; set; }
    public bool IsDragging => _dragging || _moving;
    public DateTime Stamp { get; private set; } = DateTime.Now;

    public event Action? RefreshAllClicked, SettingsClicked, PinClicked;
    public event Action<Guid>? MeasureClicked, EditClicked;

    /// <summary>After the user dragged the popup by its head; the new form location.</summary>
    public event Action<Point>? PopupMoved;

    /// <summary>A row was opened or closed: the popup needs another height.</summary>
    public event Action? HeightChanged;

    public PopupCanvas() => _anim.Tick += (_, _) => AnimateScroll();

    // ================================================================== data

    /// <summary>Height of the band the popup is dragged by, in pixels.</summary>
    public int TitleBandHeight => S(HeaderH);
    public int DesiredHeight => S(HeaderH) + _contentH + S(FooterH);
    public float ScrollOffset => _scroll;
    public int ContentHeight => _contentH;
    internal Overview Overview => _overview;

    public void SetData(IReadOnlyList<AccountView> views)
    {
        _views = views;
        Stamp = DateTime.Now;
        Rebuild();
    }

    /// <summary>Texts depend on the clock ("leer 18:20" → "Di 05:14"): rebuilt with every tick, not only with new data.</summary>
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
        var y = 0;
        foreach (var group in _overview.Groups)
        {
            if (y > 0) y += S(PanelGap);
            var top = y;
            y += S(PanelPad);
            _items.Add(new Item(y, S(CaptionH), null, group));
            y += S(CaptionH);
            foreach (var row in group.Rows)
            {
                var h = S(RowH) + (row.View.Config.Id == _open ? OpenExtra() : 0);
                _items.Add(new Item(y, h, row, null));
                y += h;
            }
            y += S(PanelPad);
            _panels.Add(new Panel(top, y - top));
        }
        _contentH = _views.Count == 0 ? S(ButtonSize + 14) : y;
        ClampScroll();
        if (_hover is Zone.Row or Zone.Measure or Zone.Edit) // another account may lie under the resting mouse now
            _hover = HitTest(_lastMouse, out _hoverItem);
        Invalidate();
    }

    private int OpenExtra() => S(6) + (_detail.Timeline is null ? 0 : S(TimelineH)) + _detail.Lines.Count * S(LineH) + S(10) + S(ButtonSize) + S(13);

    /// <summary>The user asked for fresh values: the rows say so until the answer is there.</summary>
    public void MarkAsked(Guid? id)
    {
        foreach (var v in _views)
            if (id is null || v.Config.Id == id)
                _asked[v.Config.Id] = DateTimeOffset.UtcNow;
        Invalidate();
    }

    public void Toggle(Guid id)
    {
        _open = _open == id ? null : id;
        Rebuild();
        HeightChanged?.Invoke();
        // the opened block must be visible, also in a popup that had to be cut to the screen height
        if (_open is not null && _items.FirstOrDefault(i => i.Row?.View.Config.Id == id) is { } item)
        {
            var body = BodyRect(ClientSize).Height;
            if (item.Y + item.H > _scroll + body) _scroll = item.Y + item.H - body;
            if (item.Y < _scroll) _scroll = item.Y;
            _scrollTarget = _scroll;
            ClampScroll();
        }
    }

    // ================================================================== geometry

    private static Rectangle BodyRect(Size sz) => new(0, S(HeaderH), sz.Width, Math.Max(0, sz.Height - S(HeaderH) - S(FooterH)));

    private float MaxScroll => Math.Max(0, _contentH - BodyRect(ClientSize).Height);

    private void ClampScroll()
    {
        _scroll = Math.Clamp(_scroll, 0, MaxScroll);
        _scrollTarget = Math.Clamp(_scrollTarget, 0, MaxScroll);
    }

    private (Rectangle pin, Rectangle refresh, Rectangle settings) HeaderButtons(int w)
    {
        int s = S(ButtonSize), y = S(20), step = s + S(7);
        var last = new Rectangle(w - S(Pad) - s, y, s, s);
        return (last with { X = last.X - 2 * step }, last with { X = last.X - step }, last);
    }

    private (Rectangle measure, Rectangle edit) RowButtons(int itemTop, int itemH)
    {
        var x = S(Pad + CellPad);
        var y = itemTop + itemH - S(13) - S(ButtonSize);
        return (new Rectangle(x, y, S(104), S(ButtonSize)), new Rectangle(x + S(112), y, S(142), S(ButtonSize)));
    }

    /// <summary>The only thing to do while there is no account.</summary>
    private static Rectangle AddButton() => new(S(Pad + 9), S(HeaderH), S(150), S(ButtonSize));

    private Rectangle Thumb()
    {
        var body = BodyRect(ClientSize);
        var h = Math.Max(S(28), (int)((float)body.Height * body.Height / Math.Max(1, _contentH)));
        var y = body.Top + (int)((body.Height - h) * (MaxScroll <= 0 ? 0 : _scroll / MaxScroll));
        var w = _hover == Zone.Scrollbar || _dragging ? S(6) : S(4);
        return new Rectangle(body.Right - S(5) - w, y, w, h);
    }

    private Zone HitTest(Point p, out int item)
    {
        item = -1;
        var (pin, refresh, settings) = HeaderButtons(ClientSize.Width);
        if (pin.Contains(p)) return Zone.Pin;
        if (refresh.Contains(p)) return Zone.Refresh;
        if (settings.Contains(p)) return Zone.Settings;
        var body = BodyRect(ClientSize);
        if (p.Y < body.Top) return Zone.Header;
        if (_views.Count == 0) return AddButton().Contains(p) ? Zone.Add : Zone.None;
        if (!body.Contains(p)) return Zone.None;
        if (MaxScroll > 0 && p.X >= body.Right - S(13)) return Zone.Scrollbar;
        if (p.X < S(Pad) || p.X >= ClientSize.Width - S(Pad)) return Zone.None;

        var top = body.Top - (int)Math.Round(_scroll);
        for (var i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            if (it.Row is null || p.Y < top + it.Y || p.Y >= top + it.Y + it.H) continue;
            item = i;
            if (it.Row.View.Config.Id != _open || p.Y < top + it.Y + S(RowH)) return Zone.Row;
            var (measure, edit) = RowButtons(top + it.Y, it.H);
            return measure.Contains(p) ? Zone.Measure : edit.Contains(p) ? Zone.Edit : Zone.None;
        }
        return Zone.None;
    }

    // ================================================================== painting

    public override void Render(Graphics g, Size sz)
    {
        var now = DateTimeOffset.UtcNow;
        Gfx.Pane(g, sz);

        var body = BodyRect(sz);
        var state = g.Save();
        g.SetClip(body);
        var top = body.Top - (int)Math.Round(_scroll);
        foreach (var p in _panels)
            Gfx.Surface(g, Theme.PanelVeil, new RectangleF(S(Pad), top + p.Y, sz.Width - 2 * S(Pad), p.H), S(12));
        for (var i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var y = top + it.Y;
            if (y > body.Bottom || y + it.H < body.Top) continue;
            if (it.Caption is not null) DrawCaption(g, it.Caption, y, sz.Width, first: i == 0);
            else DrawRow(g, it.Row!, i, y, it.H, sz.Width, now);
        }
        g.Restore(state);
        if (_views.Count == 0)
        {
            Gfx.Button(g, AddButton(), PressOf(Zone.Add), light: true);
            Gfx.Text(g, "Konto hinzufügen", Theme.FStrong, AddButton(), Theme.Ink, TextFormatFlags.HorizontalCenter);
        }

        DrawHeader(g, sz.Width);
        DrawFooter(g, sz);
        if (MaxScroll > 0)
        {
            var thumb = Thumb();
            Gfx.FillRound(g, Color.FromArgb(_hover == Zone.Scrollbar || _dragging ? 190 : 120, 255, 255, 255), thumb, thumb.Width / 2f);
        }
    }

    private void DrawHeader(Graphics g, int w)
    {
        var h = _overview.Headline;
        int x = S(Pad + 9), right = w - S(Pad);
        var (pin, refresh, settings) = HeaderButtons(w);
        Gfx.Text(g, h.Small, Theme.FBody, new Rectangle(x, S(20), pin.Left - x - S(8), S(18)), Theme.Muted);
        Gfx.Text(g, h.Big, Theme.FBig, new Rectangle(x - S(1), S(38), (h.Big.Length > 16 ? right : pin.Left) - x, S(50)), Theme.Text);
        var lead = Gfx.Measure(g, h.Lead, Theme.FStrong);
        Gfx.Text(g, h.Lead, Theme.FStrong, new Rectangle(x, S(90), lead + S(2), S(20)), Theme.OkText);
        Gfx.Text(g, h.Rest, Theme.FBody, new Rectangle(x + lead, S(90), right - x - lead, S(20)), Theme.Muted);

        DrawIcon(g, pin, Pinned ? Theme.Icon(Theme.GlyphPinned, "P") : Theme.Icon(Theme.GlyphPin, "P"), Zone.Pin, Pinned);
        DrawIcon(g, refresh, Theme.Icon(Theme.GlyphRefresh, "R"), Zone.Refresh);
        DrawIcon(g, settings, Theme.Icon(Theme.GlyphSettings, "S"), Zone.Settings);
    }

    private Gfx.Press PressOf(Zone zone) => _hover != zone ? Gfx.Press.Normal : _pressed == zone ? Gfx.Press.Down : Gfx.Press.Hover;

    private void DrawIcon(Graphics g, Rectangle r, string glyph, Zone zone, bool on = false)
    {
        Gfx.Button(g, r, PressOf(zone), lime: on);
        Gfx.Text(g, glyph, Theme.FIcon, r, on ? Theme.Ink : Theme.Text, TextFormatFlags.HorizontalCenter);
    }

    private void DrawFooter(Graphics g, Size sz)
    {
        var r = new Rectangle(S(Pad + 9), sz.Height - S(FooterH), sz.Width - 2 * S(Pad + 9), S(FooterH));
        var hint = _hover switch
        {
            Zone.Header or Zone.Pin when Pinned => "Angeheftet, der Pin löst das Fenster",
            Zone.Pin => "Anheften: das Fenster bleibt offen",
            Zone.Refresh => "Alle Konten jetzt messen",
            Zone.Settings => "Einstellungen",
            Zone.Header => "Ziehen verschiebt das Fenster",
            _ when _views.Count == 0 => "Schlüssel und Tokens bleiben verschlüsselt auf diesem PC",
            Zone.Row => _hoverItem >= 0 && _items[_hoverItem].Row?.View.Config.Id == _open ? "Klick schließt die Einzelheiten" : "Klick zeigt Einzelheiten",
            _ => "Werte zeigen, was noch frei ist"
        };
        Gfx.Text(g, hint, Theme.FTiny, r, Theme.Muted);
        if (_views.Count > 0) Gfx.Text(g, $"Stand {Stamp:HH:mm}", Theme.FTiny, r, Theme.Muted, TextFormatFlags.Right);
    }

    /// <summary>Column positions: name | bar | value | model | when.</summary>
    private (int name, int bar, int barW, int value, int model, int when) Columns(int w)
    {
        int left = S(Pad + CellPad), right = w - S(Pad + CellPad), gap = S(CellGap);
        var when = right - S(WhenW);
        var model = _overview.ModelScope is null ? when : when - gap - S(ValueW);
        var value = model - gap - S(ValueW);
        var bar = left + S(NameW) + gap;
        return (left, bar, value - gap - bar, value, model, when);
    }

    private void DrawCaption(Graphics g, OverviewGroup group, int y, int w, bool first)
    {
        var c = Columns(w);
        Gfx.Text(g, group.Title, Theme.FStrong, new Rectangle(c.name, y, c.value - c.name, S(CaptionH)), Theme.Text);
        if (!first || group.Rows.All(r => r.IsBalance || r.Value.Length == 0)) return;
        Gfx.Text(g, "Woche", Theme.FTiny, new Rectangle(c.value, y, S(ValueW), S(CaptionH)), Theme.Muted, TextFormatFlags.Right);
        if (_overview.ModelScope is { } scope)
            Gfx.Text(g, scope, Theme.FTiny, new Rectangle(c.model, y, S(ValueW), S(CaptionH)), Theme.Muted, TextFormatFlags.Right);
    }

    private void DrawRow(Graphics g, OverviewRow row, int index, int y, int h, int w, DateTimeOffset now)
    {
        var id = row.View.Config.Id;
        var open = id == _open;
        var hover = _hover == Zone.Row && _hoverItem == index;
        var line = new RectangleF(S(Pad + OpenInset), y, w - 2 * S(Pad + OpenInset), h);
        if (open) Gfx.Surface(g, Theme.OpenVeil, line with { Y = y + S(1), Height = h - S(4) }, S(10));
        if (hover) Gfx.FillRound(g, Theme.HoverVeil, line with { Y = y + S(1), Height = S(RowH) - S(2) }, S(8));

        var c = Columns(w);
        var tight = row.State == RowState.Tight;
        var blocked = row.State == RowState.Blocked;
        var quiet = row.Greyed ? Theme.Greyed : Theme.Muted;
        var strong = row.Greyed || row.Old && !blocked ? Theme.Greyed : Theme.Text;
        Rectangle Cell(int x, int width) => new(x, y, width, S(RowH));

        Gfx.Text(g, row.View.Config.Name, Theme.FStrong, Cell(c.name, S(NameW)), strong);
        var measuring = _asked.ContainsKey(id);
        if (row.IsBalance)
        {
            Gfx.Text(g, row.Value, Theme.FStrong, Cell(c.bar, c.value + S(ValueW) - c.bar), blocked ? Theme.Bad : strong, TextFormatFlags.Right);
        }
        else if (row.Free is { } free)
        {
            var bar = new RectangleF(c.bar, y + (S(RowH) - S(8)) / 2f, c.barW, S(8));
            if (measuring)
                Gfx.Stripes(g, bar, bar.Height / 2, Color.FromArgb(150, 255, 255, 255), S(3), S(9));
            else
                Gfx.Bar(g, bar, free, row.Greyed || row.Old ? Theme.GreyFill : tight ? Theme.WarnFill : Theme.BarFill);
            Gfx.Text(g, row.Value, Theme.FStrong, Cell(c.value, S(ValueW)), free <= 0 && !row.Greyed ? Theme.Bad : strong, TextFormatFlags.Right);
        }
        if (row.ModelValue.Length > 0)
            Gfx.Text(g, row.ModelValue, Theme.FSmall, Cell(c.model, S(ValueW)), row.ModelFree <= 0 && !row.Greyed ? Theme.Bad : quiet, TextFormatFlags.Right);
        Gfx.Text(g, measuring ? "misst …" : row.When, Theme.FSmall, Cell(c.when, S(WhenW)),
            measuring ? Theme.Muted : tight || row.State == RowState.Unmeasured && !row.Greyed ? Theme.Warn : quiet, TextFormatFlags.Right);

        if (open) DrawDetail(g, y, h, w);
    }

    private void DrawDetail(Graphics g, int top, int h, int w)
    {
        int x = S(Pad + CellPad), width = w - 2 * x, y = top + S(RowH) + S(6);
        if (_detail.Timeline is { } t)
        {
            DrawTimeline(g, t, x, y, width);
            y += S(TimelineH);
        }
        for (var i = 0; i < _detail.Lines.Count; i++, y += S(LineH))
            Gfx.Text(g, _detail.Lines[i], Theme.FBody, new Rectangle(x, y, width, S(LineH)), i == 0 ? Theme.Text : Theme.Muted);

        var (measure, edit) = RowButtons(top, h);
        Gfx.Button(g, measure, PressOf(Zone.Measure), light: true);
        Gfx.Text(g, "Neu messen", Theme.FStrong, measure, Theme.Ink, TextFormatFlags.HorizontalCenter);
        Gfx.Button(g, edit, PressOf(Zone.Edit));
        Gfx.Text(g, "Konto bearbeiten", Theme.FStrong, edit, Theme.Text, TextFormatFlags.HorizontalCenter);
    }

    /// <summary>From now to the reset: usable part light, the part without quota striped.</summary>
    private static void DrawTimeline(Graphics g, Timeline t, int x, int y, int width)
    {
        int h = S(12), gap = S(3);
        var used = t.EmptyShare >= 1 ? width : (int)(width * t.EmptyShare);
        if (t.EmptyShare > 0) used = Math.Max(used, h);
        if (used > 0) Gfx.FillRound(g, Theme.BarFill, new RectangleF(x, y, used, h), h / 2f);
        var rest = used == 0 ? x : x + used + gap;
        if (rest < x + width - h) Gfx.Stripes(g, new RectangleF(rest, y, x + width - rest, h), h / 2f, Theme.SignalWarn, S(2), S(7));

        var ly = y + h + S(6);
        var rw = Gfx.Measure(g, t.Right, Theme.FSmall);
        var lw = Gfx.Measure(g, t.Left, Theme.FSmall);
        Gfx.Text(g, t.Right, Theme.FSmall, new Rectangle(x + width - rw, ly, rw + S(1), S(18)), Theme.Muted);
        // the forecast label sits under the point it names, but never on its neighbours
        var mx = x + used + gap;
        if (t.Middle.Length > 0)
        {
            var mw = Gfx.Measure(g, t.Middle, Theme.FSmall);
            mx = Math.Min(mx, x + width - rw - S(14) - mw);
            Gfx.Text(g, t.Middle, Theme.FSmall, new Rectangle(mx, ly, mw + S(1), S(18)), Theme.Warn);
        }
        if (t.Middle.Length == 0 || x + lw + S(10) <= mx)
            Gfx.Text(g, t.Left, Theme.FSmall, new Rectangle(x, ly, lw + S(1), S(18)), Theme.Muted);
    }

    // ================================================================== input

    private void AnimateScroll()
    {
        var d = _scrollTarget - _scroll;
        _scroll += d * 0.3f;
        if (Math.Abs(d) < 0.6f)
        {
            _scroll = _scrollTarget;
            _anim.Stop();
        }
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (MaxScroll <= 0) return;
        _scrollTarget = Math.Clamp(_scrollTarget - e.Delta / 120f * S(62), 0, MaxScroll);
        _anim.Start();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _pressed = HitTest(e.Location, out _pressedItem);
        _grab = e.Location;
        if (_pressed == Zone.Header)
        {
            _moving = true; // engages past the drag threshold
            _moveEngaged = false;
        }
        else if (_pressed == Zone.Scrollbar)
        {
            var thumb = Thumb();
            if (!thumb.Contains(thumb.X, e.Y))
            {
                var body = BodyRect(ClientSize);
                _scroll = _scrollTarget = Math.Clamp((e.Y - body.Top - thumb.Height / 2f) / Math.Max(1f, body.Height - thumb.Height) * MaxScroll, 0, MaxScroll);
            }
            _dragging = true;
            _grabScroll = _scroll;
        }
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _lastMouse = e.Location;
        if (_moving)
        {
            if (!_moveEngaged)
            {
                var sz = SystemInformation.DragSize;
                if (Math.Abs(e.X - _grab.X) < sz.Width && Math.Abs(e.Y - _grab.Y) < sz.Height) return;
                // dragging parks the popup: auto-pin so it survives the mouse leaving
                _moveEngaged = true;
                Pinned = true;
                Invalidate();
            }
            if (FindForm() is { } f) f.Location = new Point(Cursor.Position.X - _grab.X, Cursor.Position.Y - _grab.Y);
            Cursor = Cursors.SizeAll;
            return;
        }
        if (_dragging)
        {
            var body = BodyRect(ClientSize);
            _scroll = _scrollTarget = Math.Clamp(_grabScroll + (e.Y - _grab.Y) * MaxScroll / Math.Max(1f, body.Height - Thumb().Height), 0, MaxScroll);
            Invalidate();
            return;
        }
        var zone = HitTest(e.Location, out var item);
        if (zone == _hover && item == _hoverItem) return;
        _hover = zone;
        _hoverItem = item;
        Cursor = zone switch
        {
            Zone.Header => Cursors.SizeAll,
            Zone.None or Zone.Scrollbar => Cursors.Default,
            _ => Cursors.Hand
        };
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;
        var pressed = _pressed;
        _pressed = Zone.None;
        Invalidate();
        if (_moving || _dragging)
        {
            var moved = _moving && _moveEngaged;
            _moving = _dragging = _moveEngaged = false;
            if (moved && FindForm() is { } f) PopupMoved?.Invoke(f.Location);
            return;
        }
        var zone = HitTest(e.Location, out var item);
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

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        ResetHover();
    }

    public void ResetHover()
    {
        _hover = Zone.None;
        _hoverItem = -1;
        Invalidate();
    }

    /// <summary>The popup was closed: it opens again with all rows closed.</summary>
    public void CloseRow()
    {
        _open = null;
        _scroll = _scrollTarget = 0;
        Rebuild();
    }

    // ================================================================== render harness

    /// <summary>Jump to a scroll offset.</summary>
    internal void ScrollTo(float y)
    {
        _scroll = _scrollTarget = y;
        ClampScroll();
    }

    /// <summary>Click at a client point through the real mouse path.</summary>
    internal void SimulateClick(Point p)
    {
        OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, p.X, p.Y, 0));
        OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0));
        OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0));
    }

    internal void SimulateHover(Point p) => OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, p.X, p.Y, 0));

    /// <summary>Middle of a row, or of a button in the opened row.</summary>
    internal Point PointOf(string account, bool measure = false, bool edit = false)
    {
        var it = _items.First(i => i.Row?.View.Config.Name == account);
        var top = S(HeaderH) - (int)_scroll + it.Y;
        var (m, ed) = RowButtons(top, it.H);
        var r = measure ? m : edit ? ed : new Rectangle(S(60), top, 2, S(RowH));
        return new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _anim.Dispose();
        base.Dispose(disposing);
    }
}
