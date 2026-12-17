using System.Text;
using AiUsage.Core;

namespace AiUsage.Providers;

public sealed class OrcaRouterAdapter : IProviderAdapter
{
    private readonly ProviderSettings _settings;
    private readonly Func<string?> _key;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public OrcaRouterAdapter(ProviderSettings settings, Func<string?> key)
    {
        _settings = settings;
        _key = key;
    }

    public ProviderKind Provider => ProviderKind.OrcaRouter;

    private string BaseUrl => string.IsNullOrWhiteSpace(_settings.BaseUrl)
        ? "https://api.orcarouter.ai"
        : _settings.BaseUrl.TrimEnd('/');

    private string Key => _key() ?? throw new ProviderApiException(
        "Chưa có OrcaRouter API key.", 401, errorCode: "missing_key");

    public async Task<ConnectionStatus> TestConnectionAsync(CancellationToken ct)
    {
        try
        {
            await FetchMetricsAsync(ct);
            return ConnectionStatus.Connected;
        }
        catch (ProviderApiException ex) when (ex.IsAuthError)
        {
            return ConnectionStatus.NeedsAttention;
        }
    }

    public Task<BalanceSnapshot?> FetchBalanceAsync(CancellationToken ct) =>
        Task.FromResult<BalanceSnapshot?>(null);

    public Task<QuotaSnapshot?> FetchQuotaAsync(CancellationToken ct) =>
        Task.FromResult<QuotaSnapshot?>(null);

    public async Task<WorkspaceMetrics?> FetchMetricsAsync(CancellationToken ct)
    {
        string body = await ProviderHttp.GetStringAsync(
            BaseUrl + "/metrics/workspace", Key, "text/plain", Timeout, ct);
        var metrics = OrcaMetricMapper.Map(body);
        if (metrics.Requests == null && metrics.CostUsd == null &&
            metrics.InputTokens == null && metrics.OutputTokens == null &&
            metrics.Values.Count == 0)
            return null;
        return metrics;
    }

    public Task<IReadOnlyList<ModelInfo>?> FetchModelsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ModelInfo>?>(null);

    public Task<ReconcileResult?> ReconcileHistoryAsync(TimeRange range, CancellationToken ct) =>
        Task.FromResult<ReconcileResult?>(null);

    public Task<UsageEvent?> ReconcileEventAsync(UsageEvent localEvent, CancellationToken ct) =>
        Task.FromResult<UsageEvent?>(null);

    public UsageEvent? ParseUsage(ReadOnlyMemory<byte> body, ProtocolKind protocol)
    {
        string json = Encoding.UTF8.GetString(body.Span);
        return UsageParsers.ParseJson(Provider, protocol, json);
    }
}
