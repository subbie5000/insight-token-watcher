namespace InsightTokenWatcher.Core;

/// <summary>How a row presents an account's windows: short window | long window, or one spanning value.</summary>
public sealed class RowLayout
{
    public QuotaWindow? Short { get; set; }
    public QuotaWindow? Long { get; set; }

    /// <summary>Balance or info value shown across both cells.</summary>
    public QuotaWindow? Span { get; set; }

    /// <summary>Model-scoped window for the model column (e.g. the Fable week).</summary>
    public QuotaWindow? Model { get; set; }

    public List<QuotaWindow> Extras { get; } = new();
}

public static class WindowLayout
{
    public const double DayMinutes = 1440;

    /// <summary>
    /// The model family the model column stands for: the scope most accounts report (today
    /// "Fable"). Null = nobody reports a model-scoped limit → there is no such column.
    /// </summary>
    public static string? ColumnScope(IEnumerable<AccountView> views) =>
        views.SelectMany(v => v.Display?.Windows ?? Enumerable.Empty<QuotaWindow>())
            .Where(w => w.Scope is { Length: > 0 } && (w.WindowMinutes ?? 0) > DayMinutes)
            .GroupBy(w => w.Scope!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First().Scope)
            .FirstOrDefault();

    /// <summary>
    /// Short windows (≤ 1 day, e.g. 5 h) go left, long windows (week) right, so the same
    /// kind of window lines up across all accounts. Balances/info span both cells. A long
    /// window limited to <paramref name="columnScope"/> goes to the model column; other
    /// model-scoped windows are extras – they never take the place of a general window.
    /// </summary>
    public static RowLayout Classify(IReadOnlyList<QuotaWindow> windows, string? columnScope = null)
    {
        var r = new RowLayout
        {
            Span = windows.FirstOrDefault(w => w.IsBalance) ?? windows.FirstOrDefault(w => w.IsInfoOnly)
        };

        var unknown = new List<QuotaWindow>();
        foreach (var w in windows)
        {
            if (ReferenceEquals(w, r.Span)) continue;
            if (r.Span is not null || w.IsBalance || w.IsInfoOnly)
            {
                r.Extras.Add(w);
                continue;
            }

            if (w.Scope is not null)
            {
                if (r.Model is null && columnScope is not null && (w.WindowMinutes ?? 0) > DayMinutes &&
                    w.Scope.Equals(columnScope, StringComparison.OrdinalIgnoreCase))
                    r.Model = w;
                else
                    r.Extras.Add(w);
                continue;
            }

            if (w.WindowMinutes is { } m)
            {
                if (m <= DayMinutes)
                {
                    if (r.Short is null) r.Short = w; else r.Extras.Add(w);
                }
                else
                {
                    if (r.Long is null) r.Long = w; else r.Extras.Add(w);
                }
            }
            else unknown.Add(w);
        }

        // windows of unknown length only fill what is left – before, one listed first (e.g. a
        // monthly MCP quota without a known unit) took the "5 h" column from the real 5 h window
        foreach (var w in unknown)
        {
            if (r.Short is null) r.Short = w;
            else if (r.Long is null) r.Long = w;
            else r.Extras.Add(w);
        }
        return r;
    }

    /// <summary>Compact cell label: "5 h", "Woche", "Tag", …; falls back to the window label.</summary>
    public static string ShortLabel(QuotaWindow w)
    {
        if (w.IsBalance) return "Guthaben";
        // "Fable" – not "Woche", which would read like the general week window
        if (w.Scope is { Length: > 0 } scope) return (w.WindowMinutes ?? 0) > DayMinutes ? scope : w.Label;
        if (w.WindowMinutes is not { } m || m <= 0) return w.Label;
        if (Math.Abs(m - 10080) < 1) return "Woche";
        if (Math.Abs(m - 1440) < 1) return "Tag";
        if (Math.Abs(m - 43200) < 1) return "Monat";
        if (m % 1440 == 0) return $"{m / 1440:0} Tage";
        if (m % 60 == 0) return $"{m / 60:0} h";
        return $"{m:0} min";
    }
}
