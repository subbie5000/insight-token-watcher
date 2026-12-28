namespace InsightTokenWatcher.Core;

/// <summary>Where a row belongs. The order of the values is the order of the groups.</summary>
public enum RowState
{
    /// <summary>Runs dry within two days, or less than 10 % is left. Still works.</summary>
    Tight,
    Ok,

    /// <summary>First poll still running.</summary>
    Pending,

    /// <summary>Token does not work, or the poll fails: nothing can be measured.</summary>
    Unmeasured,

    /// <summary>Cannot be used right now (<see cref="Usability.Blocked"/>).</summary>
    Blocked
}

/// <summary>One account as the overview shows it. All percentages are what is still FREE.</summary>
public sealed class OverviewRow
{
    public required AccountView View { get; init; }
    public RowState State { get; init; }

    /// <summary>The token does not work: the whole row is greyed out, it is no alarm.</summary>
    public bool Greyed { get; init; }

    /// <summary>The latest poll failed, the values are from an earlier one.</summary>
    public bool Old { get; init; }

    /// <summary>The window behind value and bar: the week, or what the account has instead.</summary>
    public QuotaWindow? Main { get; init; }

    /// <summary>The window behind <see cref="When"/>: the one that blocks or runs dry first.</summary>
    public QuotaWindow? Decisive { get; init; }

    public Block? Block { get; init; }

    /// <summary>Free share of <see cref="Main"/> (0..1); null for balances and without data.</summary>
    public double? Free { get; init; }

    /// <summary>Free share of the model limit (Fable); null when the account has none.</summary>
    public double? ModelFree { get; init; }

    /// <summary>"40 %", "0,59 $" or "" without data.</summary>
    public string Value { get; init; } = "";
    public string ModelValue { get; init; } = "";

    /// <summary>The one thing that happens next: "leer Di 05:14", "Reset So 15:00", "wieder Mi 02:00".</summary>
    public string When { get; init; } = "";

    /// <summary>When <see cref="Decisive"/> runs dry at the pace of the last hour; null = no forecast.</summary>
    public DateTimeOffset? EmptyAt { get; init; }

    public bool IsBalance => Main is { IsBalance: true };
}

public sealed record OverviewGroup(RowState State, string Title, IReadOnlyList<OverviewRow> Rows);

/// <summary>The answer on top: <paramref name="Lead"/> is highlighted, <paramref name="Rest"/> follows it.</summary>
public sealed record Headline(string Small, string Big, string Lead, string Rest);

/// <summary>Bar from now to the reset. <paramref name="EmptyShare"/>: where the quota runs dry
/// (0 = already blocked, 1 = lasts until the reset).</summary>
public sealed record Timeline(double EmptyShare, string Left, string Middle, string Right);

/// <summary>What an opened row adds.</summary>
public sealed record RowDetail(Timeline? Timeline, IReadOnlyList<string> Lines);

/// <summary>
/// Everything the overview says, shared by the Windows and the Linux app: the recommendation,
/// the groups with their order, the wording and the details of an opened row.
/// </summary>
public sealed class Overview
{
    /// <summary>A forecast is only worth an alarm when it is this close (28.12.2026:
    /// before, an account at 7 % already counted as running dry).</summary>
    public static readonly TimeSpan Soon = TimeSpan.FromHours(48);

    private const double AlmostEmpty = 0.10;

    public Headline Headline { get; private init; } = new("", "", "", "");
    public IReadOnlyList<OverviewGroup> Groups { get; private init; } = Array.Empty<OverviewGroup>();

    /// <summary>Model family of the extra column ("Fable"); null = no account reports one.</summary>
    public string? ModelScope { get; private init; }

    public IEnumerable<OverviewRow> Rows => Groups.SelectMany(g => g.Rows);

    public static Overview Build(IReadOnlyList<AccountView> views, DateTimeOffset now)
    {
        var scope = WindowLayout.ColumnScope(views);
        var rows = views.Select(v => Describe(v, scope, now)).ToList();
        var groups = rows.GroupBy(r => r.State).OrderBy(g => g.Key)
            .Select(g => new OverviewGroup(g.Key, Title(g.Key), Sort(g.Key, g))).ToList();
        return new Overview { ModelScope = scope, Groups = groups, Headline = BuildHeadline(rows, scope, now) };
    }

    private static string Title(RowState s) => s switch
    {
        RowState.Tight => "Wird knapp",
        RowState.Ok => "Unkritisch",
        RowState.Pending => "Erste Messung läuft",
        RowState.Unmeasured => "Nicht messbar",
        _ => "Gesperrt"
    };

    /// <summary>OrderBy is stable: ties keep the engine's order (provider, then name).</summary>
    private static List<OverviewRow> Sort(RowState state, IEnumerable<OverviewRow> rows) => (state switch
    {
        // almost empty first, then whoever runs dry first
        RowState.Tight => rows.OrderBy(r => r.EmptyAt is null ? 0 : 1).ThenBy(r => r.EmptyAt).ThenBy(r => r.Free ?? 1),
        RowState.Ok => rows.OrderBy(r => r.Free is null ? 1 : 0).ThenByDescending(r => r.Free),
        RowState.Blocked => rows.OrderBy(r => r.Block?.FreeAtUtc is null ? 1 : 0).ThenBy(r => r.Block?.FreeAtUtc),
        _ => rows
    }).ToList();

    // ------------------------------------------------------------------ one row

    private static OverviewRow Describe(AccountView v, string? scope, DateTimeOffset now)
    {
        var token = TokenStatus.Problem(v);
        if (v.Display is not { } snap)
        {
            var failed = v.Snapshot is { Ok: false };
            return new OverviewRow
            {
                View = v, State = failed ? RowState.Unmeasured : RowState.Pending, Greyed = token is not null,
                When = token ?? (failed ? "Fehler" : "misst …")
            };
        }

        var layout = WindowLayout.Classify(snap.Windows, scope);
        var main = layout.Span ?? layout.Long ?? layout.Short;
        var block = Usability.Blocked(v, now);
        var general = PollingEngine.GeneralWindows(snap).Where(w => !w.IsInfoOnly).ToList();
        DateTimeOffset? Empty(QuotaWindow w) => v.IsStale ? null : EmptyAt(v, snap, w, now); // old values: no forecast

        var tight = block is not null ? null : general.Where(w => IsTight(w, Empty(w), now))
            .OrderBy(w => FreeShare(w) < AlmostEmpty ? DateTimeOffset.MinValue : Empty(w)).FirstOrDefault();
        // a short outage keeps the row where its last values put it, everything else leaves the ranking
        var broken = v.IsStale && !(v.Failure == FailureKind.Network && v.Health != Health.Crit);
        var state = block is not null ? RowState.Blocked
            : broken ? RowState.Unmeasured
            : tight is not null ? RowState.Tight
            : RowState.Ok;
        var decisive = block?.Window ?? tight ?? main;
        var emptyAt = decisive is null ? null : Empty(decisive);
        var free = main is null or { IsBalance: true } or { IsInfoOnly: true } ? null : FreeShare(main);
        return new OverviewRow
        {
            View = v, State = state, Greyed = token is not null && block is null, Old = v.IsStale, Main = main,
            Decisive = decisive, Block = block, EmptyAt = emptyAt, Free = free,
            ModelFree = layout.Model is { } m ? FreeShare(m) : null,
            Value = main is null or { IsInfoOnly: true } ? ""
                : main.IsBalance ? Formatting.Money(main.Remaining, main.Unit) : FreeText(free),
            ModelValue = layout.Model is { } mw ? FreeText(FreeShare(mw)) : "",
            When = state switch
            {
                RowState.Blocked => block!.FreeAtUtc is { } at ? "wieder " + At(at, now)
                    : block.Window.IsBalance ? "aufladen" : "gesperrt",
                RowState.Unmeasured => token ?? (v.Failure == FailureKind.Network ? "offline" : "Fehler"),
                _ when v.IsStale => "offline",
                _ => NextEvent(decisive, ReferenceEquals(decisive, main), emptyAt, now)
            }
        };
    }

    private static string NextEvent(QuotaWindow? w, bool isMain, DateTimeOffset? emptyAt, DateTimeOffset now)
    {
        if (w is null) return "";
        if (w.IsInfoOnly) return "kein Limit bekannt";
        if (w.IsBalance) return emptyAt is { } e0 ? e0 - now < Soon ? "leer " + At(e0, now) : "reicht " + Formatting.Span(e0 - now) : "Guthaben";
        var name = isMain ? "" : WindowLayout.ShortLabel(w) + " ";
        if (emptyAt is { } e && (w.ResetAtUtc is not { } r || e < r)) return $"{name}leer {At(e, now)}";
        if (FreeShare(w) < AlmostEmpty && !(w.ResetAtUtc <= now)) return name + "fast leer";
        return w.ResetAtUtc is { } reset && reset > now ? "Reset " + At(reset, now) : "";
    }

    /// <summary>
    /// Alarm rule: less than 10 % free, or dry before the reset AND within <see cref="Soon"/>.
    /// A 5-hour window is always "within two days", and its forecast swings with every burst: it
    /// only counts once half of it is gone. Windows below an hour (requests per minute) never count.
    /// </summary>
    private static bool IsTight(QuotaWindow w, DateTimeOffset? emptyAt, DateTimeOffset now)
    {
        if (w.IsBalance) return emptyAt is { } dry && dry - now < Soon;
        if (w.WindowMinutes is < 60 || w.ResetAtUtc <= now || FreeShare(w) is not { } free) return false;
        if (free < AlmostEmpty) return true;
        if (emptyAt is not { } e || w.ResetAtUtc is not { } reset || e >= reset || e - now >= Soon) return false;
        return w.WindowMinutes is not <= WindowLayout.DayMinutes || free < 0.5;
    }

    private static double? FreeShare(QuotaWindow w) => w.UsedFraction is { } u ? u >= 0.999 ? 0 : Math.Clamp(1 - u, 0, 1) : null;

    /// <summary>The forecast is as old as the snapshot it was computed from.</summary>
    private static DateTimeOffset? EmptyAt(AccountView v, AccountSnapshot snap, QuotaWindow w, DateTimeOffset now)
    {
        if (!v.Evals.TryGetValue(w.Key, out var ev) || ev is not { HasRate: true, TimeToEmpty: { } tte }) return null;
        if (tte > TimeSpan.FromDays(3650)) return null; // practically no consumption
        var at = snap.AtUtc + tte;
        return at < now ? now : at;
    }

    /// <summary>
    /// The text of the warning an account deserves right now, or null. Same rule as the groups:
    /// tight or blocked – plus a poll that keeps failing. A used-up balance is no warning: it
    /// would come back at every start until somebody tops it up.
    /// </summary>
    public static string? Warning(AccountView v, DateTimeOffset now)
    {
        var r = Describe(v, null, now);
        return r.State switch
        {
            RowState.Tight => (r.Value.Length > 0 ? r.Value + " frei, " : "") + r.When + ".",
            RowState.Blocked when !r.Block!.Window.IsBalance => Reason(r, now) +
                (r.Block.FreeAtUtc is { } at ? $" Wieder frei: {At(at, now)}." : ""),
            RowState.Unmeasured when v.Health == Health.Crit => TokenStatus.Problem(v) ?? ShortError(v.Snapshot?.Error),
            _ => null
        };
    }

    // ------------------------------------------------------------------ headline

    private static Headline BuildHeadline(IReadOnlyList<OverviewRow> rows, string? scope, DateTimeOffset now)
    {
        if (rows.Count == 0) return new("Insight Token Watcher", "Noch kein Konto", "", "Mit einem Schlüssel oder Token geht es los.");
        if (rows.All(r => r.State == RowState.Pending)) return new("Insight Token Watcher", "Erste Messung", "", "Die Werte erscheinen gleich.");

        // what is really usable now: the smallest free share of all limits, in steps of 5 points –
        // within one step an account that also has the model (Fable) wins
        double Usable(OverviewRow r) => PollingEngine.GeneralWindows(r.View.Display!).Select(FreeShare).Append(r.ModelFree).Min() ?? 0;
        var best = rows.Where(r => r is { State: RowState.Ok, Free: not null })
            .OrderByDescending(r => Math.Floor(Usable(r) * 20 + 1e-6)).ThenBy(r => r.ModelFree is null ? 1 : 0)
            .ThenByDescending(Usable).ToList();
        if (best.Count > 0)
        {
            var b = best[0];
            var model = b.ModelFree is not { } m ? ""
                : m <= 0 ? $", {scope} ist leer" : m >= 0.5 ? $", auch {scope}" : $", {scope} noch {b.ModelValue}";
            var next = best.Skip(1).Take(2).Select(r => r.View.Config.Name).ToList();
            return new("Jetzt am besten", b.View.Config.Name, b.Value + " frei",
                model + "." + (next.Count > 0 ? " Danach " + string.Join(" und ", next) + "." : ""));
        }

        var tight = rows.Where(r => r is { State: RowState.Tight, Free: not null }).OrderByDescending(Usable).FirstOrDefault();
        if (tight is not null)
            return new("Am ehesten noch", tight.View.Config.Name, "", $"{tight.Value} frei, {tight.When}.");
        var credit = rows.FirstOrDefault(r => r.IsBalance && r.State is RowState.Ok or RowState.Tight);
        if (credit is not null) return new("Jetzt am besten", credit.View.Config.Name, credit.Value + " Guthaben", ".");
        var first = rows.Where(r => r.Block?.FreeAtUtc is not null).MinBy(r => r.Block!.FreeAtUtc);
        return first is not null
            ? new("Alles gesperrt bis", At(first.Block!.FreeAtUtc!.Value, now), "", $"Dann ist {first.View.Config.Name} wieder frei.")
            : new("Insight Token Watcher", "Kein Konto nutzbar", "", "Klick auf ein Konto zeigt den Grund.");
    }

    // ------------------------------------------------------------------ opened row

    public static RowDetail Detail(OverviewRow row, DateTimeOffset now)
    {
        var v = row.View;
        var lines = new List<string>();
        if (v.Display is not { } snap)
        {
            lines.Add(v.Snapshot is { Ok: false } f ? ShortError(f.Error) : "Die erste Abfrage läuft noch.");
            return new RowDetail(null, lines);
        }

        Timeline? line = null;
        var w = row.Decisive;
        if (w is { IsBalance: false, IsInfoOnly: false, ResetAtUtc: { } reset } && reset > now && !row.Greyed)
        {
            var dry = row.EmptyAt is { } e && e < reset ? e : (DateTimeOffset?)null;
            line = row.State == RowState.Blocked
                ? new Timeline(0, "gesperrt", "", "wieder frei " + At(reset, now))
                : new Timeline(dry is { } d ? Math.Clamp((d - now) / (reset - now), 0, 1) : 1, "jetzt",
                    dry is { } x ? "leer " + At(x, now) : "", "wieder voll " + At(reset, now));
        }

        lines.Add(Reason(row, now));
        // windows the row itself has no room for, then what the provider adds in words
        foreach (var other in snap.Windows)
        {
            if (ReferenceEquals(other, row.Main) && !other.IsBalance && !other.IsInfoOnly) continue;
            if (other.IsBalance || other.IsInfoOnly)
            {
                if (!string.IsNullOrEmpty(other.Note)) lines.Add(other.Note);
                continue;
            }
            if (other.Scope is not null && row.ModelFree is not null && other.ResetAtUtc == row.Main?.ResetAtUtc) continue; // has its column
            lines.Add($"{WindowLayout.ShortLabel(other)}: {FreeText(FreeShare(other))} frei" +
                      (other.ResetAtUtc is { } r && r > now ? ", Reset " + At(r, now) : ""));
        }
        lines.Add($"Gemessen um {snap.AtUtc.ToLocalTime():HH:mm}");
        return new RowDetail(line, lines);
    }

    private static string Reason(OverviewRow row, DateTimeOffset now)
    {
        var v = row.View;
        if (v.IsStale)
            return (TokenStatus.Problem(v) is { } token ? token + ", du siehst die letzten Werte."
                : v.Failure == FailureKind.Network ? "Keine Verbindung, du siehst die letzten Werte."
                : "Abfrage fehlgeschlagen: " + ShortError(v.Snapshot?.Error));
        var w = row.Decisive;
        if (row.Block is { } b)
            return b.Window.IsBalance ? "Das Guthaben ist aufgebraucht. Lade es beim Anbieter auf."
                : $"{LimitName(b.Window)} ist erreicht.";
        if (w is null or { IsInfoOnly: true }) return "Der Anbieter nennt kein Limit.";
        if (row.EmptyAt is not { } empty) return "In der letzten Stunde kein Verbrauch.";
        if (w.IsBalance) return $"Beim Tempo der letzten Stunde reicht es noch {Formatting.Span(empty - now)}.";
        return w.ResetAtUtc is { } reset && empty < reset
            ? $"Beim Tempo der letzten Stunde fehlen dir {Formatting.Span(reset - empty)} bis zum Reset."
            : "Beim Tempo der letzten Stunde reicht es bis zum Reset.";
    }

    private static string LimitName(QuotaWindow w) => WindowLayout.ShortLabel(w) switch
    {
        "Woche" => "Das Wochenlimit",
        "5 h" => "Das 5-Stunden-Limit",
        "Tag" => "Das Tageslimit",
        "Monat" => "Das Monatslimit",
        var other => $"Das Limit „{other}“"
    };

    // ------------------------------------------------------------------ wording

    /// <summary>Free share for a cell. "100 %" only when nothing is used, "0 %" only when the limit is reached.</summary>
    public static string FreeText(double? free)
    {
        if (free is not { } f) return "–";
        return f is < 1 and >= 0.995 ? "99 %" : Formatting.PercentShort(f);
    }

    private static readonly string[] Days = { "So", "Mo", "Di", "Mi", "Do", "Fr", "Sa" };

    /// <summary>Point in time as short as it stays unambiguous: "18:20" today, "Di 05:14" within
    /// the week, "04.01. 12:00" from the same weekday on.</summary>
    public static string At(DateTimeOffset at, DateTimeOffset now)
    {
        var t = at.ToOffset(TimeZoneInfo.Local.GetUtcOffset(at)).DateTime;
        t = t.AddSeconds(30); // 04:59:59.8 is five o'clock
        var days = (t.Date - now.ToOffset(TimeZoneInfo.Local.GetUtcOffset(now)).Date).Days;
        return days <= 0 ? $"{t:HH:mm}" : days < 7 ? $"{Days[(int)t.DayOfWeek]} {t:HH:mm}" : $"{t:dd.MM. HH:mm}";
    }

    /// <summary>One line for a successful connection test: "5 h 88 % frei, Woche 60 % frei".</summary>
    public static string Summary(AccountSnapshot snap) => string.Join(", ", snap.Windows.Where(w => !w.IsInfoOnly).Select(w => w.IsBalance
        ? Formatting.Money(w.Remaining, w.Unit)
        : $"{WindowLayout.ShortLabel(w)} {FreeText(FreeShare(w))} frei"));

    public static string ShortError(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return "Unbekannter Fehler";
        var brace = error.IndexOf('{');
        var e = (brace > 0 ? error[..brace] : error).Trim().TrimEnd('.', ':', '–', '-').Trim();
        return e.Length > 70 ? e[..70] + "…" : e;
    }
}
