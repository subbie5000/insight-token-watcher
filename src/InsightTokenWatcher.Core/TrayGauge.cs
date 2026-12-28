namespace InsightTokenWatcher.Core;

/// <summary>Signal dot on the tray icon.</summary>
public enum TrayDot { None, Tight, Blocked }

/// <summary>What the tray icon shows, shared by the Windows and the Linux app.</summary>
public static class TrayGauge
{
    /// <summary>
    /// Mean used fraction of the general week windows of all Anthropic accounts; null without
    /// data. Model-scoped weeks (e.g. Fable) do not count – a row of unused Fable windows would
    /// otherwise halve the value.
    /// </summary>
    public static double? WeekFraction(IEnumerable<AccountView> views)
    {
        var fractions = views
            .Where(v => v.Config.Provider == ProviderKind.Anthropic)
            .SelectMany(v => v.Display?.Windows ?? Enumerable.Empty<QuotaWindow>())
            .Where(w => w.Scope is null && (w.WindowMinutes ?? 0) >= WindowLayout.DayMinutes && w.UsedFraction is not null)
            .Select(w => w.UsedFraction!.Value)
            .ToList();
        return fractions.Count > 0 ? fractions.Average() : null;
    }

    /// <summary>The number on the icon: how much is still free on average, in percent.</summary>
    public static int? FreePercent(IEnumerable<AccountView> views) =>
        WeekFraction(views) is { } used ? (int)Math.Round((1 - used) * 100) : null;

    /// <summary>Red: an account is blocked or cannot be polled. Amber: one gets tight. Follows
    /// the same rule as the warnings, so icon, message and overview never disagree.</summary>
    public static TrayDot Dot(IEnumerable<AccountView> views, DateTimeOffset now)
    {
        var dot = TrayDot.None;
        foreach (var row in Overview.Build(views.ToList(), now).Rows)
        {
            if (Overview.Warning(row.View, now) is null) continue;
            if (row.State != RowState.Tight) return TrayDot.Blocked;
            dot = TrayDot.Tight;
        }
        return dot;
    }
}
