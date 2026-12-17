using System.Security.Cryptography;
using AiUsage.Core;

namespace AiUsage.Tools;

/// <summary>
/// Dev-only helper: prepares a throwaway data directory (config + DPAPI-wrapped vault)
/// so the app can be started against a real provider key without typing secrets.
/// The vault passphrase is random and never printed or stored.
///
///   dotnet run --project tools/SeedTestData -- --base <appDir> --key-file <path>
///        [--poll 60] [--disable] [--base-url https://openrouter.ai/api/v1]
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        string? baseDir = Arg(args, "--base");
        string? keyFile = Arg(args, "--key-file");
        if (string.IsNullOrWhiteSpace(baseDir) || string.IsNullOrWhiteSpace(keyFile))
        {
            Console.Error.WriteLine("usage: SeedTestData --base <appDir> --key-file <path> [--poll 60] [--disable] [--base-url <url>]");
            return 2;
        }

        string[] lines = File.ReadAllLines(keyFile)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToArray();
        string[] keys = lines
            .Where(l => l.StartsWith("sk-", StringComparison.Ordinal))
            .ToArray();
        if (keys.Length == 0)
        {
            Console.Error.WriteLine("key file has no sk-* line: " + keyFile);
            return 3;
        }
        int keyIndex = int.TryParse(Arg(args, "--key-index"), out int requested) ? requested : 1;
        keyIndex = Math.Clamp(keyIndex, 1, keys.Length);
        string key = keys[keyIndex - 1];
        string baseUrl = Arg(args, "--base-url")
                         ?? lines.FirstOrDefault(l => l.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                         ?? "https://openrouter.ai/api/v1";

        AppPaths.Initialize(Path.GetFullPath(baseDir), allowFallback: false);
        Log.Init(AppPaths.LogsDirectory);
        ConfigManager.Load(AppPaths.ConfigPath);

        var provider = ConfigManager.Current.Provider(ProviderKind.OpenRouter);
        provider.Enabled = !Has(args, "--disable");
        provider.BaseUrl = baseUrl;
        provider.PollSeconds = int.TryParse(Arg(args, "--poll"), out int poll) ? Math.Clamp(poll, 15, 300) : 60;
        provider.ReconcileHistory = true;

        var vault = new Vault(AppPaths.VaultPath, ConfigManager.Current.VaultIterations);
        if (vault.Exists)
        {
            if (!vault.TryUnlockWithDpapi())
            {
                Console.Error.WriteLine("vault exists but cannot be opened with DPAPI; refusing to overwrite: " + AppPaths.VaultPath);
                return 4;
            }
        }
        else
        {
            // Random 32-byte passphrase, intentionally not printed: DPAPI is the only
            // unlock path used by the app on this machine/account.
            vault.Create(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        }

        vault.SetSecret(provider.VaultKey, key);
        if (!string.IsNullOrWhiteSpace(provider.ManagementVaultKey) && Has(args, "--management-key-file"))
        {
            string? mgmtFile = Arg(args, "--management-key-file");
            string? mgmt = mgmtFile != null && File.Exists(mgmtFile)
                ? File.ReadAllLines(mgmtFile).Select(l => l.Trim())
                    .FirstOrDefault(l => l.StartsWith("sk-", StringComparison.Ordinal))
                : null;
            if (!string.IsNullOrWhiteSpace(mgmt)) vault.SetSecret(provider.ManagementVaultKey, mgmt);
        }

        ConfigManager.Save();
        vault.Dispose();

        Console.WriteLine("base       : " + AppPaths.BaseDirectory);
        Console.WriteLine("data       : " + AppPaths.DataDirectory);
        Console.WriteLine("provider   : OpenRouter enabled=" + provider.Enabled + " poll=" + provider.PollSeconds + "s");
        Console.WriteLine("base url   : " + provider.BaseUrl);
        Console.WriteLine("api key    : stored #" + keyIndex + "/" + keys.Length + " (len=" + key.Length + ")");
        Console.WriteLine("management : " + (string.IsNullOrWhiteSpace(provider.ManagementVaultKey) ? "n/a" : "not provided"));
        return 0;
    }

    private static bool Has(string[] args, string name) =>
        args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static string? Arg(string[] args, string name)
    {
        int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
