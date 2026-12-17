namespace AiUsage.Core;

public enum ProviderKind
{
    OpenRouter = 0,
    OrcaRouter = 1,
    OpenCodeGo = 2,
}

public static class ProviderKindExtensions
{
    public static string ToId(this ProviderKind p) => p switch
    {
        ProviderKind.OpenRouter => "openrouter",
        ProviderKind.OrcaRouter => "orcarouter",
        ProviderKind.OpenCodeGo => "opencode_go",
        _ => "unknown",
    };

    public static string ToLabel(this ProviderKind p) => p switch
    {
        ProviderKind.OpenRouter => "OR",
        ProviderKind.OrcaRouter => "ORCA",
        ProviderKind.OpenCodeGo => "GO",
        _ => "?",
    };

    public static string ToDisplay(this ProviderKind p) => p switch
    {
        ProviderKind.OpenRouter => "OpenRouter",
        ProviderKind.OrcaRouter => "OrcaRouter",
        ProviderKind.OpenCodeGo => "OpenCode Go",
        _ => "Unknown",
    };

    public static string DefaultVaultKey(this ProviderKind p) => p switch
    {
        ProviderKind.OpenRouter => "provider.openrouter.api_key",
        ProviderKind.OrcaRouter => "provider.orcarouter.api_key",
        ProviderKind.OpenCodeGo => "provider.opencode_go.api_key",
        _ => "provider.unknown.api_key",
    };

    public static bool TryParse(string? id, out ProviderKind provider)
    {
        switch ((id ?? "").Trim().ToLowerInvariant())
        {
            case "openrouter":
            case "open_router":
                provider = ProviderKind.OpenRouter;
                return true;
            case "orcarouter":
            case "orca":
            case "orca_router":
                provider = ProviderKind.OrcaRouter;
                return true;
            case "opencode_go":
            case "opencode-go":
            case "opencode":
            case "go":
                provider = ProviderKind.OpenCodeGo;
                return true;
            default:
                provider = default;
                return false;
        }
    }

    public static IReadOnlyList<ProviderKind> All { get; } = new[]
    {
        ProviderKind.OpenRouter, ProviderKind.OrcaRouter, ProviderKind.OpenCodeGo,
    };
}

public enum CostBasis
{
    Unavailable = 0,
    Estimated = 1,
    Exact = 2,
}

public static class CostBasisExtensions
{
    public static string ToDb(this CostBasis b) => b switch
    {
        CostBasis.Exact => "exact",
        CostBasis.Estimated => "estimated",
        _ => "unavailable",
    };

    public static CostBasis Parse(string? value) => (value ?? "").ToLowerInvariant() switch
    {
        "exact" => CostBasis.Exact,
        "estimated" => CostBasis.Estimated,
        _ => CostBasis.Unavailable,
    };
}

public enum CaptureSource
{
    LocalGateway = 0,
    ProviderApi = 1,
    Analytics = 2,
    ManualImport = 3,
}

public static class CaptureSourceExtensions
{
    public static string ToDb(this CaptureSource s) => s switch
    {
        CaptureSource.LocalGateway => "local_gateway",
        CaptureSource.ProviderApi => "provider_api",
        CaptureSource.Analytics => "analytics",
        _ => "manual_import",
    };

    public static CaptureSource Parse(string? value) => (value ?? "").ToLowerInvariant() switch
    {
        "local_gateway" => CaptureSource.LocalGateway,
        "provider_api" => CaptureSource.ProviderApi,
        "analytics" => CaptureSource.Analytics,
        _ => CaptureSource.ManualImport,
    };
}

public enum RequestStatus
{
    Success = 0,
    Failed = 1,
    Cancelled = 2,
    Unknown = 3,
}

public static class RequestStatusExtensions
{
    public static string ToDb(this RequestStatus s) => s switch
    {
        RequestStatus.Success => "success",
        RequestStatus.Failed => "failed",
        RequestStatus.Cancelled => "cancelled",
        _ => "unknown",
    };

    public static RequestStatus Parse(string? value) => (value ?? "").ToLowerInvariant() switch
    {
        "success" => RequestStatus.Success,
        "failed" => RequestStatus.Failed,
        "cancelled" => RequestStatus.Cancelled,
        _ => RequestStatus.Unknown,
    };
}

public enum FreshnessStatus
{
    Live = 0,
    Recent = 1,
    Reconciled = 2,
    Stale = 3,
    Unavailable = 4,
}

public static class FreshnessStatusExtensions
{
    public static string ToDb(this FreshnessStatus s) => s switch
    {
        FreshnessStatus.Live => "live",
        FreshnessStatus.Recent => "recent",
        FreshnessStatus.Reconciled => "reconciled",
        FreshnessStatus.Stale => "stale",
        _ => "unavailable",
    };

    public static FreshnessStatus Parse(string? value) => (value ?? "").ToLowerInvariant() switch
    {
        "live" => FreshnessStatus.Live,
        "recent" => FreshnessStatus.Recent,
        "reconciled" => FreshnessStatus.Reconciled,
        "stale" => FreshnessStatus.Stale,
        _ => FreshnessStatus.Unavailable,
    };

    public static string ToLabel(this FreshnessStatus s) => s switch
    {
        FreshnessStatus.Live => "Live",
        FreshnessStatus.Recent => "Recent",
        FreshnessStatus.Reconciled => "Reconciled",
        FreshnessStatus.Stale => "Stale",
        _ => "Unavailable",
    };
}

public enum ConnectionStatus
{
    Unknown = 0,
    Connected = 1,
    NeedsAttention = 2,
    Disconnected = 3,
    Error = 4,
    Locked = 5,
}

public static class ConnectionStatusExtensions
{
    public static string ToDb(this ConnectionStatus s) => s switch
    {
        ConnectionStatus.Connected => "connected",
        ConnectionStatus.NeedsAttention => "needs_attention",
        ConnectionStatus.Disconnected => "disconnected",
        ConnectionStatus.Error => "error",
        ConnectionStatus.Locked => "locked",
        _ => "unknown",
    };

    public static ConnectionStatus Parse(string? value) => (value ?? "").ToLowerInvariant() switch
    {
        "connected" => ConnectionStatus.Connected,
        "needs_attention" => ConnectionStatus.NeedsAttention,
        "disconnected" => ConnectionStatus.Disconnected,
        "error" => ConnectionStatus.Error,
        "locked" => ConnectionStatus.Locked,
        _ => ConnectionStatus.Unknown,
    };

    public static string ToLabel(this ConnectionStatus s) => s switch
    {
        ConnectionStatus.Connected => "Connected",
        ConnectionStatus.NeedsAttention => "Needs attention",
        ConnectionStatus.Disconnected => "Disconnected",
        ConnectionStatus.Error => "Error",
        ConnectionStatus.Locked => "Vault locked",
        _ => "Unknown",
    };
}

public enum StatsWindow
{
    Today = 0,
    Last24Hours = 1,
    Session = 2,
}

public static class StatsWindowExtensions
{
    public static string ToId(this StatsWindow w) => w switch
    {
        StatsWindow.Last24Hours => "24h",
        StatsWindow.Session => "session",
        _ => "today",
    };

    public static StatsWindow Parse(string? value) => (value ?? "").ToLowerInvariant() switch
    {
        "24h" or "last24hours" or "last_24_hours" => StatsWindow.Last24Hours,
        "session" => StatsWindow.Session,
        _ => StatsWindow.Today,
    };

    public static string ToDisplay(this StatsWindow w) => w switch
    {
        StatsWindow.Last24Hours => "Last 24 hours",
        StatsWindow.Session => "This session",
        _ => "Today (local midnight)",
    };
}

public enum ProtocolKind
{
    Unknown = 0,
    ChatCompletions = 1,
    Responses = 2,
    AnthropicMessages = 3,
}

public enum OverlayCostKind
{
    Exact = 0,
    Estimated = 1,
    Allowance = 2,
}
