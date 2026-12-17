namespace AiUsage.Core;

/// <summary>
/// Window-over-window comparison helpers. "No prior data" is a statement about rows,
/// not about a numeric delta, so it is driven by <see cref="HasPriorData"/>: the UI may
/// only show it when the previous window really contains zero live rows.
/// </summary>
public static class StatsComparison
{
    /// <summary>
    /// Previous window of the same length plus whether it has any live rows at all.
    /// </summary>
    public static (TimeRange Previous, bool HasPriorData) PreviousWindow(
        Db db, ProviderKind provider, TimeRange current)
    {
        var previous = StatsWindowRange.Previous(current);
        return (previous, db.HasRowsInRange(provider, previous.FromMs, previous.ToMs));
    }

    /// <summary>
    /// Percent change between two totals. Null when the previous window has no data or
    /// when the baseline is zero: callers must then render "no prior data", not "-100%".
    /// </summary>
    public static double? PercentChange(double current, double previous, bool hasPriorData)
    {
        if (!hasPriorData || previous == 0) return null;
        return (current - previous) * 100d / previous;
    }
}
