namespace AiUsage.Core;

/// <summary>
/// Canonical request event. Unknown values are null, never zero.
/// Provider-reported fields are stored separately from normalized fields.
/// </summary>
public sealed class UsageEvent
{
    public string Id { get; set; } = Guid.NewGuid().ToString("D");
    public string ProviderAccountId { get; set; } = "";
    public ProviderKind Provider { get; set; }
    public string? ProviderRequestId { get; set; }
    public string LocalCorrelationId { get; set; } = Guid.NewGuid().ToString("D");
    public string? RequestedModel { get; set; }
    public string? ActualModel { get; set; }
    public RequestStatus Status { get; set; } = RequestStatus.Unknown;

    public long? RequestStartedAtMs { get; set; }
    public long? FirstByteAtMs { get; set; }
    public long? CompletedAtMs { get; set; }
    public long? ProviderCreatedAtMs { get; set; }
    public long LocallyObservedAtMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long? DurationMs { get; set; }
    public long? TtftMs { get; set; }

    public long? InputTokensReported { get; set; }
    public long? PromptTokensReported { get; set; }
    public long? InputTotalTokensNormalized { get; set; }
    public long? InputUncachedTokensNormalized { get; set; }
    public long? CacheEligibleTokens { get; set; }
    public long? CachedReadTokens { get; set; }
    public long? CacheWriteTokens { get; set; }
    public long? CacheWriteTokens5m { get; set; }
    public long? CacheWriteTokens1h { get; set; }
    public long? OutputTokens { get; set; }
    public long? ReasoningTokens { get; set; }
    public long? TotalTokensReported { get; set; }

    /// <summary>
    /// Number of provider requests represented by this row. Always 1 for a locally
    /// captured request; analytics rollups (for example OpenRouter /activity) can
    /// represent several requests in a single daily row.
    /// </summary>
    public long RequestCount { get; set; } = 1;

    public double? CacheHitRate { get; set; }
    public string? CacheHitRateBasis { get; set; }
    public string? ResponseCacheStatus { get; set; }

    public double? CostUsd { get; set; }
    public CostBasis CostBasis { get; set; } = CostBasis.Unavailable;
    public double? ListCostUsd { get; set; }
    public double? AllowanceCostUsd { get; set; }
    public string? BillingSource { get; set; }

    public CaptureSource CaptureSource { get; set; } = CaptureSource.LocalGateway;
    public long? ReconciledAtMs { get; set; }
    public string? RawUsageJson { get; set; }

    /// <summary>
    /// True when a provider analytics rollup (for example an OpenRouter /activity
    /// day+model row) already accounts for this request. Superseded rows are kept on
    /// disk for auditing but are excluded from every aggregate, trend and list total.
    /// </summary>
    public bool IsSuperseded { get; set; }

    /// <summary>When the row was marked <see cref="IsSuperseded"/>.</summary>
    public long? SupersededAtMs { get; set; }
    public long CreatedAtMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long UpdatedAtMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public long? EffectiveCompletedAtMs => CompletedAtMs ?? LocallyObservedAtMs;

    public UsageEvent Clone() => (UsageEvent)MemberwiseClone();
}

public sealed class QuotaSnapshot
{
    public ProviderKind Provider { get; set; } = ProviderKind.OpenCodeGo;
    public double? RollingPercent { get; set; }
    public double? WeeklyPercent { get; set; }
    public double? MonthlyPercent { get; set; }
    public string? Status { get; set; }
    public long? ResetsAtMs { get; set; }
    public long CapturedAtMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long? ProviderTimestampMs { get; set; }
    public string? RawJson { get; set; }
}

public sealed class BalanceSnapshot
{
    public ProviderKind Provider { get; set; }
    public double? AmountUsd { get; set; }
    public string Label { get; set; } = "OR";
    public string? CurrencyLabel { get; set; }
    public long CapturedAtMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long? ProviderTimestampMs { get; set; }
    public string? RawJson { get; set; }

    /// <summary>
    /// Where <see cref="AmountUsd"/> came from: <c>"credits"</c> (account credits
    /// minus usage, workspace-wide, exact to the cent) or <c>"key_limit"</c>
    /// (<c>/key</c> <c>limit_remaining</c>, a per-key fallback).
    /// </summary>
    public string? Source { get; set; }

    /// <summary>Account credits bought, straight from <c>/credits</c> (<c>total_credits</c>).</summary>
    public double? CreditsTotalUsd { get; set; }

    /// <summary>Account credits consumed, straight from <c>/credits</c> (<c>total_usage</c>).</summary>
    public double? CreditsUsageUsd { get; set; }

    /// <summary>
    /// Per-key stats parsed from <c>/key</c> (daily/weekly/monthly spend, key limit,
    /// free-model request counter). Null when the provider exposes none or the call failed.
    /// This is key-scoped usage, not the workspace-wide /activity total.
    /// </summary>
    public KeyUsageSnapshot? Key { get; set; }
}

/// <summary>
/// Snapshot of one OpenRouter key as reported by <c>GET /key</c>. Every field is
/// nullable because OpenRouter omits what does not apply (a key without a limit has
/// no <c>limit_remaining</c>). <see cref="UsageUsd"/> and friends are key-scoped:
/// a workspace-wide spend figure only exists in <c>/credits</c> and <c>/activity</c>.
/// </summary>
public sealed class KeyUsageSnapshot
{
    /// <summary>
    /// Always <c>"key"</c>: these numbers come from <c>GET /key</c> and are scoped to one
    /// key, not to the workspace. Never mix with /activity totals.
    /// </summary>
    public string Scope { get; set; } = "key";

    /// <summary>Human label OpenRouter attaches to the key, when present.</summary>
    public string? Label { get; set; }

    /// <summary>Last four characters of the key itself (never the full key).</summary>
    public string? Last4 { get; set; }

    /// <summary><c>data.is_management_key</c>: only such a key can read <c>/activity</c>.</summary>
    public bool? IsManagementKey { get; set; }

    /// <summary><c>data.is_provisioning_key</c>.</summary>
    public bool? IsProvisioningKey { get; set; }

    public bool? IsFreeTier { get; set; }
    public double? UsageUsd { get; set; }
    public double? UsageDailyUsd { get; set; }
    public double? UsageWeeklyUsd { get; set; }
    public double? UsageMonthlyUsd { get; set; }
    public double? ByokUsageUsd { get; set; }
    public double? ByokUsageDailyUsd { get; set; }
    public double? ByokUsageWeeklyUsd { get; set; }
    public double? ByokUsageMonthlyUsd { get; set; }
    public double? LimitUsd { get; set; }
    public double? LimitRemainingUsd { get; set; }

    /// <summary>Raw <c>data.limit_reset</c> value (<c>daily</c>, <c>weekly</c>, <c>monthly</c>, ...).</summary>
    public string? LimitReset { get; set; }
    public long? FreeModelRequestsUsed { get; set; }
    public long? FreeModelRequestsLimit { get; set; }
    public long? FreeModelRequestsRemaining { get; set; }
    public long? ExpiresAtMs { get; set; }
    public long CapturedAtMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

public sealed class WorkspaceMetrics
{
    public ProviderKind Provider { get; set; } = ProviderKind.OrcaRouter;
    public double? Requests { get; set; }
    public double? InputTokens { get; set; }
    public double? OutputTokens { get; set; }
    public double? CachedReadTokens { get; set; }
    public double? CacheWriteTokens { get; set; }
    public double? CostUsd { get; set; }
    public double? CacheHitRate { get; set; }
    public bool Rolling30Day { get; set; } = true;
    public long CapturedAtMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public long? ProviderTimestampMs { get; set; }
    public string? RawJson { get; set; }
    public Dictionary<string, double> Values { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ModelInfo
{
    public string Id { get; set; } = "";
    public string? Name { get; set; }
    public string? Provider { get; set; }
    public double? InputPricePerMillion { get; set; }
    public double? OutputPricePerMillion { get; set; }
    public long CapturedAtMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}

public sealed class ReconcileResult
{
    public int RecordsRead { get; set; }
    public int RecordsWritten { get; set; }

    /// <summary>
    /// Rows that could not be used. Kept for compatibility: gateway rows are no longer
    /// dropped in favour of /activity rows, they are marked superseded instead.
    /// </summary>
    public int Skipped { get; set; }

    /// <summary>Locally captured gateway rows marked superseded by this import.</summary>
    public int SupersededGatewayRows { get; set; }

    /// <summary><c>"ok"</c>, <c>"skipped"</c> (nothing to import, e.g. no management key) or <c>"error"</c>.</summary>
    public string Status { get; set; } = "ok";

    /// <summary>Human readable explanation when <see cref="Status"/> is not <c>"ok"</c>.</summary>
    public string? Reason { get; set; }

    /// <summary>True when an OpenRouter management/provisioning key is required to read history.</summary>
    public bool NeedsManagementKey { get; set; }

    /// <summary>First UTC day covered by the imported rows (midnight, UTC ms).</summary>
    public long? CoveredFromUtcMs { get; set; }

    /// <summary>Exclusive end of the last UTC day covered by the imported rows.</summary>
    public long? CoveredToUtcMs { get; set; }

    public List<UsageEvent> Events { get; set; } = new();
}

public readonly record struct TimeRange(long FromMs, long ToMs);
