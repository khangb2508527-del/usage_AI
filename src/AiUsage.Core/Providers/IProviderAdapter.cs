namespace AiUsage.Core;

public interface IProviderAdapter
{
    ProviderKind Provider { get; }

    Task<ConnectionStatus> TestConnectionAsync(CancellationToken ct);
    Task<BalanceSnapshot?> FetchBalanceAsync(CancellationToken ct);
    Task<QuotaSnapshot?> FetchQuotaAsync(CancellationToken ct);
    Task<WorkspaceMetrics?> FetchMetricsAsync(CancellationToken ct);
    Task<IReadOnlyList<ModelInfo>?> FetchModelsAsync(CancellationToken ct);
    Task<ReconcileResult?> ReconcileHistoryAsync(TimeRange range, CancellationToken ct);
    Task<UsageEvent?> ReconcileEventAsync(UsageEvent localEvent, CancellationToken ct);
    UsageEvent? ParseUsage(ReadOnlyMemory<byte> body, ProtocolKind protocol);
}

public sealed class ProviderApiException : Exception
{
    public ProviderApiException(string message, int? httpStatus = null,
        TimeSpan? retryAfter = null, string? errorCode = null, Exception? inner = null)
        : base(message, inner)
    {
        HttpStatus = httpStatus;
        RetryAfter = retryAfter;
        ErrorCode = errorCode;
    }

    public int? HttpStatus { get; }
    public TimeSpan? RetryAfter { get; }
    public string? ErrorCode { get; }
    public bool IsRateLimited => HttpStatus == 429;
    public bool IsAuthError => HttpStatus is 401 or 403;
}
