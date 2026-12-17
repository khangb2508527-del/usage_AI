namespace AiUsage.Core;

public sealed class UsageSnapshot
{
    public long GeneratedAtMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public StatsWindow Window { get; set; }
    public long WindowStartMs { get; set; }
    public long WindowEndMs { get; set; }
    public IReadOnlyList<ProviderUsage> Providers { get; set; } = Array.Empty<ProviderUsage>();
    public UsageEvent? LastEvent { get; set; }
    public QuotaSnapshot? GoQuota { get; set; }
    public IReadOnlyList<BalanceInfo> Balances { get; set; } = Array.Empty<BalanceInfo>();
    public bool VaultLocked { get; set; }
    public bool Demo { get; set; }
    public bool GatewayRunning { get; set; }
    public int GatewayPort { get; set; }
    public long GatewayRequests { get; set; }
    public long? SessionStartMs { get; set; }

    /// <summary>
    /// How much of <see cref="WindowStartMs"/>..<see cref="WindowEndMs"/> is actually
    /// backed by rows. Dashboard consumers MUST read this before rendering a zero:
    /// <see cref="UsageCoverage.IsPartial"/> with a zero total means "we cannot see the
    /// traffic", not "the account used nothing".
    /// </summary>
    public UsageCoverage Coverage { get; set; } = new();

    /// <summary>
    /// OpenRouter key-level stats from <c>GET /key</c> (daily/weekly/monthly spend,
    /// key limit, free-model requests) plus the key label / last4 / is_management_key.
    /// Key-scoped: never mix it with workspace-wide /activity totals.
    /// </summary>
    public KeyUsageSnapshot? OpenRouterKey { get; set; }

    public ProviderUsage? For(ProviderKind provider) =>
        Providers.FirstOrDefault(p => p.Provider == provider);
}

/// <summary>
/// First-class data-coverage state. It answers "what does the dashboard actually
/// know?" so a provider that cannot be read is never rendered as a real zero.
/// </summary>
public sealed class UsageCoverage
{
    /// <summary>
    /// <c>"activity"</c> = OpenRouter 30-day /activity rollups (workspace-wide, UTC-day
    /// granular), <c>"gateway"</c> = only requests that passed through the local gateway,
    /// <c>"key"</c> = only the per-key counters from /key, <c>"none"</c> = no rows at all.
    /// </summary>
    public string Source { get; set; } = "none";

    /// <summary>First instant (UTC ms) covered by at least one row, null when unknown.</summary>
    public long? CoveredFromUtcMs { get; set; }

    /// <summary>Last instant (UTC ms) covered by at least one row, null when unknown.</summary>
    public long? CoveredToUtcMs { get; set; }

    /// <summary>
    /// True when the rows do not cover the whole requested window (always true for
    /// gateway-only data, and true when /activity has never been imported).
    /// </summary>
    public bool IsPartial { get; set; } = true;

    /// <summary>
    /// True when full history requires a management/provisioning key that is not
    /// configured. With gateway-only rows this is the reason totals undercount.
    /// </summary>
    public bool NeedsManagementKey { get; set; }

    /// <summary>Number of requests represented by /activity rows in the window.</summary>
    public long AnalyticsRequests { get; set; }

    /// <summary>Number of requests represented by local gateway rows in the window.</summary>
    public long GatewayRequests { get; set; }

    /// <summary>When the last history import was attempted (success or not).</summary>
    public long? LastImportAttemptAtMs { get; set; }

    /// <summary>When the last history import actually stored rows.</summary>
    public long? LastImportSuccessAtMs { get; set; }

    /// <summary>Why coverage is partial, in user-facing words. Null when complete.</summary>
    public string? Reason { get; set; }
}

public sealed class ProviderUsage
{
    public ProviderKind Provider { get; set; }
    public string AccountId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public long Requests { get; set; }
    public long Failed { get; set; }
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public long? CachedReadTokens { get; set; }
    public long? CacheWriteTokens { get; set; }
    public long? CacheEligibleTokens { get; set; }
    public double CostExact { get; set; }
    public double CostEstimated { get; set; }
    public double? AllowanceCost { get; set; }
    public long CostUnavailableRequests { get; set; }
    public long CacheKnownRequests { get; set; }
    public long CacheHitRequests { get; set; }
    public double? CacheHitRate { get; set; }
    public long? LastRequestAtMs { get; set; }
    public long? LastSuccessAtMs { get; set; }
    public long? LastEventAtMs { get; set; }
    public FreshnessStatus Freshness { get; set; } = FreshnessStatus.Unavailable;
    public ConnectionStatus Connection { get; set; } = ConnectionStatus.Unknown;
    public bool IsRolling30Day { get; set; }
    public bool IsDemo { get; set; }
    public long? DataCapturedAtMs { get; set; }
    public string? StatusMessage { get; set; }
    public int PollSeconds { get; set; } = 30;

    /// <summary>Coverage of this provider's numbers (see <see cref="UsageCoverage"/>).</summary>
    public UsageCoverage Coverage { get; set; } = new();

    public double? TotalCostForDisplay =>
        CostExact > 0 || CostEstimated > 0 ? CostExact + CostEstimated : null;

    /// <summary>
    /// False when a zero request total means "we cannot see this provider" rather than
    /// "the account used nothing". UI should show a dash/notice, never 0.
    /// </summary>
    public bool HasUsageData => !(Requests == 0 && Coverage.IsPartial);

    /// <summary>Input + output tokens currently summed for this provider's window.</summary>
    public long? TotalTokens => InputTokens.HasValue || OutputTokens.HasValue
        ? (InputTokens ?? 0) + (OutputTokens ?? 0)
        : null;

    /// <summary>
    /// Blended price per 1M tokens: total cost / total tokens * 1e6, computed from the
    /// unrounded sums (never from per-row averages).
    /// </summary>
    public double? BlendedCostPerMillionTokens =>
        TotalTokens is > 0 && TotalCostForDisplay is { } cost ? cost / TotalTokens.Value * 1_000_000d : null;
}

public sealed class BalanceInfo
{
    public ProviderKind Provider { get; set; }
    public string Label { get; set; } = "";
    public double? AmountUsd { get; set; }
    public string? CurrencyLabel { get; set; }
    public long CapturedAtMs { get; set; }
    public FreshnessStatus Freshness { get; set; } = FreshnessStatus.Unavailable;

    /// <summary><c>"credits"</c> or <c>"key_limit"</c>; see <see cref="BalanceSnapshot.Source"/>.</summary>
    public string? Source { get; set; }

    /// <summary>Account credits bought (<c>/credits</c> total_credits) when known.</summary>
    public double? CreditsTotalUsd { get; set; }

    /// <summary>Account credits consumed (<c>/credits</c> total_usage) when known.</summary>
    public double? CreditsUsageUsd { get; set; }
}

public sealed class KpiTotals
{
    public long Requests { get; set; }
    public long Failed { get; set; }
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public long? ReasoningTokens { get; set; }
    public long? CachedReadTokens { get; set; }
    public long? CacheWriteTokens { get; set; }
    public double CostExact { get; set; }
    public double CostEstimated { get; set; }
    public long CostUnavailableRequests { get; set; }
    public long CacheKnownRequests { get; set; }
    public long CacheHitRequests { get; set; }
    public double? CacheHitRate { get; set; }
    public long? LastRequestAtMs { get; set; }
    public long? LastSuccessAtMs { get; set; }
    public long? LastObservedAtMs { get; set; }

    public long? TotalTokens => InputTokens.HasValue || OutputTokens.HasValue
        ? (InputTokens ?? 0) + (OutputTokens ?? 0)
        : null;

    /// <summary>Total cost / total tokens * 1e6, from unrounded sums.</summary>
    public double? BlendedCostPerMillionTokens =>
        TotalTokens is > 0 && CostExact + CostEstimated > 0
            ? (CostExact + CostEstimated) / TotalTokens.Value * 1_000_000d
            : null;
}

public sealed class TrendPoint
{
    public long BucketStartMs { get; set; }
    public ProviderKind Provider { get; set; }
    public long Requests { get; set; }
    public long Failed { get; set; }
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public long? CachedReadTokens { get; set; }
    public double CostExact { get; set; }
    public double CostEstimated { get; set; }
}

public sealed class ModelBreakdown
{
    public string Model { get; set; } = "";
    public ProviderKind Provider { get; set; }
    public long Requests { get; set; }
    public long? InputTokens { get; set; }
    public long? OutputTokens { get; set; }
    public double CostExact { get; set; }
    public double CostEstimated { get; set; }
}

public sealed class EventFilter
{
    public ProviderKind? Provider { get; set; }
    public RequestStatus? Status { get; set; }
    public string? ModelContains { get; set; }
    public CaptureSource? CaptureSource { get; set; }
    public long? FromMs { get; set; }
    public long? ToMs { get; set; }
    public string? Search { get; set; }
    public int Offset { get; set; }
    public int Limit { get; set; } = 200;

    /// <summary>
    /// When false (default) rows superseded by an /activity rollup are hidden, so list
    /// totals match the dashboard. Set true for an audit view of raw gateway rows.
    /// </summary>
    public bool IncludeSuperseded { get; set; }
}

public sealed class EventPage
{
    public List<UsageEvent> Events { get; set; } = new();

    /// <summary>Number of rows matched (an /activity row is one row for N requests).</summary>
    public long TotalCount { get; set; }

    /// <summary>SUM(request_count) of the rows matched: what the KPI cards count.</summary>
    public long TotalRequests { get; set; }

    public int Offset { get; set; }
    public int Limit { get; set; }
}

public sealed class ProviderHealth
{
    public ProviderKind Provider { get; set; }
    public string DisplayName { get; set; } = "";
    public ConnectionStatus Status { get; set; }
    public long? LastSyncAtMs { get; set; }
    public string? LastError { get; set; }
    public long? LatestDataAtMs { get; set; }
    public string? Source { get; set; }
    public int PollSeconds { get; set; }
    public bool Enabled { get; set; }
}
