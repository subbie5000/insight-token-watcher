using InsightTokenWatcher.Core;

namespace InsightTokenWatcher;

internal sealed class TrayAppContext : ApplicationContext, ISettingsHost
{
    private readonly ConfigStore _store = new();
    private readonly PollingEngine _engine = new();
    private readonly NotifyIcon _tray;
    private readonly PopupForm _popup;
    private readonly SynchronizationContext _ui;
    private SettingsForm? _settings;
    private FileSystemWatcher? _configWatcher;
    private readonly System.Windows.Forms.Timer _reloadDebounce = new() { Interval = 1200 };
    private readonly System.Windows.Forms.Timer _iconTimer = new() { Interval = 5000 };
    private IntPtr _iconHandle = IntPtr.Zero;
    private string _iconKey = "";
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle _showWait;
    private int _configReloads;
    private DateTime _lastStatusWriteUtc = DateTime.MinValue;
    private bool _menuOpen;

    public TrayAppContext()
    {
        _popup = new PopupForm();
        // Creating the first control installs the WinForms SynchronizationContext on this thread.
        // Marshalling through it works even before any window handle exists (the old
        // popup.BeginInvoke silently dropped balloons and updates until the first hover).
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _popup.Canvas.RefreshAllClicked += () => Measure(null);
        _popup.Canvas.MeasureClicked += id => Measure(id);
        _popup.Canvas.SettingsClicked += () => ShowSettings();
        _popup.Canvas.EditClicked += id => ShowSettings(id);
        _popup.Canvas.PinClicked += () =>
        {
            _popup.Canvas.Pinned = !_popup.Canvas.Pinned;
            _popup.Canvas.Invalidate();
        };
        _popup.Canvas.PopupMoved += loc =>
        {
            var placed = _popup.Park(loc);
            SaveUiSettings(s =>
            {
                s.PopupX = placed.X;
                s.PopupY = placed.Y;
            });
        };
        if (_store.Settings.PopupX is { } px && _store.Settings.PopupY is { } py)
            _popup.PreferredLocation = new Point(px, py);
        Glass.Enabled = _store.Settings.Glass && Glass.Supported; // read when a window gets its handle

        _tray = new NotifyIcon
        {
            Text = "", // the hover popup replaces the native tooltip (which would overlap it)
            Visible = true
        };
        _tray.MouseMove += (_, _) => OnTrayHover();
        _tray.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right) _popup.HidePopup();
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) TogglePinned();
            else if (e.Button == MouseButtons.Right) ShowMenu();
        };
        _tray.BalloonTipClicked += (_, _) => ShowPinned();

        _engine.Updated += _ => _ui.Post(_ => OnEngineChanged(), null);
        _engine.CritEntered += (view, msg) => _ui.Post(_ => ShowCritBalloon(view, msg), null);

        _reloadDebounce.Tick += (_, _) =>
        {
            _reloadDebounce.Stop();
            if (!_store.TryReload()) return;
            _configReloads++;
            ReloadAccounts();
            WriteStatus(force: true);
        };
        _iconTimer.Tick += (_, _) =>
        {
            UpdateTrayVisual();
            WriteStatus();
        };
        WatchConfig();

        // a second start of the exe signals this event → open the overview
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => _ui.Post(_ => ShowPinned(), null), null, Timeout.Infinite, false);

        UpdateTrayVisual();
        ReloadAccounts();
        _engine.Start();
        _iconTimer.Start();
    }

    public ConfigStore Store => _store;

    /// <summary>The glass setting changed: the windows are rebuilt with or without the backdrop.</summary>
    public void ApplyGlass()
    {
        Glass.Enabled = _store.Settings.Glass && Glass.Supported;
        _popup.HidePopup();
        _popup.ReapplyGlass();
        _settings?.ReapplyGlass();
    }

    private void Measure(Guid? id)
    {
        _popup.Canvas.MarkAsked(id);
        _engine.ForceRefresh(id);
    }

    /// <summary>
    /// Picks up config.json changes from outside (e.g. <c>InsightTokenWatcher.exe --import</c> from a
    /// token-sync job). The importer replaces the file atomically (write tmp + rename), which
    /// raises Renamed/Created – not Changed – so all three are watched.
    /// </summary>
    private void WatchConfig()
    {
        try
        {
            var dir = ConfigStore.AppDir;
            Directory.CreateDirectory(dir);
            _configWatcher = new FileSystemWatcher(dir, "config.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true
            };
            void Kick() => _ui.Post(_ =>
            {
                _reloadDebounce.Stop();
                _reloadDebounce.Start();
            }, null);
            _configWatcher.Changed += (_, _) => Kick();
            _configWatcher.Created += (_, _) => Kick();
            _configWatcher.Renamed += (_, _) => Kick();
        }
        catch
        {
            // optional – the settings dialog reloads anyway
        }
    }

    public void ReloadAccounts()
    {
        var accs = _store.Accounts
            .Where(a => a.Enabled)
            .Select(a => (a, _store.PlainKey(a)))
            .ToList();
        _engine.BurnWindowMinutes = _store.Settings.BurnWindowMinutes;
        _engine.Reconfigure(accs);
        OnEngineChanged();
    }

    /// <summary>UI-only state (parked position) – best effort: a failed write (file locked
    /// by an import, unreadable config) must not take the tray app down with an exception dialog.</summary>
    private void SaveUiSettings(Action<AppSettings> change)
    {
        try
        {
            _store.UpdateSettings(change);
        }
        catch
        {
            // the in-memory value still applies for this session
        }
    }

    private void ShowSettings(Guid? account = null)
    {
        _popup.HidePopup();
        if (_settings is null or { IsDisposed: true })
        {
            _settings = new SettingsForm(this);
            _settings.FormClosed += (_, _) => _settings = null;
        }
        _settings.Open(account);
    }

    private void ShowMenu()
    {
        // While the menu is open the hover popup must not appear: showing a new topmost window
        // would close the menu at the first mouse move (28.10.2026).
        _menuOpen = true;
        _popup.HidePopup();
        var menu = GlassMenu.Open(new GlassMenu.Item[]
        {
            new("Übersicht anheften", ShowPinned),
            new("Jetzt aktualisieren", () => Measure(null)),
            new(null),
            new("Einstellungen", () => ShowSettings()),
            new(null),
            new("Beenden", ExitThread)
        }, new Rectangle(Cursor.Position, new Size(1, 1)));
        menu.FormClosed += (_, _) => _menuOpen = false;
    }

    private void OnTrayHover()
    {
        if (_menuOpen) return;
        if (_popup.Visible)
        {
            _popup.KeepAlive();
            return;
        }
        _popup.SetData(_engine.GetView());
        _popup.ShowAt(Cursor.Position);
    }

    private void ShowPinned()
    {
        if (!_popup.Visible)
        {
            _popup.SetData(_engine.GetView());
            _popup.ShowAt(Cursor.Position);
        }
        _popup.Canvas.Pinned = true;
        _popup.Canvas.Invalidate();
    }

    private void TogglePinned()
    {
        if (_popup.Visible && _popup.Canvas.Pinned)
            _popup.HidePopup();
        else
            ShowPinned();
    }

    private void OnEngineChanged()
    {
        if (_popup.Visible) _popup.SetData(_engine.GetView());
        UpdateTrayVisual();
    }

    private void ShowCritBalloon(AccountView view, string message)
    {
        if (!_store.Settings.ShowCritBalloons) return;
        _tray.BalloonTipTitle = view.Config.Name;
        _tray.BalloonTipText = message.Length > 250 ? message[..250] : message;
        _tray.BalloonTipIcon = ToolTipIcon.Warning;
        _tray.ShowBalloonTip(8000);
    }

    private void UpdateTrayVisual()
    {
        var views = _engine.GetView();
        var free = TrayGauge.FreePercent(views); // mean of all Claude weeks
        var dot = TrayGauge.Dot(views, DateTimeOffset.UtcNow);
        var size = Math.Max(16, SystemInformation.SmallIconSize.Width);
        var key = $"{free}|{dot}|{size}";
        if (key == _iconKey) return;

        var icon = IconFactory.Create(free, dot, size, out var handle);
        _tray.Icon = icon;
        IconFactory.Destroy(_iconHandle); // the shell keeps its own copy
        _iconHandle = handle;
        _iconKey = key;
    }

    /// <summary>
    /// Diagnostics for remote checks: %APPDATA%\TokenWatch\status.json with account names and
    /// states (never keys). Written after config reloads and at most once a minute.
    /// </summary>
    private void WriteStatus(bool force = false)
    {
        if (!force && (DateTime.UtcNow - _lastStatusWriteUtc).TotalSeconds < 60) return;
        _lastStatusWriteUtc = DateTime.UtcNow;
        try
        {
            var dir = ConfigStore.AppDir;
            var path = Path.Combine(dir, "status.json");
            var status = new
            {
                pid = Environment.ProcessId,
                version = Application.ProductVersion,
                writtenAt = DateTimeOffset.Now,
                configReloads = _configReloads,
                accounts = _engine.GetView().Select(v => new
                {
                    name = v.Config.Name,
                    provider = v.Config.Provider.ToString(),
                    health = v.Health.ToString(),
                    blocked = Usability.Blocked(v, DateTimeOffset.UtcNow) is not null,
                    stale = v.IsStale,
                    failure = v.Failure.ToString(),
                    lastGood = v.LastGood?.AtUtc.ToLocalTime(),
                    windows = v.Display?.Windows.Count ?? 0,
                    values = v.StatusValues()
                })
            };
            var json = System.Text.Json.JsonSerializer.Serialize(status,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path + ".tmp", json);
            File.Move(path + ".tmp", path, true);
        }
        catch
        {
            // diagnostics only
        }
    }

    protected override void ExitThreadCore()
    {
        _showWait.Unregister(null);
        _showEvent.Dispose();
        _iconTimer.Stop();
        _reloadDebounce.Stop();
        _configWatcher?.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _popup.HidePopup();
        _popup.Dispose();
        _engine.Dispose();
        IconFactory.Destroy(_iconHandle);
        base.ExitThreadCore();
    }
}
