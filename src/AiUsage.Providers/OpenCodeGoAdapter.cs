using System.Text;
using System.Text.Json;
using AiUsage.Core;

namespace AiUsage.Providers;

public sealed class OpenCodeGoAdapter : IProviderAdapter
{
    private readonly ProviderSettings _settings;
    private readonly Func<string?> _key;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public OpenCodeGoAdapter(ProviderSettings settings, Func<string?> key)
    {
        _settings = settings;
        _key = key;
    }

    public ProviderKind Provider => ProviderKind.OpenCodeGo;

    private string BaseUrl => string.IsNullOrWhiteSpace(_settings.BaseUrl)
        ? "https://opencode.ai/inference/go"
        : _settings.BaseUrl;

    private string Key => _key() ?? throw new ProviderApiException(
        "Chưa có OpenCode Go API key.", 401, errorCode: "missing_key");

    private string Url(string relative)
    {
        string b = BaseUrl.TrimEnd('/');
        // Allow both ".../inference/go" and ".../inference/go/v1".
        if (b.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            return b + "/" + relative.TrimStart('/');
        return b + "/v1/" + relative.TrimStart('/');
    }

    public async Task<ConnectionStatus> TestConnectionAsync(CancellationToken ct)
    {
        try
        {
            var quota = await FetchQuotaAsync(ct);
            return quota != null ? ConnectionStatus.Connected : ConnectionStatus.NeedsAttention;
        }
        catch (ProviderApiException ex) when (ex.IsAuthError)
        {
            return ConnectionStatus.NeedsAttention;
        }
    }

    public async Task<QuotaSnapshot?> FetchQuotaAsync(CancellationToken ct)
    {
        string body = await ProviderHttp.GetStringAsync(Url("usage"), Key, "application/json", Timeout, ct);
        return ParseQuota(body);
    }

    public async Task<BalanceSnapshot?> FetchBalanceAsync(CancellationToken ct) => null;

    public async Task<WorkspaceMetrics?> FetchMetricsAsync(CancellationToken ct) => null;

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
            string? id = UsageParsers.GetString(item, "id") ?? UsageParsers.GetString(item, "name");
            if (string.IsNullOrWhiteSpace(id)) continue;
            double? prompt = UsageParsers.GetDouble(item, "pricing", "prompt")
                             ?? UsageParsers.GetDouble(item, "pricing", "input");
            double? completion = UsageParsers.GetDouble(item, "pricing", "completion")
                                 ?? UsageParsers.GetDouble(item, "pricing", "output");
            list.Add(new ModelInfo
            {
                Id = id!,
                Name = UsageParsers.GetString(item, "name"),
                Provider = UsageParsers.GetString(item, "provider") ?? "opencode",
                InputPricePerMillion = prompt.HasValue ? prompt * 1_000_000 : null,
                OutputPricePerMillion = completion.HasValue ? completion * 1_000_000 : null,
            });
        }
        return list;
    }

    public Task<ReconcileResult?> ReconcileHistoryAsync(TimeRange range, CancellationToken ct) =>
        Task.FromResult<ReconcileResult?>(null);

    public Task<UsageEvent?> ReconcileEventAsync(UsageEvent localEvent, CancellationToken ct) =>
        Task.FromResult<UsageEvent?>(null);

    public UsageEvent? ParseUsage(ReadOnlyMemory<byte> body, ProtocolKind protocol)
    {
        string json = Encoding.UTF8.GetString(body.Span);
        return UsageParsers.ParseJson(Provider, protocol, json);
    }

    public static QuotaSnapshot? ParseQuota(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) &&
            data.ValueKind == JsonValueKind.Object)
            root = data;

        var q = new QuotaSnapshot
        {
            Provider = ProviderKind.OpenCodeGo,
            CapturedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            RawJson = SecretRedactor.Redact(json.Length > 20_000 ? json[..20_000] : json),
        };
        q.RollingPercent = ReadPercent(root, "rolling");
        q.WeeklyPercent = ReadPercent(root, "weekly");
        q.MonthlyPercent = ReadPercent(root, "monthly");
        q.Status = UsageParsers.GetString(root, "status") ??
                   UsageParsers.GetString(root, "state");
        q.ResetsAtMs = ReadReset(root, "resetsAt") ?? ReadReset(root, "resets_at") ??
                       ReadReset(root, "resetAt") ?? ReadReset(root, "reset_at");
        if (!q.ResetsAtMs.HasValue)
        {
            q.ResetsAtMs = ReadReset(root, "rolling", "resetsAt") ??
                           ReadReset(root, "rolling", "resets_at") ??
                           ReadReset(root, "weekly", "resetsAt") ??
                           ReadReset(root, "monthly", "resetsAt");
        }
        q.ProviderTimestampMs = UsageParsers.ParseTimestamp(
            UsageParsers.GetString(root, "updatedAt") ?? UsageParsers.GetString(root, "updated_at"));

        if (!q.RollingPercent.HasValue && !q.WeeklyPercent.HasValue && !q.MonthlyPercent.HasValue)
            return null;
        return q;
    }

    private static double? ReadPercent(JsonElement root, string name)
    {
        var el = UsageParsers.Get(root, name);
        if (el == null) return null;
        if (el.Value.ValueKind == JsonValueKind.Number)
            return el.Value.GetDouble();
        if (el.Value.ValueKind != JsonValueKind.Object) return null;

        double? percent = UsageParsers.GetDouble(el.Value, "percent")
                          ?? UsageParsers.GetDouble(el.Value, "percentage")
                          ?? UsageParsers.GetDouble(el.Value, "used_percent")
                          ?? UsageParsers.GetDouble(el.Value, "usage_percent")
                          ?? UsageParsers.GetDouble(el.Value, "usedPercent");
        if (percent.HasValue) return NormalizePercent(percent.Value);

        double? used = UsageParsers.GetDouble(el.Value, "used") ??
                       UsageParsers.GetDouble(el.Value, "usage") ??
                       UsageParsers.GetDouble(el.Value, "consumed");
        double? limit = UsageParsers.GetDouble(el.Value, "limit") ??
                        UsageParsers.GetDouble(el.Value, "total") ??
                        UsageParsers.GetDouble(el.Value, "allowance");
        if (used.HasValue && limit is > 0) return used.Value * 100d / limit.Value;
        return null;
    }

    private static double NormalizePercent(double value) =>
        value is >= 0 and <= 1 ? value * 100 : value;

    private static long? ReadReset(JsonElement root, params string[] path)
    {
        var el = UsageParsers.Get(root, path);
        if (el == null) return null;
        if (el.Value.ValueKind == JsonValueKind.Number && el.Value.TryGetInt64(out long epoch))
            return epoch > 10_000_000_000 ? epoch : epoch * 1000;
        if (el.Value.ValueKind == JsonValueKind.String)
            return UsageParsers.ParseTimestamp(el.Value.GetString());
        return null;
    }
}
