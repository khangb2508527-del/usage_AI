namespace AiUsage.Core;

/// <summary>
/// Pure row builder for the overlay. No WinForms dependency; unit-testable.
/// Every row stays on one line; the first cell is the row label (header, provider
/// tag, "Mới nhất", "BAL", "Hạn mức") so the overlay can color-code it. "BAL" stays
/// the internal id for compatibility; OverlayForm renders it as "Số dư".
/// </summary>
public static class AiOverlayRows
{
    private const string Dash = "\u2013";
    // Violet is intentionally not in OverlayPalette: it distinguishes OpenCode Go
    // from the cyan/teal provider tags without changing the shared palette API.
    private const int GoTagColor = unchecked((int)0xFFA78BFA);

    public static List<OverlayRow> Build(UsageSnapshot snapshot, AppSettings config, long nowMs,
        ProviderKind? flashProvider = null, long flashUntilMs = 0)
    {
        var rows = new List<OverlayRow>();
        var overlay = config.Overlay;
        var modules = overlay.Modules;
        var metrics = overlay.Metrics ?? new MetricsSettings();
        var schema = OverlaySchema.For(metrics);
        int warn = config.Alerts.WarnPercent;
        int hot = config.Alerts.HotPercent;

        bool Visible(ProviderKind kind) => modules.IsProviderVisible(kind);

        var providers = new Dictionary<ProviderKind, ProviderUsage>();
        foreach (var p in snapshot.Providers) providers[p.Provider] = p;

        if (modules.Providers)
        {
            // Stable order for every enabled provider, even when the snapshot has no
            // row for it: OR, ORCA, GO. A missing row gets an explicit reason instead
            // of silently disappearing.
            foreach (var kind in ProviderKindExtensions.All)
            {
                if (!Visible(kind)) continue;
                bool flash = flashProvider == kind && nowMs < flashUntilMs;
                rows.Add(providers.TryGetValue(kind, out var usage)
                    ? BuildProviderRow(usage, nowMs, metrics, flash)
                    : BuildMissingProviderRow(kind, config, metrics));
            }
        }

        if (modules.LastRequest && snapshot.LastEvent is { } last && Visible(last.Provider))
            rows.Add(BuildLastRow(last, nowMs, schema.ColumnCount));

        if (modules.GoQuota && Visible(ProviderKind.OpenCodeGo) && snapshot.GoQuota != null)
            rows.Add(BuildQuotaRow(snapshot.GoQuota, nowMs, warn, hot, schema.ColumnCount));

        var balances = snapshot.Balances.Where(b => Visible(b.Provider)).ToList();
        if (modules.Balance && balances.Count > 0)
            rows.Add(BuildBalanceRow(balances, nowMs, config.Alerts.LowBalanceUsd, schema.ColumnCount));

        if (rows.Count > 0) rows.Insert(0, BuildTitleRow(snapshot, schema.ColumnCount));

        foreach (var row in rows) row.Pad(schema.ColumnCount);
        return rows;
    }

    /// <summary>
    /// One dim title line instead of a column header: it says what the block is and
    /// which window it covers ("AI USAGE · HÔM NAY"). Values below carry their own
    /// units ("1.63K yêu cầu", "96.7% cache") so no lookup table is needed.
    /// </summary>
    private static OverlayRow BuildTitleRow(UsageSnapshot snapshot, int columns)
    {
        var row = new OverlayRow();
        string window = snapshot.Window switch
        {
            StatsWindow.Last24Hours => "24 GIỜ",
            StatsWindow.Session => "PHIÊN NÀY",
            _ => "HÔM NAY",
        };
        row.Add(OverlayCell.Of("AI USAGE · " + window, OverlayPalette.Dim,
            colSpan: Math.Max(1, columns)));
        return row;
    }

    private static OverlayRow BuildProviderRow(ProviderUsage p, long nowMs, MetricsSettings m, bool flash)
    {
        bool stale = p.Freshness == FreshnessStatus.Stale ||
                     p.Connection is ConnectionStatus.Locked or ConnectionStatus.Disconnected or ConnectionStatus.Error;
        if (stale || !p.HasUsageData)
            return BuildPlaceholderRow(p.Provider, "không có dữ liệu", m);

        int valueColor = HealthColor(p, flash);
        string req = FormatRequests(p);
        string age = p.LastRequestAtMs.HasValue
            ? Fmt.AgeCompact(nowMs, p.LastRequestAtMs) + " trước"
            : Dash;
        string tokens = p.InputTokens.HasValue || p.OutputTokens.HasValue
            ? Fmt.TokenPair(p.InputTokens, p.OutputTokens) + " tok"
            : Dash;
        string cache = p.CacheHitRate.HasValue ? Fmt.Percent(p.CacheHitRate) + " cache" : "cache " + Dash;
        string cost = FormatProviderCost(p);

        var row = new OverlayRow();
        row.Add(OverlayCell.Of(p.Provider.ToDisplay(), ProviderTagColor(p.Provider)));
        if (m.Requests) row.Add(OverlayCell.Of(req, valueColor));
        if (m.LastAge) row.Add(OverlayCell.Of(age, valueColor));
        if (m.Tokens) row.Add(OverlayCell.Of(tokens, valueColor));
        if (m.Cache) row.Add(OverlayCell.Of(cache, p.CacheHitRate.HasValue ? valueColor : OverlayPalette.Gray));
        if (m.Cost) row.Add(OverlayCell.Of(cost, valueColor));
        return row;
    }

    private static OverlayRow BuildMissingProviderRow(ProviderKind kind, AppSettings config, MetricsSettings m)
    {
        bool configured = config.Providers != null &&
                          config.Providers.TryGetValue(kind.ToId(), out var settings) &&
                          settings.Enabled;
        return BuildPlaceholderRow(kind, configured ? "không có dữ liệu" : "chưa cấu hình", m);
    }

    private static OverlayRow BuildPlaceholderRow(ProviderKind kind, string reason, MetricsSettings m)
    {
        var row = new OverlayRow();
        row.Add(OverlayCell.Of(kind.ToDisplay(), ProviderTagColor(kind)));
        int metricColumns = m.Enabled;
        if (metricColumns > 0)
            row.Add(OverlayCell.Of(Dash + " " + reason, OverlayPalette.Gray, colSpan: metricColumns));
        return row;
    }

    private static string FormatRequests(ProviderUsage p)
    {
        // Zero with partial coverage means "we cannot see this provider", not "it used
        // nothing": show a dash instead of a misleading 0.
        if (p.Requests == 0 && p.Coverage.IsPartial) return Dash;
        string suffix = p.IsRolling30Day ? " (30 ngày)" : "";
        if (p.Requests >= 1000)
            return Fmt.Count(p.Requests) + " yêu cầu" + suffix;
        return p.Requests.ToString(System.Globalization.CultureInfo.InvariantCulture) +
               " yêu cầu" + suffix;
    }

    private static string FormatProviderCost(ProviderUsage p)
    {
        if (p.AllowanceCost is > 0)
            return Fmt.Money(p.AllowanceCost, CostBasis.Exact, allowance: true);
        if (p.CostExact > 0 && p.CostEstimated > 0)
            return Fmt.Money(p.CostExact) + "+" + Fmt.Money(p.CostEstimated, CostBasis.Estimated);
        if (p.CostExact > 0)
            return Fmt.Money(p.CostExact);
        if (p.CostEstimated > 0)
            return Fmt.Money(p.CostEstimated, CostBasis.Estimated);
        return Dash;
    }

    private static OverlayRow BuildLastRow(UsageEvent e, long nowMs, int columns)
    {
        int color = e.Status == RequestStatus.Success ? OverlayPalette.White : OverlayPalette.Orange;
        string model = Fmt.ShortModel(e.ActualModel ?? e.RequestedModel, 28) +
                       " (" + e.Provider.ToLabel() + ")";
        string cache = e.CacheHitRate.HasValue ? "cache " + Fmt.Percent(e.CacheHitRate) : "cache –";
        string cost = e.CostBasis switch
        {
            CostBasis.Exact => Fmt.Money(e.CostUsd),
            CostBasis.Estimated => Fmt.Money(e.CostUsd, CostBasis.Estimated),
            _ => "–",
        };
        if (e.AllowanceCostUsd is > 0)
            cost = Fmt.Money(e.AllowanceCostUsd, CostBasis.Exact, allowance: true);

        string text = "Mới nhất · " + model +
                      " · " + Fmt.TokenPair(
                          e.InputTotalTokensNormalized ?? e.PromptTokensReported, e.OutputTokens)
                          .Replace(" → ", "→") + " tok" +
                      " · " + cache +
                      " · " + cost;

        // One full-width line: the model name is long, and keeping it in the label+5-column
        // grid made the last column absorb a deficit that pushed the whole HUD ~950px wide.
        var row = new OverlayRow();
        row.Add(OverlayCell.Of(text, color, colSpan: Math.Max(1, columns)));
        return row;
    }

    private static OverlayRow BuildQuotaRow(QuotaSnapshot q, long nowMs, int warn, int hot, int cols)
    {
        bool stale = nowMs - q.CapturedAtMs > 3 * 20_000L;
        string status = stale ? Dash : (string.IsNullOrWhiteSpace(q.Status) ? "ổn" : q.Status!);
        int statusColor = stale ? OverlayPalette.Gray
            : status.Contains("limit", StringComparison.OrdinalIgnoreCase) ? OverlayPalette.Red
            : OverlayPalette.Green;

        var row = new OverlayRow();
        row.Add(OverlayCell.Of("Hạn mức", OverlayPalette.Teal));
        if (cols <= 1) return row;

        if (cols >= 6)
        {
            int c5 = stale ? OverlayPalette.Gray : Thresholds.ColorForPercent(q.RollingPercent, warn, hot);
            int cw = stale ? OverlayPalette.Gray : Thresholds.ColorForPercent(q.WeeklyPercent, warn, hot);
            int cm = stale ? OverlayPalette.Gray : Thresholds.ColorForPercent(q.MonthlyPercent, warn, hot);
            row.Add(OverlayCell.Of("5 giờ " + Fmt.Percent(q.RollingPercent), c5));
            row.Add(OverlayCell.Of("tuần " + Fmt.Percent(q.WeeklyPercent), cw));
            row.Add(OverlayCell.Of("tháng " + Fmt.Percent(q.MonthlyPercent), cm));
            row.Add(OverlayCell.Of("còn " + Fmt.Countdown(nowMs, q.ResetsAtMs), stale ? OverlayPalette.Gray : OverlayPalette.White));
            row.Add(OverlayCell.Of(status, statusColor));
            return row;
        }

        // Fewer metric columns: collapse the quota details into the remaining span.
        string text = "5 giờ " + Fmt.Percent(q.RollingPercent) +
                      "  tuần " + Fmt.Percent(q.WeeklyPercent) +
                      "  tháng " + Fmt.Percent(q.MonthlyPercent) +
                      "  còn " + Fmt.Countdown(nowMs, q.ResetsAtMs) +
                      "  " + status;
        row.Add(OverlayCell.Of(text, stale ? OverlayPalette.Gray : OverlayPalette.White,
            colSpan: cols - 1));
        return row;
    }

    private static OverlayRow BuildBalanceRow(IReadOnlyList<BalanceInfo> balances, long nowMs,
        double low, int cols)
    {
        var ordered = balances.OrderBy(b => b.Provider).ToList();
        var primary = ordered[0];
        long? newest = ordered.Max(b => (long?)b.CapturedAtMs);
        bool stale = newest.HasValue && nowMs - newest.Value > 3 * 60_000L;

        string text = "\u00b7 " + string.Join(" \u00b7 ", ordered.Select(b => b.Label + " " + Fmt.MoneyShort(b.AmountUsd)))
                      + " \u00b7 cập nhật " + Fmt.AgeCompact(nowMs, newest) + " trước";

        var row = new OverlayRow();
        // "BAL" stays as the internal row id so existing consumers keep working;
        // OverlayForm renders it as "Số dư" for the user.
        row.Add(OverlayCell.Of("BAL", OverlayPalette.Teal));
        if (cols <= 1) return row;

        row.Add(OverlayCell.Of(text,
            stale ? OverlayPalette.Gray : Thresholds.ColorForBalance(primary.AmountUsd, low),
            colSpan: cols - 1));
        return row;
    }

    private static int ProviderTagColor(ProviderKind kind) => kind switch
    {
        ProviderKind.OpenRouter => OverlayPalette.Cyan,
        ProviderKind.OrcaRouter => OverlayPalette.Teal,
        ProviderKind.OpenCodeGo => GoTagColor,
        _ => OverlayPalette.Gray,
    };

    private static int HealthColor(ProviderUsage p, bool flash)
    {
        if (flash) return OverlayPalette.AccentFlash;
        if (p.Connection == ConnectionStatus.Locked) return OverlayPalette.Gray;
        if (p.Connection == ConnectionStatus.Disconnected || p.Connection == ConnectionStatus.Error)
            return OverlayPalette.Gray;
        if (p.Connection == ConnectionStatus.NeedsAttention) return OverlayPalette.Yellow;
        if (p.Freshness == FreshnessStatus.Stale) return OverlayPalette.Gray;
        if (p.IsDemo) return OverlayPalette.Cyan;
        return OverlayPalette.Green;
    }
}
