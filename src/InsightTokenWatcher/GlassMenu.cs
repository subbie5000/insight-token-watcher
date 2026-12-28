namespace InsightTokenWatcher;

/// <summary>Popup menu in the glass look: tray menu and the lists of the select fields.
/// Closes on a choice, on Escape and as soon as another window gets the focus.</summary>
internal sealed class GlassMenu : GlassForm
{
    /// <param name="Text">null = separator line.</param>
    public sealed record Item(string? Text, Action? Run = null, bool Checked = false);

    private const float Pad = 7, ItemH = 34, LineH = 13;
    private readonly View _view;

    internal GlassMenu(IReadOnlyList<Item> items, int width)
    {
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        _view = new View(items, Close) { Dock = DockStyle.Fill };
        Controls.Add(_view);
        using var g = Graphics.FromHwnd(IntPtr.Zero);
        var text = items.Max(i => i.Text is null ? 0 : Gfx.Measure(g, i.Text, Theme.FBody));
        var check = items.Any(i => i.Checked) ? Theme.S(24) : 0;
        Size = new Size(Math.Max(width, text + check + Theme.S(2 * Pad + 26)), _view.ContentHeight);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
            return cp;
        }
    }

    /// <summary>Opens below <paramref name="anchor"/> (above it when there is no room) and never leaves the screen.</summary>
    public static GlassMenu Open(IReadOnlyList<Item> items, Rectangle anchor, int width = 0)
    {
        var menu = new GlassMenu(items, width);
        var wa = Screen.FromRectangle(anchor).WorkingArea;
        var gap = Theme.S(4);
        var y = anchor.Bottom + gap + menu.Height <= wa.Bottom ? anchor.Bottom + gap : anchor.Top - gap - menu.Height;
        menu.Location = new Point(Math.Clamp(anchor.Left, wa.Left, Math.Max(wa.Left, wa.Right - menu.Width)),
            Math.Clamp(y, wa.Top, Math.Max(wa.Top, wa.Bottom - menu.Height)));
        menu.AdaptGlass(around: false);
        menu.Show();
        menu.Activate();
        return menu;
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!IsDisposed && !Disposing) BeginInvoke(Close);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) => _view.Key(keyData) || base.ProcessCmdKey(ref msg, keyData);

    /// <summary>The drawn content (also used by the render harness).</summary>
    internal sealed class View : GlassControl
    {
        private readonly IReadOnlyList<Item> _items;
        private readonly Action _close;
        private int _hot;

        public View(IReadOnlyList<Item> items, Action close, int hot = -1)
        {
            _items = items;
            _close = close;
            _hot = hot >= 0 ? hot : items.ToList().FindIndex(i => i.Checked);
        }

        public int ContentHeight => S(2 * Pad) + _items.Sum(HeightOf);
        private static int HeightOf(Item i) => S(i.Text is null ? LineH : ItemH);

        public override void Render(Graphics g, Size sz)
        {
            Gfx.Pane(g, sz);
            var check = _items.Any(i => i.Checked) ? S(24) : 0;
            var y = S(Pad);
            for (var i = 0; i < _items.Count; i++)
            {
                var item = _items[i];
                var h = HeightOf(item);
                if (item.Text is null)
                {
                    using var pen = new Pen(Theme.Edge);
                    g.DrawLine(pen, S(Pad + 9), y + h / 2, sz.Width - S(Pad + 9), y + h / 2);
                }
                else
                {
                    var r = new Rectangle(S(Pad), y, sz.Width - 2 * S(Pad), h);
                    if (i == _hot) Gfx.Surface(g, Theme.SelectVeil, r, S(8));
                    if (item.Checked)
                        Gfx.Text(g, Theme.Icon(Theme.GlyphCheck, "•"), Theme.FIconSmall, new Rectangle(r.X + S(11), y, S(16), h), Theme.OkText);
                    Gfx.Text(g, item.Text, Theme.FBody, new Rectangle(r.X + S(12) + check, y, r.Width - S(18) - check, h), Theme.Text);
                }
                y += h;
            }
        }

        private int At(int py)
        {
            var y = S(Pad);
            for (var i = 0; i < _items.Count; i++)
            {
                var h = HeightOf(_items[i]);
                if (py >= y && py < y + h) return _items[i].Text is null ? -1 : i;
                y += h;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var i = At(e.Y);
            if (i < 0 || i == _hot) return;
            _hot = i;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Choose(At(e.Y));
        }

        private void Choose(int i)
        {
            if (i < 0 || i >= _items.Count) return;
            _close();
            _items[i].Run?.Invoke();
        }

        public bool Key(Keys key)
        {
            switch (key)
            {
                case Keys.Escape: _close(); return true;
                case Keys.Enter or Keys.Space: Choose(_hot); return true;
                case Keys.Up or Keys.Down:
                    var step = key == Keys.Down ? 1 : -1;
                    var i = _hot;
                    for (var n = 0; n < _items.Count; n++)
                    {
                        i = (i + step + _items.Count) % _items.Count;
                        if (_items[i].Text is not null) break;
                    }
                    _hot = i;
                    Invalidate();
                    return true;
                default: return false;
            }
        }
    }
}
