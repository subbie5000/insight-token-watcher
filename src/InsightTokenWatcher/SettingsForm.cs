using System.Runtime.InteropServices;
using Microsoft.Win32;
using InsightTokenWatcher.Core;

namespace InsightTokenWatcher;

/// <summary>What the settings need from the running app.</summary>
internal interface ISettingsHost
{
    ConfigStore Store { get; }
    void ReloadAccounts();
    void ApplyGlass();
}

/// <summary>Settings: accounts on the left, the chosen one on the right, options for the whole app
/// below. Options apply at once, an account is stored with "Speichern".</summary>
internal sealed class SettingsForm : GlassForm
{
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

    private const string AppTitle = "Insight Token Watcher";
    private static readonly int[] PollSeconds = { 30, 60, 120, 300, 600, 900, 1800, 3600 };
    private static readonly int[] ForecastMinutes = { 30, 60, 120, 240, 480 };

    private readonly ISettingsHost _host;
    private readonly SettingsView _view = new() { Dock = DockStyle.Fill };
    private readonly GlassButton _close = new() { Glyph = Theme.Icon(Theme.GlyphClose, "X"), Text = "Schließen" };
    private readonly GlassList _list = new();
    private readonly GlassButton _add = new() { Text = "Konto hinzufügen" };

    private readonly GlassToggle _active = new() { Text = "Aktiv" };
    private readonly GlassField _name = new(), _key = new(), _model = new(), _url = new();
    private readonly GlassSelect _provider = new(), _auth = new(), _poll = new();
    private readonly GlassButton _save = new() { Text = "Speichern", Primary = true };
    private readonly GlassButton _test = new() { Text = "Verbindung testen" };
    private readonly GlassButton _remove = new() { Text = "Entfernen", Ink = Theme.Bad };

    private readonly GlassToggle _warn = new() { Text = "Warnen, wenn ein Konto knapp wird" };
    private readonly GlassToggle _autostart = new() { Text = "Mit Windows starten" };
    private readonly GlassToggle _glass = new() { Text = "Glas-Hintergrund" };
    private readonly GlassSelect _forecast = new();

    private List<AccountConfig> _accounts = new();
    private AccountConfig _draft = new();   // copy: only a successful save may change the stored object
    private bool _isNew, _loading, _confirmRemove;
    private List<int> _pollChoices = new();

    public SettingsForm(ISettingsHost host)
    {
        _host = host;
        Text = AppTitle + ", Einstellungen";
        KeyPreview = true;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { /* cosmetic */ }
        ClientSize = new Size(S(800), S(658));
        Controls.Add(_view);
        _view.Controls.AddRange(new Control[]
        {
            _list, _add, _name, _provider, _auth, _key, _model, _poll, _url, _active, _save, _test, _remove,
            _warn, _glass, _autostart, _forecast, _close
        });
        for (var i = 0; i < _view.Controls.Count; i++) _view.Controls[i].TabIndex = i;
        foreach (var (field, label) in new[] { (_name, "Name"), (_key, "Schlüssel"), (_model, "Modell"), (_url, "Basis-URL") })
            field.Box.AccessibleName = label;
        _provider.AccessibleName = "Anbieter";
        _auth.AccessibleName = "Zugang";
        _poll.AccessibleName = "Abfrage";
        _forecast.AccessibleName = "Prognose aus";
        _key.Box.UseSystemPasswordChar = true;

        _list.SetBounds(S(23), S(68), S(202), S(414));
        _add.SetBounds(S(23), S(491), S(202), S(33));
        _close.SetBounds(S(751), S(16), S(33), S(33));
        _warn.SetBounds(S(36), S(558), S(344), S(34));
        _autostart.SetBounds(S(36), S(596), S(344), S(34));
        _glass.SetBounds(S(420), S(558), S(344), S(34));
        _forecast.SetBounds(S(584), S(597), S(180), S(33));

        _view.HeaderPressed += () =>
        {
            ReleaseCapture();
            SendMessage(Handle, 0xA1, 2, 0); // WM_NCLBUTTONDOWN on the caption: Windows moves the window
        };
        _close.Click += (_, _) => Close();
        _list.Picking = i =>
        {
            if (!MayLeave()) return false;
            Edit(_accounts[i], isNew: false);
            return true;
        };
        _add.Click += (_, _) =>
        {
            if (!MayLeave()) return;
            _list.Load(ListLines(), -1);
            Edit(new AccountConfig { Provider = ProviderKind.Anthropic }, isNew: true);
            _name.Box.Focus();
        };
        _provider.Load(Enum.GetValues<ProviderKind>().Select(ProviderInfo.DisplayName), 0);
        _provider.Changed += () =>
        {
            if (_isNew) LoadPoll(ProviderInfo.DefaultPollSeconds((ProviderKind)_provider.Index)); // info-only pings rarely
            ArrangeFields();
            FieldChanged();
        };
        _auth.Load(new[] { "API-Schlüssel", "OAuth-Token" }, 0);
        _auth.Changed += FieldChanged;
        _poll.Changed += FieldChanged;
        _active.Toggled += FieldChanged;
        foreach (var f in new[] { _name, _key, _model, _url }) f.Box.TextChanged += (_, _) => FieldChanged();
        _save.Click += (_, _) => Save();
        _test.Click += async (_, _) => await TestAsync();
        _remove.Click += (_, _) => Remove();

        var s = host.Store.Settings;
        _warn.Checked = s.ShowCritBalloons;
        _autostart.Checked = IsAutostart();
        _glass.Checked = s.Glass && Glass.Supported;
        _glass.Enabled = Glass.Supported;
        if (!Glass.Supported) _glass.Text = "Glas-Hintergrund (braucht Windows 11)";
        var minutes = ForecastMinutes.Contains(s.BurnWindowMinutes) ? ForecastMinutes : ForecastMinutes.Append(s.BurnWindowMinutes).Order().ToArray();
        _forecast.Load(minutes.Select(m => m < 120 ? $"letzten {m} Minuten" : $"letzten {m / 60} Stunden"), Array.IndexOf(minutes, s.BurnWindowMinutes));
        _warn.Toggled += () => Store(x => x.ShowCritBalloons = _warn.Checked);
        _glass.Toggled += () =>
        {
            if (Store(x => x.Glass = _glass.Checked)) BeginInvoke(_host.ApplyGlass); // rebuilds this window: not inside its own click
        };
        _autostart.Toggled += () =>
        {
            if (SetAutostart(_autostart.Checked)) Store(x => x.Autostart = _autostart.Checked);
            else _autostart.Checked = IsAutostart();
        };
        _forecast.Changed += () =>
        {
            if (Store(x => x.BurnWindowMinutes = minutes[_forecast.Index])) _host.ReloadAccounts();
        };
        // the exe may have moved since the entry was written: point it here again
        if (s.Autostart && _autostart.Checked) SetAutostart(true);

        ReloadList(null);
    }

    private static int S(float v) => Theme.S(v);

    /// <summary>Centred on the screen with the mouse; opens on the given account.</summary>
    public void Open(Guid? account = null)
    {
        if (!Visible)
        {
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(wa.X + (wa.Width - Width) / 2, Math.Max(wa.Y, wa.Y + (wa.Height - Height) / 2));
            AdaptGlass(around: false);
            Show();
        }
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (account is { } id && (_isNew || _draft.Id != id) && MayLeave()) ReloadList(id);
    }

    // ================================================================== account form

    private IEnumerable<(string, string, bool)> ListLines() => _accounts.Select(a =>
        (a.Name, !a.Enabled ? "aus" : string.IsNullOrEmpty(_host.Store.PlainKey(a)) ? "kein Schlüssel" : "", !a.Enabled));

    private void ReloadList(Guid? select)
    {
        _accounts = _host.Store.Accounts
            .OrderBy(a => Array.IndexOf(PollingEngine.DisplayOrder, a.Provider) is var i && i < 0 ? int.MaxValue : i)
            .ThenBy(a => a.Name, AccountSort.NaturalOrder).ToList();
        var index = Math.Max(0, _accounts.FindIndex(a => a.Id == select));
        _list.Load(ListLines(), _accounts.Count == 0 ? -1 : index);
        if (_accounts.Count == 0) Edit(new AccountConfig { Provider = ProviderKind.Anthropic }, isNew: true);
        else Edit(_accounts[index], isNew: false);
    }

    private void Edit(AccountConfig acc, bool isNew)
    {
        _loading = true;
        _draft = acc.Clone();
        _isNew = isNew;
        _name.Box.Text = acc.Name;
        _name.Box.PlaceholderText = "zum Beispiel Claude privat";
        _provider.Load(_provider.Options.ToList(), (int)acc.Provider);
        _auth.Load(_auth.Options.ToList(), (int)acc.Auth);
        _key.Box.Text = "";
        _key.Box.PlaceholderText = isNew || string.IsNullOrEmpty(_host.Store.PlainKey(acc)) ? "Schlüssel oder Token einfügen" : "gespeichert, zum Ersetzen hier einfügen";
        _model.Box.Text = acc.Model;
        _url.Box.Text = acc.BaseUrlOverride ?? "";
        _active.Checked = acc.Enabled;
        LoadPoll(isNew ? ProviderInfo.DefaultPollSeconds(acc.Provider) : acc.PollSeconds);
        _loading = false;
        _view.Heading = isNew ? "Neues Konto" : acc.Name;
        ArrangeFields();
        SetStatus(acc.Source == ConfigImporter.ImportSource ? "Dieses Konto wird per Import verwaltet." : "", Theme.Muted);
        FieldChanged();
    }

    private void LoadPoll(int seconds)
    {
        _pollChoices = PollSeconds.Append(seconds).Distinct().Order().ToList();
        _poll.Load(_pollChoices.Select(p => p <= 60 || p % 60 != 0 ? $"alle {p} Sekunden" : $"alle {p / 60} Minuten"), _pollChoices.IndexOf(seconds));
    }

    /// <summary>Only the fields the provider needs, without gaps.</summary>
    private void ArrangeFields()
    {
        var kind = (ProviderKind)_provider.Index;
        var anthropic = kind == ProviderKind.Anthropic;
        var needsModel = anthropic || kind is ProviderKind.GenericOpenAi or ProviderKind.Groq or ProviderKind.Mistral
            or ProviderKind.Xai or ProviderKind.Cerebras;
        _model.Box.PlaceholderText = anthropic ? "Standard (Haiku)" : "Modell für die Messung, Pflichtfeld";
        _url.Box.PlaceholderText = ProviderInfo.BaseUrlHint(kind).Replace(" · Modell (Ping) setzen!", "");
        var rows = new List<(string label, Control field)> { ("Name", _name), ("Anbieter", _provider) };
        if (anthropic) rows.Add(("Zugang", _auth));
        rows.Add(("Schlüssel", _key));
        if (needsModel) rows.Add(("Modell", _model));
        rows.Add(("Abfrage", _poll));
        rows.Add(("Basis-URL", _url));
        _auth.Visible = anthropic;
        _model.Visible = needsModel;
        _view.Labels = rows.Select((r, i) => (r.label, new Rectangle(S(262), S(118) + i * S(41), S(96), S(34)))).ToList();
        for (var i = 0; i < rows.Count; i++) rows[i].field.SetBounds(S(362), S(118) + i * S(41), S(402), S(34));
        _active.SetBounds(S(654), S(74), S(110), S(30));
        _save.SetBounds(S(362), S(487), S(108), S(33));
        _test.SetBounds(S(478), S(487), S(150), S(33));
        _remove.SetBounds(S(640), S(487), S(124), S(33));
        _view.Invalidate();
    }

    private AccountConfig Current()
    {
        var c = _draft.Clone();
        c.Name = _name.Box.Text.Trim();
        c.Provider = (ProviderKind)_provider.Index;
        c.Auth = (AuthKind)_auth.Index;
        c.BaseUrlOverride = string.IsNullOrWhiteSpace(_url.Box.Text) ? null : _url.Box.Text.Trim();
        c.Model = _model.Box.Text.Trim();
        c.PollSeconds = _pollChoices[_poll.Index];
        c.Enabled = _active.Checked;
        return c;
    }

    private bool Dirty
    {
        get
        {
            var c = Current();
            return _key.Box.Text.Trim().Length > 0 || c.Name != _draft.Name || c.Provider != _draft.Provider || c.Auth != _draft.Auth ||
                   c.BaseUrlOverride != _draft.BaseUrlOverride || c.Model != _draft.Model || c.Enabled != _draft.Enabled ||
                   !_isNew && c.PollSeconds != _draft.PollSeconds;
        }
    }

    private void FieldChanged()
    {
        if (_loading) return;
        _save.Enabled = Dirty;
        _confirmRemove = false;
        _remove.Text = _isNew ? "Verwerfen" : "Entfernen";
        _remove.Enabled = !_isNew || _accounts.Count > 0;
    }

    /// <summary>Unsaved input: ask before it is lost. True = go ahead.</summary>
    private bool MayLeave()
    {
        if (!Dirty) return true;
        var name = _name.Box.Text.Trim();
        var answer = MessageBox.Show(this, $"Änderungen an „{(name.Length > 0 ? name : "Neues Konto")}“ speichern?", AppTitle,
            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        return answer == DialogResult.No || answer == DialogResult.Yes && Save();
    }

    internal bool Save()
    {
        var c = Current();
        var key = _key.Box.Text.Trim();
        if (c.Name.Length == 0) return Refuse("Der Name fehlt.", _name.Box);
        if (_isNew && key.Length == 0) return Refuse("Der Schlüssel fehlt.", _key.Box);
        if (!TryStore(() => _host.Store.UpsertAccount(c, key.Length == 0 ? null : key))) return false; // null keeps the stored key
        ReloadList(c.Id);
        SetStatus(c.Enabled ? "Gespeichert." : "Gespeichert, das Konto ist ausgeschaltet.", Theme.OkText);
        _host.ReloadAccounts();
        return true;
    }

    private bool Refuse(string why, Control field)
    {
        SetStatus(why, Theme.Bad);
        field.Focus();
        return false;
    }

    private void Remove()
    {
        if (_isNew)
        {
            ReloadList(null);
            return;
        }
        if (!_confirmRemove) // second click on the same button confirms
        {
            _confirmRemove = true;
            _remove.Text = "Ja, entfernen";
            SetStatus($"„{_draft.Name}“ und der gespeicherte Schlüssel werden gelöscht.", Theme.Warn);
            return;
        }
        if (!TryStore(() => _host.Store.RemoveAccount(_draft.Id))) return;
        ReloadList(null);
        _host.ReloadAccounts();
    }

    private async Task TestAsync()
    {
        var c = Current();
        var key = _key.Box.Text.Trim();
        if (key.Length == 0) key = _host.Store.PlainKey(_draft);
        if (string.IsNullOrEmpty(key))
        {
            Refuse("Der Schlüssel fehlt.", _key.Box);
            return;
        }
        _test.Enabled = false;
        SetStatus("Verbindung wird geprüft …", Theme.Muted);
        string text;
        var ok = false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
            var snap = await ProviderInfo.Poller(c.Provider).PollAsync(c, key, http, default);
            ok = snap.Ok;
            text = ok ? "Verbindung geprüft. " + Overview.Summary(snap) : Overview.ShortError(snap.Error);
        }
        catch (Exception ex)
        {
            text = Overview.ShortError(ex.Message);
        }
        if (IsDisposed) return; // closed during the (up to 25 s) test
        _test.Enabled = true;
        if (_draft.Id == c.Id) SetStatus(text, ok ? Theme.OkText : Theme.Bad);
    }

    private void SetStatus(string text, Color color)
    {
        _view.Status = (text, color);
        _view.Invalidate();
    }

    // ================================================================== app options

    /// <summary>Applied on top of the latest file – an import may have replaced it meanwhile.</summary>
    private bool Store(Action<AppSettings> change) => TryStore(() => _host.Store.UpdateSettings(change));

    private bool TryStore(Action save)
    {
        try
        {
            save();
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("Speichern fehlgeschlagen: " + ex.Message, Theme.Bad);
            return false;
        }
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AutostartValue = "InsightTokenWatcher", LegacyAutostartValue = "TokenWatch";

    private static bool IsAutostart()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
        return new[] { AutostartValue, LegacyAutostartValue }.Any(name => key?.GetValue(name) is string s &&
            s.Trim('"').Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Writes/removes the Run entry; true when the registry now matches <paramref name="on"/>.</summary>
    private bool SetAutostart(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (key is null) return false;
            key.DeleteValue(LegacyAutostartValue, false); // renamed with the app
            if (on) key.SetValue(AutostartValue, $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue(AutostartValue, false);
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("Autostart: " + ex.Message, Theme.Bad);
            return false;
        }
    }

    // ================================================================== window

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Close();
            return true;
        }
        if (keyData == Keys.Enter && ActiveControl is TextBox or GlassField && _save.Enabled)
        {
            Save();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !MayLeave()) e.Cancel = true;
        base.OnFormClosing(e);
    }

    // ================================================================== self-test and render harness

    internal SettingsView View => _view;
    internal GlassToggle ActiveToggle => _active;
    internal void Select(Guid id) => ReloadList(id);

    /// <summary>Glass probe: text through the real key messages, with a part of it selected.</summary>
    internal void DemoTyping(bool select)
    {
        _name.Box.Focus(); // focus inside this thread only – the user's foreground window keeps the keyboard
        _name.Box.Select(_name.Box.TextLength, 0);
        foreach (var c in " Büro") SendMessage(_name.Box.Handle, 0x102, c, 0);
        if (select) SendMessage(_name.Box.Handle, 0xB1, 10, 15);
        else _name.Box.HoldCaret();
        _key.Box.Text = "demo-key";
        _view.Status = ("Verbindung geprüft. 5 h 88 % frei, Woche 0 % frei", Theme.OkText);
        _view.Invalidate();
    }

    /// <summary>The surface below the widgets: panes, headings, labels and the status line.</summary>
    internal sealed class SettingsView : GlassControl
    {
        public string Heading = "";
        public List<(string label, Rectangle at)> Labels = new();
        public (string text, Color color) Status = ("", Theme.Muted);
        public event Action? HeaderPressed;

        protected override void RenderBackdrop(Graphics g, Size sz)
        {
            Gfx.Pane(g, sz);
            Gfx.Surface(g, Theme.PanelVeil, new RectangleF(S(16), S(61), S(216), S(470)), S(12));
            Gfx.Surface(g, Theme.PanelVeil, new RectangleF(S(242), S(61), S(542), S(470)), S(12));
            Gfx.Surface(g, Theme.PanelVeil, new RectangleF(S(16), S(541), S(768), S(101)), S(12));
        }

        public override void Render(Graphics g, Size sz)
        {
            RenderBackdrop(g, sz);
            Gfx.Text(g, "Einstellungen", Theme.FTitle, new Rectangle(S(26), S(16), S(400), S(33)), Theme.Text);
            Gfx.Text(g, Heading, Theme.FHeading, new Rectangle(S(262), S(72), S(380), S(34)), Theme.Text);
            foreach (var (label, at) in Labels) Gfx.Text(g, label, Theme.FBody, at, Theme.Muted);
            TextRenderer.DrawText(g, Status.text, Theme.FBody, new Rectangle(S(362), S(438), S(402), S(40)), Status.color,
                TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            Gfx.Text(g, "Prognose aus den", Theme.FBody, new Rectangle(S(420), S(596), S(160), S(34)), Theme.Text);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && e.Y < S(58)) HeaderPressed?.Invoke();
        }
    }
}
