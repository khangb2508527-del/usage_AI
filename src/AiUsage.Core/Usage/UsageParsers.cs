using System.Text;
using System.Text.Json;

namespace AiUsage.Core;

/// <summary>
/// Provider-agnostic usage normalizer. Keeps provider-reported fields separate and
/// computes normalized values only where the semantics are known. Missing cache
/// telemetry stays null (never a synthetic cache miss).
/// </summary>
public static class UsageParsers
{
    public static ProtocolKind DetectProtocol(string? path, string? contentType = null)
    {
        string p = (path ?? "").ToLowerInvariant();
        if (p.Contains("chat/completions")) return ProtocolKind.ChatCompletions;
        if (p.Contains("/responses")) return ProtocolKind.Responses;
        if (p.Contains("/messages")) return ProtocolKind.AnthropicMessages;
        if ((contentType ?? "").Contains("anthropic", StringComparison.OrdinalIgnoreCase))
            return ProtocolKind.AnthropicMessages;
        return ProtocolKind.Unknown;
    }

    public static UsageEvent? ParseJson(ProviderKind provider, ProtocolKind protocol, string json,
        string? responseCacheStatus = null, string? providerRequestId = null,
        string? modelFromRequest = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return Normalize(provider, protocol, doc.RootElement, responseCacheStatus, providerRequestId, modelFromRequest);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static UsageEvent? Normalize(ProviderKind provider, ProtocolKind protocol, JsonElement root,
        string? responseCacheStatus = null, string? providerRequestId = null, string? modelFromRequest = null)
    {
        JsonElement body = root;
        string? model = null;
        string? id = providerRequestId;

        // Responses SSE terminal event and Anthropic message events wrap the payload.
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("response", out var response) &&
            response.ValueKind == JsonValueKind.Object)
        {
            body = response;
            protocol = ProtocolKind.Responses;
        }
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("message", out var message) &&
            message.ValueKind == JsonValueKind.Object)
        {
            body = message;
        }

        model = GetString(body, "model") ?? GetString(root, "model") ?? modelFromRequest;
        id ??= GetString(body, "id") ?? GetString(root, "id");

        JsonElement usage = default;
        bool hasUsage = false;
        if (body.ValueKind == JsonValueKind.Object)
        {
            if (body.TryGetProperty("usage", out usage) && usage.ValueKind == JsonValueKind.Object) hasUsage = true;
            else if (body.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object &&
                     msg.TryGetProperty("usage", out usage) && usage.ValueKind == JsonValueKind.Object) hasUsage = true;
        }
        if (!hasUsage && root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("usage", out usage) && usage.ValueKind == JsonValueKind.Object)
            hasUsage = true;

        JsonElement? opencode = null;
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("opencode", out var ocRaw) &&
            ocRaw.ValueKind == JsonValueKind.Object) opencode = ocRaw;
        if (opencode == null && root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("opencode", out var oc2) && oc2.ValueKind == JsonValueKind.Object)
            opencode = oc2;

        if (!hasUsage && opencode == null) return null;

        var e = new UsageEvent
        {
            Provider = provider,
            RequestedModel = modelFromRequest,
            ActualModel = model,
            ProviderRequestId = id,
            ResponseCacheStatus = NormalizeResponseCache(responseCacheStatus),
            LocallyObservedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            CaptureSource = CaptureSource.LocalGateway,
        };

        // Raw provider-reported fields.
        if (hasUsage)
        {
            e.PromptTokensReported = GetLong(usage, "prompt_tokens");
            e.InputTokensReported = GetLong(usage, "input_tokens");
            e.OutputTokens = GetLong(usage, "completion_tokens") ?? GetLong(usage, "output_tokens");
            e.TotalTokensReported = GetLong(usage, "total_tokens");

            long? cached = GetLong(usage, "prompt_tokens_details", "cached_tokens")
                           ?? GetLong(usage, "input_tokens_details", "cached_tokens")
                           ?? GetLong(usage, "cached_tokens");
            e.CachedReadTokens = cached;
            e.ReasoningTokens = GetLong(usage, "completion_tokens_details", "reasoning_tokens")
                                ?? GetLong(usage, "output_tokens_details", "reasoning_tokens")
                                ?? GetLong(usage, "reasoning_tokens");

            e.CacheWriteTokens = GetLong(usage, "cache_write_tokens")
                                 ?? GetLong(usage, "cache_creation_input_tokens");
            e.CacheWriteTokens5m = GetLong(usage, "cache_creation", "ephemeral_5m_input_tokens");
            e.CacheWriteTokens1h = GetLong(usage, "cache_creation", "ephemeral_1h_input_tokens");
            e.CachedReadTokens ??= GetLong(usage, "cache_read_input_tokens");

            double? cost = GetDouble(usage, "cost") ?? GetDouble(usage, "total_cost");
            if (cost.HasValue)
            {
                e.CostUsd = cost;
                e.CostBasis = CostBasis.Exact;
            }
        }

        // OpenCode Go metadata (also present for some routed providers).
        if (opencode.HasValue)
        {
            var oc = opencode.Value;
            long? oInput = GetLong(oc, "tokens", "input");
            long? oOutput = GetLong(oc, "tokens", "output");
            long? oCacheRead = GetLong(oc, "tokens", "cache_read");
            long? oCacheWrite = GetLong(oc, "tokens", "cache_write");
            long? oCacheWrite5m = GetLong(oc, "tokens", "cache_write_5m");
            long? oCacheWrite1h = GetLong(oc, "tokens", "cache_write_1h");
            long? oReasoning = GetLong(oc, "tokens", "reasoning");

            if (oInput.HasValue) e.InputTokensReported = oInput;
            if (oOutput.HasValue) e.OutputTokens = oOutput;
            if (oCacheRead.HasValue) e.CachedReadTokens = oCacheRead;
            if (oCacheWrite.HasValue) e.CacheWriteTokens = oCacheWrite;
            if (oCacheWrite5m.HasValue) e.CacheWriteTokens5m = oCacheWrite5m;
            if (oCacheWrite1h.HasValue) e.CacheWriteTokens1h = oCacheWrite1h;
            if (oReasoning.HasValue) e.ReasoningTokens = oReasoning;

            double? ocCost = GetDouble(oc, "cost");
            if (ocCost.HasValue)
            {
                e.CostUsd = ocCost;
                e.CostBasis = CostBasis.Exact;
            }
            e.ListCostUsd = GetDouble(oc, "list_cost");
            e.AllowanceCostUsd = GetDouble(oc, "allowance") ?? GetDouble(oc, "allowance_cost");
            e.BillingSource = GetString(oc, "billing_source");
            if (GetBool(oc, "estimated") == true && e.CostBasis == CostBasis.Unavailable)
                e.CostBasis = CostBasis.Estimated;
        }

        // Provider-specific normalization.
        switch (provider)
        {
            case ProviderKind.OpenCodeGo:
                NormalizeOpenCodeGo(e);
                break;
            case ProviderKind.OpenRouter:
                NormalizeOpenRouter(e);
                break;
            case ProviderKind.OrcaRouter:
                NormalizeOrca(e);
                break;
        }

        if (protocol == ProtocolKind.AnthropicMessages && provider != ProviderKind.OpenCodeGo)
            NormalizeAnthropic(e);

        e.TotalTokensReported ??= e.InputTotalTokensNormalized.HasValue || e.OutputTokens.HasValue
            ? (e.InputTotalTokensNormalized ?? 0) + (e.OutputTokens ?? 0)
            : null;

        if (e.CostBasis == CostBasis.Unavailable && e.CostUsd.HasValue)
            e.CostBasis = CostBasis.Exact;

        try
        {
            string raw = root.GetRawText();
            if (raw.Length > 64_000) raw = raw[..64_000];
            e.RawUsageJson = SecretRedactor.Redact(raw);
        }
        catch { }

        return e;
    }

    private static void NormalizeOpenCodeGo(UsageEvent e)
    {
        long? input = e.InputTokensReported;
        long? cached = e.CachedReadTokens;
        long? write = e.CacheWriteTokens;

        // opencode.tokens.input excludes cache reads and writes.
        if (input.HasValue)
        {
            e.InputUncachedTokensNormalized = input;
            if (cached.HasValue || write.HasValue)
                e.InputTotalTokensNormalized = input + (cached ?? 0) + (write ?? 0);
            else
                e.InputTotalTokensNormalized = input;
        }
        else if (e.PromptTokensReported.HasValue)
        {
            e.InputUncachedTokensNormalized = e.PromptTokensReported;
            e.InputTotalTokensNormalized = e.PromptTokensReported;
        }

        if (cached.HasValue && input.HasValue)
        {
            long eligible = input.Value + cached.Value;
            e.CacheEligibleTokens = eligible;
            e.CacheHitRate = eligible > 0 ? cached.Value * 100d / eligible : null;
            e.CacheHitRateBasis = "cache_read/(input+cache_read)";
        }
        else if (cached.HasValue && e.PromptTokensReported.HasValue)
        {
            long eligible = e.PromptTokensReported.Value;
            e.CacheEligibleTokens = eligible;
            e.CacheHitRate = eligible > 0 ? cached.Value * 100d / eligible : null;
            e.CacheHitRateBasis = "cache_read/prompt_tokens";
        }
    }

    private static void NormalizeOpenRouter(UsageEvent e)
    {
        long? prompt = e.PromptTokensReported ?? e.InputTokensReported;
        long? cached = e.CachedReadTokens;
        if (prompt.HasValue)
        {
            e.PromptTokensReported = prompt;
            e.InputTotalTokensNormalized = prompt;
            e.InputUncachedTokensNormalized = cached.HasValue ? Math.Max(0, prompt.Value - cached.Value) : null;
            if (cached.HasValue)
            {
                e.CacheEligibleTokens = prompt;
                e.CacheHitRate = prompt > 0 ? cached.Value * 100d / prompt.Value : null;
                e.CacheHitRateBasis = "cached_tokens/prompt_tokens";
            }
        }
        else if (cached.HasValue)
        {
            // No denominator: keep the read count but do not invent a rate.
            e.CacheHitRate = null;
        }
    }

    private static void NormalizeOrca(UsageEvent e)
    {
        // Only explicit cache fields may produce a rate. Never infer a miss.
        if (e.CachedReadTokens.HasValue && e.InputTokensReported.HasValue)
        {
            long eligible = e.InputTokensReported.Value;
            e.InputTotalTokensNormalized = eligible + e.CachedReadTokens.Value + (e.CacheWriteTokens ?? 0);
            e.InputUncachedTokensNormalized = eligible;
            e.CacheEligibleTokens = eligible;
            e.CacheHitRate = eligible > 0 ? e.CachedReadTokens.Value * 100d / eligible : null;
            e.CacheHitRateBasis = "cache_read/input_tokens";
        }
        else if (e.InputTokensReported.HasValue)
        {
            e.InputTotalTokensNormalized = e.InputTokensReported;
            e.InputUncachedTokensNormalized = e.InputTokensReported;
        }
    }

    private static void NormalizeAnthropic(UsageEvent e)
    {
        long? input = e.InputTokensReported;
        long? cached = e.CachedReadTokens;
        long? write = e.CacheWriteTokens;
        if (input.HasValue)
        {
            e.InputUncachedTokensNormalized = input;
            e.InputTotalTokensNormalized = input + (cached ?? 0) + (write ?? 0);
            if (cached.HasValue)
            {
                long eligible = input.Value + cached.Value;
                e.CacheEligibleTokens = eligible;
                e.CacheHitRate = eligible > 0 ? cached.Value * 100d / eligible : null;
                e.CacheHitRateBasis = "cache_read/(input+cache_read)";
            }
        }
    }

    /// <summary>Parses a complete SSE body and merges usage-bearing events.</summary>
    public static UsageEvent? ParseSse(ProviderKind provider, string sseText, string? responseCacheStatus,
        string? providerRequestId, string? modelFromRequest)
    {
        UsageEvent? result = null;
        foreach (string line in sseText.Split('\n'))
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            string payload = trimmed[5..].Trim();
            if (payload.Length == 0 || payload == "[DONE]") continue;
            try
            {
                using var doc = JsonDocument.Parse(payload);
                var protocol = DetectEventProtocol(doc.RootElement);
                var parsed = Normalize(provider, protocol, doc.RootElement, responseCacheStatus,
                    providerRequestId, modelFromRequest);
                if (parsed == null) continue;
                result = result == null ? parsed : Merge(result, parsed);
            }
            catch (JsonException) { }
        }
        return result;
    }

    private static ProtocolKind DetectEventProtocol(JsonElement root)
    {
        string? type = GetString(root, "type");
        if (type != null)
        {
            if (type.StartsWith("response.", StringComparison.OrdinalIgnoreCase)) return ProtocolKind.Responses;
            if (type.StartsWith("message_", StringComparison.OrdinalIgnoreCase)) return ProtocolKind.AnthropicMessages;
            if (type.StartsWith("content_block_", StringComparison.OrdinalIgnoreCase)) return ProtocolKind.AnthropicMessages;
        }
        if (root.TryGetProperty("choices", out _)) return ProtocolKind.ChatCompletions;
        if (root.TryGetProperty("output", out _)) return ProtocolKind.Responses;
        return ProtocolKind.Unknown;
    }

    public static UsageEvent Merge(UsageEvent a, UsageEvent b)
    {
        var t = a.Clone();
        t.InputTokensReported ??= b.InputTokensReported;
        t.PromptTokensReported ??= b.PromptTokensReported;
        t.InputTotalTokensNormalized ??= b.InputTotalTokensNormalized;
        t.InputUncachedTokensNormalized ??= b.InputUncachedTokensNormalized;
        t.CacheEligibleTokens ??= b.CacheEligibleTokens;
        t.CachedReadTokens ??= b.CachedReadTokens;
        t.CacheWriteTokens ??= b.CacheWriteTokens;
        t.CacheWriteTokens5m ??= b.CacheWriteTokens5m;
        t.CacheWriteTokens1h ??= b.CacheWriteTokens1h;
        t.OutputTokens ??= b.OutputTokens;
        t.ReasoningTokens ??= b.ReasoningTokens;
        t.TotalTokensReported ??= b.TotalTokensReported;
        t.CacheHitRate ??= b.CacheHitRate;
        if (string.IsNullOrWhiteSpace(t.CacheHitRateBasis)) t.CacheHitRateBasis = b.CacheHitRateBasis;
        if (string.IsNullOrWhiteSpace(t.ResponseCacheStatus)) t.ResponseCacheStatus = b.ResponseCacheStatus;
        if (string.IsNullOrWhiteSpace(t.ActualModel)) t.ActualModel = b.ActualModel;
        if (string.IsNullOrWhiteSpace(t.RequestedModel)) t.RequestedModel = b.RequestedModel;
        if (string.IsNullOrWhiteSpace(t.ProviderRequestId)) t.ProviderRequestId = b.ProviderRequestId;
        if (string.IsNullOrWhiteSpace(t.BillingSource)) t.BillingSource = b.BillingSource;
        t.ListCostUsd ??= b.ListCostUsd;
        t.AllowanceCostUsd ??= b.AllowanceCostUsd;
        if (string.IsNullOrWhiteSpace(t.RawUsageJson)) t.RawUsageJson = b.RawUsageJson;
        if (b.CostUsd.HasValue && (!t.CostUsd.HasValue || (b.CostBasis == CostBasis.Exact && t.CostBasis != CostBasis.Exact)))
        {
            t.CostUsd = b.CostUsd;
            t.CostBasis = b.CostBasis;
        }
        return t;
    }

    public static string? NormalizeResponseCache(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string v = value.Trim().ToUpperInvariant();
        return v is "HIT" or "MISS" ? v : null;
    }

    // ── JSON helpers ─────────────────────────────────────────────────

    public static JsonElement? Get(JsonElement root, params string[] path)
    {
        JsonElement current = root;
        foreach (string part in path)
        {
            if (current.ValueKind != JsonValueKind.Object) return null;
            if (!current.TryGetProperty(part, out current)) return null;
        }
        return current;
    }

    public static string? GetString(JsonElement root, params string[] path)
    {
        var el = Get(root, path);
        if (el == null) return null;
        return el.Value.ValueKind switch
        {
            JsonValueKind.String => el.Value.GetString(),
            JsonValueKind.Number => el.Value.GetRawText(),
            _ => null,
        };
    }

    public static long? GetLong(JsonElement root, params string[] path)
    {
        var el = Get(root, path);
        if (el == null) return null;
        if (el.Value.ValueKind == JsonValueKind.Number && el.Value.TryGetInt64(out long l)) return l;
        if (el.Value.ValueKind == JsonValueKind.Number && el.Value.TryGetDouble(out double d)) return (long)Math.Round(d);
        if (el.Value.ValueKind == JsonValueKind.String && long.TryParse(el.Value.GetString(), out long ls)) return ls;
        return null;
    }

    public static double? GetDouble(JsonElement root, params string[] path)
    {
        var el = Get(root, path);
        if (el == null) return null;
        if (el.Value.ValueKind == JsonValueKind.Number && el.Value.TryGetDouble(out double d)) return d;
        if (el.Value.ValueKind == JsonValueKind.String && double.TryParse(el.Value.GetString(),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ds)) return ds;
        return null;
    }

    public static bool? GetBool(JsonElement root, params string[] path)
    {
        var el = Get(root, path);
        if (el == null) return null;
        return el.Value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    public static long? ParseTimestamp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (long.TryParse(value, out long epoch))
            return epoch > 10_000_000_000 ? epoch : epoch * 1000;
        if (DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var dto))
            return dto.ToUnixTimeMilliseconds();
        return null;
    }

    public static string SanitizeSseTail(string text)
    {
        // Bound the parser buffer; keep the last complete data events.
        if (text.Length <= 1_048_576) return text;
        int cut = text.LastIndexOf("\n\n", StringComparison.Ordinal);
        if (cut < 0) cut = text.Length - 1_048_576;
        return text[Math.Max(0, cut - 1_048_576)..];
    }

    public static string Truncate(string text, int max = 4096) =>
        text.Length <= max ? text : text[..max] + "…";
}
