using System.Globalization;
using System.Text;
using System.Text.Json;
using AiUsage.Core;

namespace AiUsage.Providers;

public sealed class OpenRouterAdapter : IProviderAdapter
{
    private readonly ProviderSettings _settings;
    private readonly Func<string?> _key;
    private readonly Func<string?>? _managementKey;
    private DateTimeOffset _creditsDeniedUntil = DateTimeOffset.MinValue;
    private static readonly TimeSpan CreditsRetryDelay = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public OpenRouterAdapter(ProviderSettings settings, Func<string?> key, Func<string?>? managementKey = null)
    {
        _settings = settings;
        _key = key;
        _managementKey = managementKey;
    }

    public ProviderKind Provider => ProviderKind.OpenRouter;

    private string BaseUrl => string.IsNullOrWhiteSpace(_settings.BaseUrl)
        ? "https://openrouter.ai/api/v1"
        : _settings.BaseUrl.TrimEnd('/');

    private string Key => _key() ?? throw new ProviderApiException(
        "Chưa có OpenRouter API key.", 401, errorCode: "missing_key");

    private string Url(string relative) => BaseUrl + "/" + relative.TrimStart('/');

    public async Task<ConnectionStatus> TestConnectionAsync(CancellationToken ct)
    {
        try
        {
            await FetchKeyInfoAsync(ct);
            return ConnectionStatus.Connected;
        }
        catch (ProviderApiException ex) when (ex.IsAuthError)
        {
            return ConnectionStatus.NeedsAttention;
        }
    }

    public async Task<BalanceSnapshot?> FetchBalanceAsync(CancellationToken ct)
    {
        // /credits is the only account-level balance and the only value that matches
        // OpenRouter's own dashboard: total_credits - total_usage, unrounded. Order:
        // management key -> inference key -> /key limit_remaining. Only 401/403 moves to
        // the next candidate; any other error must surface (never be replaced by a
        // different, stale number from /key).
        string? management = _managementKey?.Invoke();
        bool hasManagement = !string.IsNullOrWhiteSpace(management);
        if (hasManagement) _creditsDeniedUntil = DateTimeOffset.MinValue;

        var candidates = new List<string>();
        if (hasManagement) candidates.Add(management!);
        try
        {
            string? inference = _key();
            if (!string.IsNullOrWhiteSpace(inference) && !candidates.Contains(inference))
                candidates.Add(inference);
        }
        catch (ProviderApiException)
        {
            // No API key configured: /credits is unreachable, /key will report why.
        }

        if (DateTimeOffset.UtcNow < _creditsDeniedUntil) candidates.Clear();

        bool denied = false;
        foreach (string candidate in candidates)
        {
            try
            {
                var credits = await FetchCreditsAsync(candidate, ct);
                if (credits != null) return credits;
            }
            catch (ProviderApiException ex) when (ex.HttpStatus is 401 or 403)
            {
                denied = true;
                Log.Warn("OpenRouter /credits bị từ chối (HTTP " + ex.HttpStatus +
                         ") với key " + (string.Equals(candidate, management, StringComparison.Ordinal)
                             ? "management" : "inference") + ", thử key tiếp theo.");
            }
        }
        if (denied) _creditsDeniedUntil = DateTimeOffset.UtcNow.Add(CreditsRetryDelay);

        var keyStats = await TryFetchKeyUsageAsync(ct);
        double? remaining = keyStats?.LimitRemainingUsd;
        if (!remaining.HasValue)
        {
            // A key without a USD limit has no limit_remaining: report nothing rather
            // than a fabricated $0 balance.
            return keyStats == null ? null : new BalanceSnapshot
            {
                Provider = ProviderKind.OpenRouter,
                AmountUsd = null,
                Label = "OR",
                Source = "key_limit",
                CapturedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Key = keyStats,
            };
        }
        return new BalanceSnapshot
        {
            Provider = ProviderKind.OpenRouter,
            AmountUsd = remaining,
            Label = "OR",
            Source = "key_limit",
            CapturedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Key = keyStats,
        };
    }

    /// <summary>
    /// GET /credits with one key. Returns null (rather than throwing) when the payload has
    /// no total_credits, so the caller can try the next key.
    /// </summary>
    private async Task<BalanceSnapshot?> FetchCreditsAsync(string key, CancellationToken ct)
    {
        string body = await ProviderHttp.GetStringAsync(Url("credits"), key,
            "application/json", Timeout, ct);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data))
            root = data;
        double? credits = UsageParsers.GetDouble(root, "total_credits");
        double? usage = UsageParsers.GetDouble(root, "total_usage");
        if (!credits.HasValue) return null;
        return new BalanceSnapshot
        {
            Provider = ProviderKind.OpenRouter,
            // No rounding here: 11 - 7.709480854 = 3.290519146, shown as $3.29.
            AmountUsd = credits.Value - (usage ?? 0d),
            Label = "OR",
            Source = "credits",
            CreditsTotalUsd = credits,
            CreditsUsageUsd = usage,
            CapturedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Key = await TryFetchKeyUsageAsync(ct),
            RawJson = SecretRedactor.Redact(body.Length > 20_000 ? body[..20_000] : body),
        };
    }

    /// <summary>Fetches /key and parses the key-scoped stats, swallowing transport errors.</summary>
    private async Task<KeyUsageSnapshot?> TryFetchKeyUsageAsync(CancellationToken ct)
    {
        try
        {
            string body = await ProviderHttp.GetStringAsync(Url("key"), _key(),
                "application/json", Timeout, ct);
            return ParseKeyUsage(body, _key());
        }
        catch (Exception ex) when (ex is ProviderApiException or JsonException)
        {
            Log.Warn("OpenRouter /key không đọc được: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Parses <c>GET /key</c> into <see cref="KeyUsageSnapshot"/>. Exposed for tests.
    /// Every field is optional: a plain inference key reports usage but no limit, and a
    /// free key reports zeros (which is why those must never be mistaken for a balance).
    /// </summary>
    public static KeyUsageSnapshot? ParseKeyUsage(string body, string? apiKey = null)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data))
            root = data;
        if (root.ValueKind != JsonValueKind.Object) return null;

        long? freeUsed = UsageParsers.GetLong(root, "free_model_daily_requests", "used");
        long? freeLimit = UsageParsers.GetLong(root, "free_model_daily_requests", "limit");
        long? freeRemaining = UsageParsers.GetLong(root, "free_model_daily_requests", "remaining");
        long? expiresAt = UsageParsers.GetLong(root, "expires_at");
        if (expiresAt is > 0 and < 100_000_000_000L) expiresAt *= 1000; // seconds -> ms

        return new KeyUsageSnapshot
        {
            Label = UsageParsers.GetString(root, "label"),
            Last4 = Last4(apiKey),
            IsManagementKey = UsageParsers.GetBool(root, "is_management_key"),
            IsProvisioningKey = UsageParsers.GetBool(root, "is_provisioning_key"),
            IsFreeTier = UsageParsers.GetBool(root, "is_free_tier"),
            UsageUsd = UsageParsers.GetDouble(root, "usage"),
            UsageDailyUsd = UsageParsers.GetDouble(root, "usage_daily"),
            UsageWeeklyUsd = UsageParsers.GetDouble(root, "usage_weekly"),
            UsageMonthlyUsd = UsageParsers.GetDouble(root, "usage_monthly"),
            ByokUsageUsd = UsageParsers.GetDouble(root, "byok_usage"),
            ByokUsageDailyUsd = UsageParsers.GetDouble(root, "byok_usage_daily"),
            ByokUsageWeeklyUsd = UsageParsers.GetDouble(root, "byok_usage_weekly"),
            ByokUsageMonthlyUsd = UsageParsers.GetDouble(root, "byok_usage_monthly"),
            LimitUsd = UsageParsers.GetDouble(root, "limit"),
            LimitRemainingUsd = UsageParsers.GetDouble(root, "limit_remaining"),
            LimitReset = UsageParsers.GetString(root, "limit_reset"),
            FreeModelRequestsUsed = freeUsed,
            FreeModelRequestsLimit = freeLimit,
            FreeModelRequestsRemaining = freeRemaining,
            ExpiresAtMs = expiresAt,
        };
    }

    private static string? Last4(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        string t = key.Trim();
        return t.Length <= 4 ? null : t[^4..];
    }

    private async Task<(double? Limit, double? Usage, double? Remaining)> FetchKeyInfoAsync(CancellationToken ct)
    {
        string body = await ProviderHttp.GetStringAsync(Url("key"), Key, "application/json", Timeout, ct);
        var key = ParseKeyUsage(body, null);
        return (key?.LimitUsd, key?.UsageUsd, key?.LimitRemainingUsd);
    }

    /// <summary>
    /// OpenRouter has no rolling quota. A key can have a USD spending limit, so expose
    /// it as a single usage percentage when present; otherwise there is nothing to show.
    /// </summary>
    public async Task<QuotaSnapshot?> FetchQuotaAsync(CancellationToken ct)
    {
        var info = await FetchKeyInfoAsync(ct);
        if (info.Limit is not > 0) return null;
        double? percent = info.Usage.HasValue
            ? Math.Clamp(info.Usage.Value * 100d / info.Limit.Value, 0, 100)
            : null;
        return new QuotaSnapshot
        {
            Provider = ProviderKind.OpenRouter,
            MonthlyPercent = percent,
            Status = "key_limit",
            CapturedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
    }

    public async Task<WorkspaceMetrics?> FetchMetricsAsync(CancellationToken ct)
    {
        var fetch = await FetchActivityAsync(ct);
        return fetch.Ok ? ParseActivityMetrics(fetch.Body!) : null;
    }

    /// <summary>Aggregates the 30-day activity payload into one workspace gauge.</summary>
    public static WorkspaceMetrics? ParseActivityMetrics(string body)
    {
        var rows = ParseActivityRows(body);
        if (rows == null) return null;
        long prompt = rows.Sum(r => r.PromptTokens ?? 0);
        long cached = rows.Sum(r => r.CachedTokens ?? 0);
        return new WorkspaceMetrics
        {
            Provider = ProviderKind.OpenRouter,
            Requests = rows.Sum(r => r.Requests),
            InputTokens = prompt,
            OutputTokens = rows.Sum(r => r.CompletionTokens ?? 0),
            CachedReadTokens = cached,
            CostUsd = rows.Sum(r => r.UsageUsd ?? 0),
            CacheHitRate = prompt > 0 ? cached * 100d / prompt : null,
            Rolling30Day = true,
            CapturedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
    }

    public async Task<IReadOnlyList<ModelInfo>?> FetchModelsAsync(CancellationToken ct)
    {
        string body = await ProviderHttp.GetStringAsync(Url("models"), Key, "application/json", Timeout, ct);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data))
            root = data;
        if (root.ValueKind != JsonValueKind.Array) return null;
        var list = new List<ModelInfo>();
        foreach (var item in root.EnumerateArray())
        {
            string? id = UsageParsers.GetString(item, "id");
            if (string.IsNullOrWhiteSpace(id)) continue;
            double? prompt = UsageParsers.GetDouble(item, "pricing", "prompt");
            double? completion = UsageParsers.GetDouble(item, "pricing", "completion");
            list.Add(new ModelInfo
            {
                Id = id!,
                Name = UsageParsers.GetString(item, "name"),
                Provider = "openrouter",
                InputPricePerMillion = prompt.HasValue ? prompt * 1_000_000 : null,
                OutputPricePerMillion = completion.HasValue ? completion * 1_000_000 : null,
            });
        }
        return list;
    }

    /// <summary>
    /// Imports OpenRouter's 30-day /activity rollup (management key required). Each row
    /// is a UTC date + model + endpoint aggregate, so it is stored as one synthetic event
    /// with <see cref="UsageEvent.RequestCount"/> requests. Re-imports update the row
    /// instead of duplicating it. A missing/forbidden key is reported in the result
    /// (never thrown) so the caller can record coverage instead of showing zeros.
    /// </summary>
    public async Task<ReconcileResult?> ReconcileHistoryAsync(TimeRange range, CancellationToken ct)
    {
        var fetch = await FetchActivityAsync(ct);
        if (!fetch.Ok)
        {
            return new ReconcileResult
            {
                // No key at all: nothing to do (skipped). A key was configured but
                // OpenRouter rejected it: an error the user must fix.
                Status = fetch.ErrorCode == "missing_management_key" ? "skipped" : "error",
                Reason = fetch.FailureReason,
                NeedsManagementKey = fetch.NeedsManagementKey,
            };
        }
        var result = ParseActivity(fetch.Body!, range);
        if (result == null)
        {
            return new ReconcileResult
            {
                Status = "error",
                Reason = "/activity trả về JSON không phải mảng dữ liệu.",
            };
        }
        return result;
    }

    /// <summary>
    /// GET /activity with an explicit outcome instead of an exception: either the body,
    /// or the reason we could not read it (missing management key, 401/403). Network and
    /// server errors still surface as <see cref="ProviderApiException"/> so the scheduler
    /// can back off.
    /// </summary>
    public async Task<ActivityFetchResult> FetchActivityAsync(CancellationToken ct)
    {
        string? management = _managementKey?.Invoke();
        if (string.IsNullOrWhiteSpace(management))
        {
            return new ActivityFetchResult
            {
                NeedsManagementKey = true,
                HasManagementKey = false,
                ErrorCode = "missing_management_key",
                FailureReason = "Chưa có Management key: /activity (lịch sử 30 ngày) chỉ đọc được " +
                                "bằng management/provisioning key của OpenRouter.",
            };
        }

        try
        {
            string body = await ProviderHttp.GetStringAsync(Url("activity"), management,
                "application/json", Timeout, ct);
            return new ActivityFetchResult { Body = body, HasManagementKey = true };
        }
        catch (ProviderApiException ex) when (ex.HttpStatus is 401 or 403)
        {
            return new ActivityFetchResult
            {
                NeedsManagementKey = true,
                HasManagementKey = true,
                HttpStatus = ex.HttpStatus,
                ErrorCode = ex.HttpStatus == 403 ? "activity_forbidden" : "activity_unauthorized",
                FailureReason = "OpenRouter từ chối /activity (HTTP " + ex.HttpStatus +
                                "): key đang cấu hình không phải management key.",
            };
        }
    }

    /// <summary>Converts an /activity JSON payload into synthetic daily usage events.</summary>
    public static ReconcileResult? ParseActivity(string body, TimeRange range)
    {
        var rows = ParseActivityRows(body);
        if (rows == null) return null;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var result = new ReconcileResult();
        foreach (var row in rows)
        {
            if (row.Requests <= 0) continue;
            long dayStart = row.DayStartMs;
            long dayEnd = dayStart + 86_400_000L;
            if (dayEnd <= range.FromMs || dayStart > range.ToMs) continue;

            long completed = dayEnd <= now ? dayEnd - 1 : now;
            if (completed < range.FromMs) completed = range.FromMs;
            if (completed > range.ToMs) completed = range.ToMs;

            result.CoveredFromUtcMs = result.CoveredFromUtcMs is { } from
                ? Math.Min(from, dayStart) : dayStart;
            result.CoveredToUtcMs = result.CoveredToUtcMs is { } to
                ? Math.Max(to, dayEnd) : dayEnd;

            long? cached = row.CachedTokens;
            long? prompt = row.PromptTokens;
            var e = new UsageEvent
            {
                Provider = ProviderKind.OpenRouter,
                ProviderRequestId = row.Key,
                LocalCorrelationId = "openrouter-activity:" + row.Key,
                RequestedModel = row.Model,
                ActualModel = row.Model,
                Status = RequestStatus.Success,
                CompletedAtMs = completed,
                LocallyObservedAtMs = completed,
                RequestCount = row.Requests,
                PromptTokensReported = prompt,
                InputTotalTokensNormalized = prompt,
                InputUncachedTokensNormalized = prompt.HasValue && cached.HasValue
                    ? Math.Max(0, prompt.Value - cached.Value)
                    : null,
                CachedReadTokens = cached,
                CacheEligibleTokens = cached.HasValue ? prompt : null,
                CacheHitRate = prompt is > 0 && cached.HasValue ? cached.Value * 100d / prompt.Value : null,
                CacheHitRateBasis = "activity.cached_tokens/prompt_tokens",
                OutputTokens = row.CompletionTokens,
                ReasoningTokens = row.ReasoningTokens,
                TotalTokensReported = prompt.HasValue || row.CompletionTokens.HasValue
                    ? (prompt ?? 0) + (row.CompletionTokens ?? 0)
                    : null,
                CostUsd = row.UsageUsd,
                CostBasis = row.UsageUsd.HasValue ? CostBasis.Exact : CostBasis.Unavailable,
                ListCostUsd = row.UsageUsd.HasValue && row.ByokUsd.HasValue
                    ? row.UsageUsd.Value + row.ByokUsd.Value
                    : row.UsageUsd,
                BillingSource = "openrouter.activity",
                CaptureSource = CaptureSource.Analytics,
                ReconciledAtMs = now,
                RawUsageJson = row.RawJson,
            };
            result.Events.Add(e);
            result.RecordsRead++;
        }
        result.RecordsWritten = result.Events.Count;
        return result;
    }

    /// <summary>
    /// Parses an /activity <c>date</c> that may be a bare "YYYY-MM-DD" (docs) or
    /// "YYYY-MM-DD HH:MM:SS" (what the live API actually returns).
    /// </summary>
    private static bool TryParseActivityDay(string raw, out DateTimeOffset day)
    {
        day = default;
        string s = raw.Trim();
        string[] formats = { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss" };
        if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var exact))
        {
            day = new DateTimeOffset(DateTime.SpecifyKind(exact.Date, DateTimeKind.Utc));
            return true;
        }
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var loose))
        {
            day = new DateTimeOffset(DateTime.SpecifyKind(loose.UtcDateTime.Date, DateTimeKind.Utc));
            return true;
        }
        return false;
    }

    private static List<ActivityRow>? ParseActivityRows(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data))
            root = data;
        if (root.ValueKind != JsonValueKind.Array) return null;

        var rows = new List<ActivityRow>();
        foreach (var item in root.EnumerateArray())
        {
            string? date = UsageParsers.GetString(item, "date");
            string? model = UsageParsers.GetString(item, "model")
                            ?? UsageParsers.GetString(item, "model_permaslug");
            if (string.IsNullOrWhiteSpace(date) || string.IsNullOrWhiteSpace(model)) continue;
            // Live /activity returns "YYYY-MM-DD HH:MM:SS" (the docs only show "YYYY-MM-DD").
            // Appending "T00:00:00Z" to the live shape made every row unparseable and the
            // whole import silently store zero rows.
            if (!TryParseActivityDay(date!, out var day)) continue;
            string dayKey = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            string? endpoint = UsageParsers.GetString(item, "endpoint_id");
            string key = "activity:" + dayKey + ":" + model +
                         (string.IsNullOrWhiteSpace(endpoint) ? "" : ":" + endpoint);
            string raw = item.GetRawText();
            rows.Add(new ActivityRow
            {
                Key = key,
                DayStartMs = day.ToUnixTimeMilliseconds(),
                Model = model!,
                Requests = UsageParsers.GetLong(item, "requests") ?? 0,
                PromptTokens = UsageParsers.GetLong(item, "prompt_tokens"),
                CompletionTokens = UsageParsers.GetLong(item, "completion_tokens"),
                ReasoningTokens = UsageParsers.GetLong(item, "reasoning_tokens"),
                CachedTokens = UsageParsers.GetLong(item, "cached_tokens"),
                UsageUsd = UsageParsers.GetDouble(item, "usage"),
                ByokUsd = UsageParsers.GetDouble(item, "byok_usage_inference"),
                RawJson = SecretRedactor.Redact(raw.Length > 20_000 ? raw[..20_000] : raw),
            });
        }
        return rows;
    }

    private sealed class ActivityRow
    {
        public string Key { get; set; } = "";
        public long DayStartMs { get; set; }
        public string Model { get; set; } = "";
        public long Requests { get; set; }
        public long? PromptTokens { get; set; }
        public long? CompletionTokens { get; set; }
        public long? ReasoningTokens { get; set; }
        public long? CachedTokens { get; set; }
        public double? UsageUsd { get; set; }
        public double? ByokUsd { get; set; }
        public string? RawJson { get; set; }
    }

    public async Task<UsageEvent?> ReconcileEventAsync(UsageEvent localEvent, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(localEvent.ProviderRequestId)) return null;
        string body;
        try
        {
            body = await ProviderHttp.GetStringAsync(
                Url("generation?id=" + Uri.EscapeDataString(localEvent.ProviderRequestId)),
                Key, "application/json", Timeout, ct);
        }
        catch (ProviderApiException ex) when (ex.HttpStatus is 404 or 202)
        {
            return null;
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data))
            root = data;
        if (root.ValueKind != JsonValueKind.Object) return null;

        double? totalCost = UsageParsers.GetDouble(root, "total_cost");
        long? prompt = UsageParsers.GetLong(root, "tokens_prompt");
        long? completion = UsageParsers.GetLong(root, "tokens_completion");
        long? cached = UsageParsers.GetLong(root, "native_tokens_cached")
                       ?? UsageParsers.GetLong(root, "tokens_cached")
                       ?? UsageParsers.GetLong(root, "cache_read_tokens");
        string? model = UsageParsers.GetString(root, "model");
        string? id = UsageParsers.GetString(root, "id") ?? localEvent.ProviderRequestId;

        var e = new UsageEvent
        {
            Provider = ProviderKind.OpenRouter,
            ProviderRequestId = id,
            ActualModel = model ?? localEvent.ActualModel,
            RequestedModel = localEvent.RequestedModel,
            Status = RequestStatus.Success,
            CompletedAtMs = localEvent.CompletedAtMs,
            LocallyObservedAtMs = localEvent.LocallyObservedAtMs,
            PromptTokensReported = prompt,
            OutputTokens = completion,
            CachedReadTokens = cached,
            CostUsd = totalCost,
            CostBasis = totalCost.HasValue ? CostBasis.Exact : CostBasis.Unavailable,
            CaptureSource = CaptureSource.Analytics,
            ReconciledAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            RawUsageJson = SecretRedactor.Redact(body.Length > 40_000 ? body[..40_000] : body),
        };
        if (prompt.HasValue)
        {
            e.InputTotalTokensNormalized = prompt;
            if (cached.HasValue)
            {
                e.InputUncachedTokensNormalized = Math.Max(0, prompt.Value - cached.Value);
                e.CacheEligibleTokens = prompt;
                e.CacheHitRate = prompt > 0 ? cached.Value * 100d / prompt.Value : null;
                e.CacheHitRateBasis = "cached_tokens/prompt_tokens";
            }
        }
        return e;
    }

    public UsageEvent? ParseUsage(ReadOnlyMemory<byte> body, ProtocolKind protocol)
    {
        string json = Encoding.UTF8.GetString(body.Span);
        return UsageParsers.ParseJson(Provider, protocol, json);
    }
}
