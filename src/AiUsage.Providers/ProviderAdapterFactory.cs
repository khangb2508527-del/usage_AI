using AiUsage.Core;

namespace AiUsage.Providers;

public static class ProviderAdapterFactory
{
    public static IReadOnlyList<IProviderAdapter> CreateAll(AppSettings settings, Vault vault)
    {
        string? Key(ProviderKind kind) => vault.GetSecret(settings.Provider(kind).VaultKey);
        string? ManagementKey() => vault.GetSecret(settings.Provider(ProviderKind.OpenRouter).ManagementVaultKey);

        return new IProviderAdapter[]
        {
            new OpenCodeGoAdapter(settings.Provider(ProviderKind.OpenCodeGo), () => Key(ProviderKind.OpenCodeGo)),
            new OpenRouterAdapter(settings.Provider(ProviderKind.OpenRouter), () => Key(ProviderKind.OpenRouter), ManagementKey),
            new OrcaRouterAdapter(settings.Provider(ProviderKind.OrcaRouter), () => Key(ProviderKind.OrcaRouter)),
        };
    }

    public static IProviderAdapter Create(ProviderKind kind, AppSettings settings, Vault vault)
    {
        string? Key() => vault.GetSecret(settings.Provider(kind).VaultKey);
        return kind switch
        {
            ProviderKind.OpenCodeGo => new OpenCodeGoAdapter(settings.Provider(kind), Key),
            ProviderKind.OpenRouter => new OpenRouterAdapter(settings.Provider(kind), Key,
                () => vault.GetSecret(settings.Provider(kind).ManagementVaultKey)),
            ProviderKind.OrcaRouter => new OrcaRouterAdapter(settings.Provider(kind), Key),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }
}
