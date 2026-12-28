using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using InsightTokenWatcher.Core;

namespace InsightTokenWatcher.Linux;

/// <summary>Settings, same layout and rules as on Windows: accounts on the left, the chosen one on
/// the right, options for the whole app below. Options apply at once, an account is stored with
/// "Speichern".</summary>
internal sealed class SettingsWindow : GlassWindow
{
    private static readonly int[] PollSeconds = { 30, 60, 120, 300, 600, 900, 1800, 3600 };
    private static readonly int[] ForecastMinutes = { 30, 60, 120, 240, 480 };

    private readonly ConfigStore _store;
    private readonly Action _reconfigure;
    private readonly ListBox _list = new();
    private readonly TextBlock _heading = new()
    {
        FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly TextBlock _status = new()
    {
        FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBox _name = new() { Watermark = "zum Beispiel Claude privat" };
    private readonly TextBox _key = new() { PasswordChar = '•' };
    private readonly TextBox _model = new(), _url = new();
    private readonly ComboBox _provider = new(), _auth = new(), _poll = new();
    private readonly ToggleSwitch _active = new();
    private readonly Button _save = new() { Content = "Speichern", Classes = { "light" }, IsDefault = true };
    private readonly Button _test = new() { Content = "Verbindung testen" };
    private readonly Button _remove = new() { Classes = { "danger" } };
    private readonly Control _authRow, _modelRow;

    // unsaved input: asked about in place, before it is lost
    private readonly Grid _actions = new() { ColumnDefinitions = new ColumnDefinitions("Auto,8,Auto,*,Auto") };
    private readonly StackPanel _question = new() { Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false };
    private Action? _afterQuestion;

    private List<AccountConfig> _accounts = new();
    private AccountConfig _draft = new(); // copy: only a successful save may change the stored object
    private List<int> _pollChoices = new();
    private bool _isNew, _loading, _confirmRemove, _exit;

    public event Action? GlassChanged;

    /// <param name="reconfigure">Called after accounts or the forecast window changed.</param>
    public SettingsWindow(ConfigStore store, Action reconfigure)
    {
        _store = store;
        _reconfigure = reconfigure;
        Title = "Insight Token Watcher, Einstellungen";
        Width = 820;
        Height = 672;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        foreach (var k in Enum.GetValues<ProviderKind>()) _provider.Items.Add(ProviderInfo.DisplayName(k));
        _auth.Items.Add("API-Schlüssel");
        _auth.Items.Add("OAuth-Token");
        _authRow = Row("Zugang", _auth);
        _modelRow = Row("Modell", _model);

        var body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("216,10,*"), RowDefinitions = new RowDefinitions("*,10,Auto"),
            Margin = new Thickness(16, 0, 16, 16)
        };
        Place(body, Panel(BuildAccounts(), new Thickness(7)), 0, 0);
        Place(body, Panel(BuildForm(), new Thickness(20, 13, 20, 10)), 0, 2);
        var app = Panel(BuildOptions(), new Thickness(20, 12));
        Grid.SetColumnSpan(app, 3);
        Place(body, app, 2, 0);
        Pane = new DockPanel { LastChildFill = true, Children = { Docked(BuildTitle(), Dock.Top), body } };

        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        ReloadList(null);
    }

    // ================================================================== layout

    private Control BuildTitle()
    {
        var close = new Button
        {
            Content = "✕", Width = 33, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        close.Click += (_, _) => Close();
        var title = new Grid { Height = 58, Background = Brushes.Transparent, Margin = new Thickness(16, 0) };
        title.Children.Add(new TextBlock
        {
            Text = "Einstellungen", FontSize = 17, FontWeight = FontWeight.SemiBold, Foreground = Ui.Text,
            Margin = new Thickness(10, 0), VerticalAlignment = VerticalAlignment.Center
        });
        title.Children.Add(close);
        title.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        };
        return title;
    }

    private Control BuildAccounts()
    {
        var add = new Button { Content = "Konto hinzufügen", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 7, 0, 0) };
        add.Click += (_, _) => Leave(() =>
        {
            Mark(-1);
            Edit(new AccountConfig { Provider = ProviderKind.Anthropic }, isNew: true);
            _name.Focus();
        });
        _list.SelectionChanged += (_, _) =>
        {
            if (_loading || _list.SelectedIndex < 0) return;
            var chosen = _accounts[_list.SelectedIndex];
            if (!Dirty)
            {
                Edit(chosen, isNew: false);
                return;
            }
            Mark(_isNew ? -1 : _accounts.FindIndex(a => a.Id == _draft.Id)); // stay until answered
            Leave(() => ReloadList(chosen.Id));
        };
        return new DockPanel { LastChildFill = true, Children = { Docked(add, Dock.Bottom), _list } };
    }

    private Control BuildForm()
    {
        var active = Toggle("Aktiv", _active);
        active.Width = 110;
        var head = new DockPanel { Height = 36, Margin = new Thickness(0, 0, 0, 10), Children = { Docked(active, Dock.Right), _heading } };
        var form = new StackPanel
        {
            Spacing = 7,
            Children =
            {
                head, Row("Name", _name), Row("Anbieter", _provider), _authRow, Row("Schlüssel", _key), _modelRow,
                Row("Abfrage", _poll), Row("Basis-URL", _url)
            }
        };

        Place(_actions, _save, 0, 0);
        Place(_actions, _test, 0, 2);
        Place(_actions, _remove, 0, 4);
        var yes = new Button { Content = "Speichern", Classes = { "light" } };
        var no = new Button { Content = "Verwerfen" };
        var back = new Button { Content = "Zurück" };
        yes.Click += (_, _) => Answer(Save());
        no.Click += (_, _) => Answer(true);
        back.Click += (_, _) => Answer(false);
        _question.Children.AddRange(new Control[] { yes, no, back });
        var bottom = new StackPanel
        {
            Margin = new Thickness(100, 0, 0, 0),
            Children = { new Border { Height = 44, Child = _status }, new Panel { Children = { _actions, _question } } }
        };

        _provider.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            if (_isNew) LoadPoll(ProviderInfo.DefaultPollSeconds((ProviderKind)_provider.SelectedIndex)); // info-only pings rarely
            ArrangeFields();
            FieldChanged();
        };
        _auth.SelectionChanged += (_, _) => FieldChanged();
        _poll.SelectionChanged += (_, _) => FieldChanged();
        _active.IsCheckedChanged += (_, _) => FieldChanged();
        foreach (var box in new[] { _name, _key, _model, _url }) box.TextChanged += (_, _) => FieldChanged();
        _save.Click += (_, _) => Save();
        _test.Click += async (_, _) => await TestAsync();
        _remove.Click += (_, _) => Remove();
        return new DockPanel { LastChildFill = true, Children = { Docked(bottom, Dock.Bottom), form } };
    }

    private Control BuildOptions()
    {
        var s = _store.Settings;
        var warn = new ToggleSwitch { IsChecked = s.ShowCritBalloons };
        var autostart = new ToggleSwitch { IsChecked = Autostart.IsEnabled() };
        var glass = new ToggleSwitch { IsChecked = s.Glass };
        var minutes = ForecastMinutes.Contains(s.BurnWindowMinutes)
            ? ForecastMinutes
            : ForecastMinutes.Append(s.BurnWindowMinutes).Order().ToArray();
        var forecast = new ComboBox
        {
            ItemsSource = minutes.Select(m => m < 120 ? $"letzten {m} Minuten" : $"letzten {m / 60} Stunden").ToList(),
            SelectedIndex = Array.IndexOf(minutes, s.BurnWindowMinutes)
        };
        warn.IsCheckedChanged += (_, _) => StoreOption(x => x.ShowCritBalloons = warn.IsChecked == true);
        glass.IsCheckedChanged += (_, _) =>
        {
            if (StoreOption(x => x.Glass = glass.IsChecked == true)) GlassChanged?.Invoke();
        };
        autostart.IsCheckedChanged += (_, _) => TryStore(() =>
        {
            Autostart.Set(autostart.IsChecked == true);
            _store.UpdateSettings(x => x.Autostart = autostart.IsChecked == true);
        });
        forecast.SelectionChanged += (_, _) =>
        {
            if (StoreOption(x => x.BurnWindowMinutes = minutes[forecast.SelectedIndex])) _reconfigure();
        };
        var options = new Grid { ColumnDefinitions = new ColumnDefinitions("*,40,*"), RowDefinitions = new RowDefinitions("38,38") };
        Place(options, Toggle("Warnen, wenn ein Konto knapp wird", warn), 0, 0);
        Place(options, Toggle("Bei der Anmeldung starten", autostart), 1, 0);
        Place(options, Toggle("Glas-Hintergrund", glass), 0, 2);
        Place(options, Row("Prognose aus den", forecast, 130, Ui.Text), 1, 2);
        return options;
    }

    private static Control Docked(Control c, Dock dock)
    {
        DockPanel.SetDock(c, dock);
        return c;
    }

    private static void Place(Grid grid, Control c, int row, int column)
    {
        Grid.SetRow(c, row);
        Grid.SetColumn(c, column);
        grid.Children.Add(c);
    }

    private static Border Panel(Control child, Thickness padding) => new()
    {
        Background = Ui.PanelVeil, BorderBrush = Ui.Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
        Child = child, Padding = padding
    };

    private static Grid Row(string label, Control field, double labelWidth = 100, IBrush? ink = null)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"{labelWidth},*") };
        Place(grid, new TextBlock { Text = label, FontSize = 13, Foreground = ink ?? Ui.Muted, VerticalAlignment = VerticalAlignment.Center }, 0, 0);
        Place(grid, field, 0, 1);
        return grid;
    }

    /// <summary>Label on the left, switch on the right; the label reacts too.</summary>
    private static Grid Toggle(string label, ToggleSwitch toggle)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var text = new TextBlock
        {
            Text = label, FontSize = 13, Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand)
        };
        text.PointerPressed += (_, _) => toggle.IsChecked = toggle.IsChecked != true;
        toggle.VerticalAlignment = VerticalAlignment.Center;
        toggle.Margin = new Thickness(0, 0, -12, 0); // the template keeps room for an on/off text
        Place(grid, text, 0, 0);
        Place(grid, toggle, 0, 1);
        return grid;
    }

    // ================================================================== account form

    /// <summary>Shows the window on the given account; unsaved input is asked about first.</summary>
    public void Open(Guid? account)
    {
        Show();
        Activate();
        if (account is { } id && (_isNew || _draft.Id != id)) Leave(() => ReloadList(id));
        else if (!Dirty) ReloadList(_draft.Id); // an import may have changed the accounts meanwhile
    }

    private void Mark(int index)
    {
        _loading = true;
        _list.SelectedIndex = index;
        _loading = false;
    }

    private void ReloadList(Guid? select)
    {
        _accounts = _store.Accounts
            .OrderBy(a => Array.IndexOf(PollingEngine.DisplayOrder, a.Provider) is var i && i < 0 ? int.MaxValue : i)
            .ThenBy(a => a.Name, AccountSort.NaturalOrder).ToList();
        var index = Math.Max(0, _accounts.FindIndex(a => a.Id == select));
        _loading = true;
        _list.ItemsSource = _accounts.Select(ListLine).ToList();
        _loading = false;
        Mark(_accounts.Count == 0 ? -1 : index);
        if (_accounts.Count == 0) Edit(new AccountConfig { Provider = ProviderKind.Anthropic }, isNew: true);
        else Edit(_accounts[index], isNew: false);
    }

    private Control ListLine(AccountConfig a)
    {
        var note = new TextBlock
        {
            Text = !a.Enabled ? "aus" : string.IsNullOrEmpty(_store.PlainKey(a)) ? "kein Schlüssel" : "",
            FontSize = 11.5, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center
        };
        var name = new TextBlock
        {
            Text = a.Name, FontSize = 13, Foreground = a.Enabled ? Ui.Text : Ui.Greyed,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };
        return new DockPanel { LastChildFill = true, Children = { Docked(note, Dock.Right), name } };
    }

    private void Edit(AccountConfig acc, bool isNew)
    {
        _loading = true;
        _draft = acc.Clone();
        _isNew = isNew;
        _name.Text = acc.Name;
        _provider.SelectedIndex = (int)acc.Provider;
        _auth.SelectedIndex = (int)acc.Auth;
        _key.Text = "";
        _key.Watermark = isNew || string.IsNullOrEmpty(_store.PlainKey(acc))
            ? "Schlüssel oder Token einfügen"
            : "gespeichert, zum Ersetzen hier einfügen";
        _model.Text = acc.Model;
        _url.Text = acc.BaseUrlOverride ?? "";
        _active.IsChecked = acc.Enabled;
        _heading.Text = isNew ? "Neues Konto" : acc.Name;
        LoadPoll(isNew ? ProviderInfo.DefaultPollSeconds(acc.Provider) : acc.PollSeconds);
        ArrangeFields();
        _loading = false;
        SetStatus(acc.Source == ConfigImporter.ImportSource ? "Dieses Konto wird per Import verwaltet." : "", Ui.Muted);
        FieldChanged();
    }

    private void LoadPoll(int seconds)
    {
        var was = _loading;
        _loading = true;
        _pollChoices = PollSeconds.Append(seconds).Distinct().Order().ToList();
        _poll.ItemsSource = _pollChoices.Select(p => p <= 60 || p % 60 != 0 ? $"alle {p} Sekunden" : $"alle {p / 60} Minuten").ToList();
        _poll.SelectedIndex = _pollChoices.IndexOf(seconds);
        _loading = was;
    }

    /// <summary>Only the fields the provider needs.</summary>
    private void ArrangeFields()
    {
        var kind = (ProviderKind)_provider.SelectedIndex;
        var anthropic = kind == ProviderKind.Anthropic;
        _authRow.IsVisible = anthropic;
        _modelRow.IsVisible = anthropic || kind is ProviderKind.GenericOpenAi or ProviderKind.Groq or ProviderKind.Mistral
            or ProviderKind.Xai or ProviderKind.Cerebras;
        _model.Watermark = anthropic ? "Standard (Haiku)" : "Modell für die Messung, Pflichtfeld";
        _url.Watermark = ProviderInfo.BaseUrlHint(kind).Replace(" · Modell (Ping) setzen!", "");
    }

    private AccountConfig Current()
    {
        var c = _draft.Clone();
        c.Name = _name.Text?.Trim() ?? "";
        c.Provider = (ProviderKind)_provider.SelectedIndex;
        c.Auth = (AuthKind)_auth.SelectedIndex;
        c.BaseUrlOverride = string.IsNullOrWhiteSpace(_url.Text) ? null : _url.Text.Trim();
        c.Model = _model.Text?.Trim() ?? "";
        c.PollSeconds = _pollChoices[_poll.SelectedIndex];
        c.Enabled = _active.IsChecked == true;
        return c;
    }

    private string NewKey => _key.Text?.Trim() ?? "";

    private bool Dirty
    {
        get
        {
            var c = Current();
            return NewKey.Length > 0 || c.Name != _draft.Name || c.Provider != _draft.Provider || c.Auth != _draft.Auth ||
                   c.BaseUrlOverride != _draft.BaseUrlOverride || c.Model != _draft.Model || c.Enabled != _draft.Enabled ||
                   !_isNew && c.PollSeconds != _draft.PollSeconds;
        }
    }

    private void FieldChanged()
    {
        if (_loading) return;
        _save.IsEnabled = Dirty;
        _confirmRemove = false;
        _remove.Content = _isNew ? "Verwerfen" : "Entfernen";
        _remove.IsEnabled = !_isNew || _accounts.Count > 0;
    }

    /// <summary>Runs <paramref name="next"/>; with unsaved input only after the user decided about it.</summary>
    private void Leave(Action next)
    {
        if (!Dirty)
        {
            next();
            return;
        }
        _afterQuestion = next;
        _actions.IsVisible = false;
        _question.IsVisible = true;
        var name = Current().Name;
        SetStatus($"Änderungen an „{(name.Length > 0 ? name : "Neues Konto")}“ speichern?", Ui.Warn);
    }

    private void Answer(bool go)
    {
        _actions.IsVisible = true;
        _question.IsVisible = false;
        var next = _afterQuestion;
        _afterQuestion = null;
        if (go) next?.Invoke();
        else if (_status.Foreground == Ui.Warn) SetStatus("", Ui.Muted); // a refused save keeps its reason
    }

    internal bool Save()
    {
        var c = Current();
        var key = NewKey;
        if (c.Name.Length == 0) return Refuse("Der Name fehlt.", _name);
        if (_isNew && key.Length == 0) return Refuse("Der Schlüssel fehlt.", _key);
        if (!TryStore(() => _store.UpsertAccount(c, key.Length == 0 ? null : key))) return false; // null keeps the stored key
        ReloadList(c.Id);
        SetStatus(c.Enabled ? "Gespeichert." : "Gespeichert, das Konto ist ausgeschaltet.", Ui.OkText);
        _reconfigure();
        return true;
    }

    private bool Refuse(string why, Control field)
    {
        SetStatus(why, Ui.Bad);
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
            _remove.Content = "Ja, entfernen";
            SetStatus($"„{_draft.Name}“ und der gespeicherte Schlüssel werden gelöscht.", Ui.Warn);
            return;
        }
        if (!TryStore(() => _store.RemoveAccount(_draft.Id))) return;
        ReloadList(null);
        _reconfigure();
    }

    private async Task TestAsync()
    {
        var c = Current();
        var key = NewKey.Length > 0 ? NewKey : _store.PlainKey(_draft);
        if (string.IsNullOrEmpty(key))
        {
            Refuse("Der Schlüssel fehlt.", _key);
            return;
        }
        _test.IsEnabled = false;
        SetStatus("Verbindung wird geprüft …", Ui.Muted);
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
        _test.IsEnabled = true;
        if (_draft.Id == c.Id) SetStatus(text, ok ? Ui.OkText : Ui.Bad);
    }

    private void SetStatus(string text, IBrush brush)
    {
        _status.Text = text;
        _status.Foreground = brush;
    }

    // ================================================================== storing and closing

    private bool StoreOption(Action<AppSettings> change) => TryStore(() => _store.UpdateSettings(change));

    /// <summary>Saving can fail (file locked by an import, unreadable config, autostart dir) –
    /// show it instead of letting the exception escape the event handler and end the app.</summary>
    private bool TryStore(Action save)
    {
        try
        {
            save();
            return true;
        }
        catch (Exception ex)
        {
            SetStatus("Speichern fehlgeschlagen: " + ex.Message, Ui.Bad);
            return false;
        }
    }

    /// <summary>The window is kept: closing only hides it, so the tray can open it again.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_exit || e.CloseReason is WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown) return;
        e.Cancel = true;
        Leave(() =>
        {
            ReloadList(_draft.Id);
            Hide();
        });
    }

    public void CloseForGood()
    {
        _exit = true;
        Close();
    }

    // ================================================================== render harness

    internal TextBox NameBox => _name;
    internal ToggleSwitch ActiveSwitch => _active;
    internal bool Asking => _question.IsVisible;
    internal void Select(Guid id) => ReloadList(id);
}
