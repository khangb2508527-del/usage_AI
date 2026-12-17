using System.Text.Json.Serialization;

namespace AiUsage.Core;

public sealed class AppSettings
{
    public int Version { get; set; } = 1;
    public bool Autostart { get; set; }
    public OverlaySettings Overlay { get; set; } = new();
    public GatewaySettings Gateway { get; set; } = new();
    public Dictionary<string, ProviderSettings> Providers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public AlertSettings Alerts { get; set; } = new();
    public Dictionary<string, string> Ui { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int VaultIterations { get; set; } = 600_000;

    public ProviderSettings Provider(ProviderKind kind)
    {
        string id = kind.ToId();
        if (!Providers.TryGetValue(id, out var p))
        {
            p = ProviderSettings.CreateDefault(kind);
            Providers[id] = p;
        }
        return p;
    }

    public void EnsureDefaults()
    {
        Overlay ??= new();
        Overlay.Modules ??= new();
        Overlay.Positions = CaseInsensitive(Overlay.Positions);
        Overlay.SelectedDevices ??= new();
        Gateway ??= new();
        Alerts ??= new();
        Providers = CaseInsensitive(Providers);
        Ui = CaseInsensitive(Ui);

        foreach (var kind in ProviderKindExtensions.All)
        {
            string id = kind.ToId();
            if (!Providers.TryGetValue(id, out var p) || p == null)
                Providers[id] = ProviderSettings.CreateDefault(kind);
            else
                p.Normalize(kind);
        }

        if (string.IsNullOrWhiteSpace(Overlay.Hotkey)) Overlay.Hotkey = "Ctrl+Shift+A";
        if (Overlay.RefreshMs < 250) Overlay.RefreshMs = 1000;
        if (Overlay.FontSize < 6) Overlay.FontSize = 10;
        if (Overlay.Opacity < 0) Overlay.Opacity = 225;
        if (Overlay.Opacity > 255) Overlay.Opacity = 255;
        if (Overlay.MaxRenderFps <= 0) Overlay.MaxRenderFps = 10;
        if (Gateway.Port <= 0 || Gateway.Port > 65535) Gateway.Port = 8787;
        if (Alerts.WarnPercent <= 0) Alerts.WarnPercent = 70;
        if (Alerts.HotPercent <= Alerts.WarnPercent) Alerts.HotPercent = 90;
        if (Alerts.HysteresisPercent < 0) Alerts.HysteresisPercent = 5;
        if (VaultIterations < 100_000) VaultIterations = 600_000;

        Overlay.Metrics ??= new();
        if (Overlay.Metrics.Enabled == 0) Overlay.Metrics.Cost = true;   // không để overlay trống
        if (Version < 2) Version = 2;
    }

    /// <summary>
    /// System.Text.Json luôn tạo Dictionary với comparer mặc định (phân biệt hoa thường),
    /// nên config do người dùng sửa tay với "OpenRouter" sẽ tạo thêm entry trùng khi
    /// Provider() tra cứu. Chuẩn hoá lại comparer, giữ nguyên instance nếu đã đúng.
    /// </summary>
    private static Dictionary<string, T> CaseInsensitive<T>(Dictionary<string, T>? source)
    {
        if (source != null && ReferenceEquals(source.Comparer, StringComparer.OrdinalIgnoreCase))
            return source;
        var copy = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        if (source != null)
            foreach (var pair in source) copy[pair.Key] = pair.Value;
        return copy;
    }
}

public sealed class OverlaySettings
{
    public bool Enabled { get; set; } = true;
    public int TopOffset { get; set; } = 20;
    public int RightOffset { get; set; } = 20;
    public int Opacity { get; set; } = 225;
    public int FontSize { get; set; } = 10;
    public int RefreshMs { get; set; } = 1000;
    public int MaxRenderFps { get; set; } = 10;
    public string Hotkey { get; set; } = "Ctrl+Shift+A";
    public string StatsWindow { get; set; } = "today";
    public bool FlashOnNew { get; set; } = true;
    public ModulesSettings Modules { get; set; } = new();
    public MetricsSettings Metrics { get; set; } = new();
    public List<string> SelectedDevices { get; set; } = new();
    public Dictionary<string, WindowPosition> Positions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string Mode { get; set; } = "selected";
}

public sealed class ModulesSettings
{
    public bool Providers { get; set; } = true;
    public bool LastRequest { get; set; } = true;
    public bool GoQuota { get; set; } = true;
    public bool Balance { get; set; } = true;
    public bool ShowOpenRouter { get; set; } = true;
    public bool ShowOrcaRouter { get; set; } = true;
    public bool ShowOpenCodeGo { get; set; } = true;

    public bool IsProviderVisible(ProviderKind kind) => kind switch
    {
        ProviderKind.OpenRouter => ShowOpenRouter,
        ProviderKind.OrcaRouter => ShowOrcaRouter,
        ProviderKind.OpenCodeGo => ShowOpenCodeGo,
        _ => false,
    };

    /// <summary>Chỉ hiển thị OpenRouter trên overlay: ẩn Orca/GO và dòng quota GO.</summary>
    public void OnlyOpenRouter()
    {
        ShowOpenRouter = true;
        ShowOrcaRouter = false;
        ShowOpenCodeGo = false;
        GoQuota = false;
    }
}

public sealed class MetricsSettings
{
    public bool Requests { get; set; } = true;
    public bool LastAge { get; set; } = true;
    public bool Tokens { get; set; } = true;
    public bool Cache { get; set; } = true;
    public bool Cost { get; set; } = true;

    [JsonIgnore]
    public int Enabled =>
        (Requests ? 1 : 0) + (LastAge ? 1 : 0) + (Tokens ? 1 : 0) +
        (Cache ? 1 : 0) + (Cost ? 1 : 0);
}

public sealed class WindowPosition
{
    public int RightOffset { get; set; }
    public int TopOffset { get; set; }
}

public sealed class GatewaySettings
{
    public bool Enabled { get; set; } = true;
    public int Port { get; set; } = 8787;
    public bool IncludeUsageOption { get; set; }
    public string OpenRouterBaseUrl { get; set; } = "https://openrouter.ai/api/v1";
    public string OpenCodeGoBaseUrl { get; set; } = "https://opencode.ai/inference/go";
    public string OrcaRouterBaseUrl { get; set; } = "https://api.orcarouter.ai";
}

public sealed class AlertSettings
{
    public int WarnPercent { get; set; } = 70;
    public int HotPercent { get; set; } = 90;
    public int HysteresisPercent { get; set; } = 5;
    public double LowBalanceUsd { get; set; } = 5;
}

public sealed class ProviderSettings
{
    public bool Enabled { get; set; }
    public string DisplayName { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string BaseUrl { get; set; } = "";
    public int PollSeconds { get; set; } = 30;
    public string VaultKey { get; set; } = "";
    public string ManagementVaultKey { get; set; } = "";
    public bool ReconcileHistory { get; set; } = true;

    public static ProviderSettings CreateDefault(ProviderKind kind)
    {
        var p = new ProviderSettings
        {
            Enabled = false,
            DisplayName = kind.ToDisplay(),
            AccountId = Guid.NewGuid().ToString("D"),
            VaultKey = kind.DefaultVaultKey(),
            PollSeconds = kind switch
            {
                ProviderKind.OrcaRouter => 15,
                ProviderKind.OpenCodeGo => 20,
                _ => 60,
            },
        };
        p.BaseUrl = kind switch
        {
            ProviderKind.OpenRouter => "https://openrouter.ai/api/v1",
            ProviderKind.OrcaRouter => "https://api.orcarouter.ai",
            ProviderKind.OpenCodeGo => "https://opencode.ai/inference/go",
            _ => "",
        };
        if (kind == ProviderKind.OpenRouter)
            p.ManagementVaultKey = "provider.openrouter.management_key";
        return p;
    }

    public void Normalize(ProviderKind kind)
    {
        if (string.IsNullOrWhiteSpace(DisplayName)) DisplayName = kind.ToDisplay();
        if (string.IsNullOrWhiteSpace(AccountId)) AccountId = Guid.NewGuid().ToString("D");
        if (string.IsNullOrWhiteSpace(VaultKey)) VaultKey = kind.DefaultVaultKey();
        if (string.IsNullOrWhiteSpace(BaseUrl))
        {
            BaseUrl = kind switch
            {
                ProviderKind.OpenRouter => "https://openrouter.ai/api/v1",
                ProviderKind.OrcaRouter => "https://api.orcarouter.ai",
                ProviderKind.OpenCodeGo => "https://opencode.ai/inference/go",
                _ => "",
            };
        }
        if (PollSeconds < 5) PollSeconds = kind == ProviderKind.OrcaRouter ? 15 : 30;
        if (kind == ProviderKind.OpenRouter && string.IsNullOrWhiteSpace(ManagementVaultKey))
            ManagementVaultKey = "provider.openrouter.management_key";
    }
}
