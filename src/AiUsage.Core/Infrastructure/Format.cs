using System.Globalization;

namespace AiUsage.Core;

public static class Fmt
{
    /// <summary>Placeholder for a value that was not measured. Never render a real "0" in its place.</summary>
    public const string Missing = "\u2014";

    private static readonly string[] CompactSuffixes = { "", "K", "M", "B", "T" };
    private static readonly string[] ByteSuffixes = { "B", "KB", "MB", "GB", "TB" };

    public static string Tokens(double? value) => Compact(value);

    public static string Tokens(long? value) => Compact((double?)value);

    /// <summary>Request/event counts use the same K/M/B scale as tokens ("1.48K", "241M").</summary>
    public static string Count(long value) => Compact(value);

    public static string Count(long? value) => Compact((double?)value);

    public static string Count(double? value) => Compact(value);

    /// <summary>Three significant digits: 1.48K, 92.1M, 241M, 1.02B.</summary>
    private static string Compact(double? value)
    {
        if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value)) return Missing;
        double v = value.Value;
        if (v < 0) return Missing;
        if (v < 1) return v == 0 ? "0" : v.ToString("0.##", CultureInfo.InvariantCulture);
        int unit = 0;
        double scaled = v;
        while (scaled >= 999.5 && unit < CompactSuffixes.Length - 1)
        {
            scaled /= 1000d;
            unit++;
        }
        if (unit == 0) return Math.Round(scaled, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
        return Significant(scaled) + CompactSuffixes[unit];
    }

    private static string Significant(double value)
    {
        if (value < 10) return value.ToString("0.##", CultureInfo.InvariantCulture);
        if (value < 100) return value.ToString("0.#", CultureInfo.InvariantCulture);
        return value.ToString("0", CultureInfo.InvariantCulture);
    }

    /// <summary>File sizes keep a space before the unit ("0 B", "1.5 MB").</summary>
    public static string Bytes(long? bytes)
    {
        if (!bytes.HasValue || bytes.Value < 0) return Missing;
        double value = bytes.Value;
        int unit = 0;
        while (value >= 1024 && unit < ByteSuffixes.Length - 1)
        {
            value /= 1024d;
            unit++;
        }
        string number = unit == 0
            ? value.ToString("0", CultureInfo.InvariantCulture)
            : value < 10
                ? value.ToString("0.0", CultureInfo.InvariantCulture)
                : value.ToString("0", CultureInfo.InvariantCulture);
        return number + " " + ByteSuffixes[unit];
    }

    public static string TokenPair(long? input, long? output) =>
        Tokens(input) + " \u2192 " + Tokens(output);

    public static string Age(long nowMs, long? thenMs)
    {
        if (!thenMs.HasValue) return Missing;
        long delta = Math.Max(0, nowMs - thenMs.Value);
        long s = delta / 1000;
        if (s < 60) return s + "s";
        long m = s / 60;
        if (m < 60) return m + "m " + (s % 60).ToString("00") + "s";
        long h = m / 60;
        if (h < 24) return h + "h " + (m % 60).ToString("00") + "m";
        long d = h / 24;
        return d + "d " + (h % 24) + "h";
    }

    /// <summary>
    /// Overlay-friendly age without the space between units: "6h39m", "2m05s".
    /// The overlay is one line per row, so the compact form keeps the row readable.
    /// </summary>
    public static string AgeCompact(long nowMs, long? thenMs) =>
        Age(nowMs, thenMs).Replace(" ", "");

    public static string Countdown(long nowMs, long? thenMs)
    {
        if (!thenMs.HasValue) return Missing;
        long delta = Math.Max(0, thenMs.Value - nowMs);
        long s = delta / 1000;
        if (s < 60) return s + "s";
        long m = s / 60;
        if (m < 60) return m + "m";
        long h = m / 60;
        if (h < 24) return h + "h " + (m % 60).ToString("00") + "m";
        return (h / 24) + "d " + (h % 24) + "h";
    }

    public static string Percent(double? value, string prefix = "")
    {
        if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value)) return Missing;
        return prefix + value.Value.ToString(value.Value >= 100 ? "0" : "0.#", CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>
    /// Cost with 2 decimals from $0.01 up and significant digits below it, so a
    /// blended $/1M of 1.58 / 241M renders $0.0066 instead of being rounded to $0.01.
    /// The currency symbol is always a prefix.
    /// </summary>
    public static string Money(double? value, CostBasis basis = CostBasis.Exact, bool allowance = false)
    {
        if (!value.HasValue || double.IsNaN(value.Value) || double.IsInfinity(value.Value)) return Missing;
        string prefix = allowance ? "A$" : basis == CostBasis.Estimated ? "~$" : "$";
        double v = value.Value;
        double magnitude = Math.Abs(v);
        if (magnitude < 0.00000005) return prefix + "0";
        string number;
        if (magnitude >= 1000) number = v.ToString("N2", CultureInfo.InvariantCulture);
        else if (magnitude >= 0.01) number = v.ToString("0.00", CultureInfo.InvariantCulture);
        else if (magnitude >= 0.001) number = TrimZeros(v.ToString("0.0000", CultureInfo.InvariantCulture));
        else if (magnitude >= 0.00001) number = TrimZeros(v.ToString("0.000000", CultureInfo.InvariantCulture));
        else number = TrimZeros(v.ToString("0.0000000", CultureInfo.InvariantCulture));
        return prefix + number;
    }

    /// <summary>Balances use the same significant-digit rule as <see cref="Money"/>.</summary>
    public static string MoneyShort(double? value, CostBasis basis = CostBasis.Exact, bool allowance = false) =>
        Money(value, basis, allowance);

    private static string TrimZeros(string number)
    {
        if (!number.Contains('.')) return number;
        return number.TrimEnd('0').TrimEnd('.');
    }

    public static string Duration(long? ms)
    {
        if (!ms.HasValue || ms.Value < 0) return Missing;
        if (ms.Value < 1000) return ms.Value + "ms";
        return (ms.Value / 1000d).ToString("0.0", CultureInfo.InvariantCulture) + "s";
    }

    public static string ShortModel(string? model, int max = 22)
    {
        if (string.IsNullOrWhiteSpace(model)) return Missing;
        string m = model;
        int slash = m.LastIndexOf('/');
        if (slash >= 0 && slash + 1 < m.Length) m = m[(slash + 1)..];
        return m.Length <= max ? m : m[..Math.Max(1, max - 1)] + "\u2026";
    }

    public static string LocalTime(long? utcMs)
    {
        if (!utcMs.HasValue) return Missing;
        return DateTimeOffset.FromUnixTimeMilliseconds(utcMs.Value).ToLocalTime()
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    public static string LocalTimeShort(long? utcMs)
    {
        if (!utcMs.HasValue) return Missing;
        return DateTimeOffset.FromUnixTimeMilliseconds(utcMs.Value).ToLocalTime()
            .ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    }

    public static string LocalDate(long? utcMs)
    {
        if (!utcMs.HasValue) return Missing;
        return DateTimeOffset.FromUnixTimeMilliseconds(utcMs.Value).ToLocalTime()
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>Blended price per 1M tokens: cost / tokens * 1e6. Rounds at display time only.</summary>
    public static string PerMillion(double? cost, long? tokens)
    {
        if (!cost.HasValue || tokens is not > 0) return Missing;
        double perMillion = cost.Value / tokens.Value * 1_000_000d;
        return "$" + perMillion.ToString(perMillion < 1 ? "0.0000" : "0.00",
            CultureInfo.InvariantCulture);
    }
}

public static class StatsWindowRange
{
    /// <summary>UTC midnight (epoch ms) of the UTC day containing <paramref name="ms"/>.</summary>
    public static long UtcDayStart(long ms) => ms - (ms % 86_400_000L);

    /// <summary>
    /// Resolves a stats window. Every window is anchored on UTC day boundaries because
    /// OpenRouter /activity rows only exist per UTC day: a purely local "today" would
    /// silently exclude the row that holds the user's local morning (GMT+7 midnight is
    /// 17:00 UTC of the previous day).
    /// </summary>
    public static TimeRange Resolve(StatsWindow window, long nowMs, long? sessionStartMs)
    {
        switch (window)
        {
            case StatsWindow.Last24Hours:
                return new TimeRange(nowMs - 24L * 3600 * 1000, nowMs);
            case StatsWindow.Session:
                return new TimeRange(sessionStartMs ?? nowMs, nowMs);
            default:
                return Today(nowMs);
        }
    }

    /// <summary>
    /// "Today" = every UTC day that overlaps the local calendar day. On GMT+7 the local
    /// day starts 17:00 UTC the previous day, so the window starts at 00:00 UTC of that
    /// previous day; otherwise a GMT+7 morning (or any import right after local midnight)
    /// would render an empty window even though /activity has rows for it.
    /// </summary>
    public static TimeRange Today(long nowMs, TimeZoneInfo? timeZone = null)
    {
        var tz = timeZone ?? TimeZoneInfo.Local;
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(nowMs), tz);
        long localMidnight = new DateTimeOffset(local.Date, tz.GetUtcOffset(local.DateTime))
            .ToUnixTimeMilliseconds();
        return new TimeRange(UtcDayStart(Math.Min(localMidnight, nowMs)), nowMs);
    }

    /// <summary>Last <paramref name="days"/> UTC days including today (7d / 30d ranges).</summary>
    public static TimeRange LastUtcDays(int days, long nowMs)
    {
        int n = Math.Clamp(days, 1, 400);
        return new TimeRange(UtcDayStart(nowMs) - (n - 1) * 86_400_000L, nowMs);
    }

    /// <summary>
    /// The window of the same length immediately before <paramref name="range"/>, used
    /// for deltas. Callers must check <see cref="Db.HasRowsInRange"/> before rendering
    /// "no prior data".
    /// </summary>
    public static TimeRange Previous(TimeRange range)
    {
        long span = Math.Max(1, range.ToMs - range.FromMs);
        return new TimeRange(range.FromMs - span, Math.Max(range.FromMs - 1, range.FromMs - span));
    }
}

public static class Thresholds
{
    public static int ColorForPercent(double? percent, int warn = 70, int hot = 90)
    {
        if (!percent.HasValue) return OverlayPalette.Gray;
        if (percent.Value >= 100) return OverlayPalette.Red;
        if (percent.Value >= hot) return OverlayPalette.Red;
        if (percent.Value >= warn) return OverlayPalette.Orange;
        return OverlayPalette.Green;
    }

    public static int ColorForBalance(double? balance, double low)
    {
        if (!balance.HasValue) return OverlayPalette.Gray;
        if (balance.Value <= 0) return OverlayPalette.Red;
        if (balance.Value <= low) return OverlayPalette.Orange;
        return OverlayPalette.Green;
    }
}
