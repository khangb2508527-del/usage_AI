using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace AiUsage.Core;

public sealed class PrereqManifest
{
    public List<string> AllowedHosts { get; set; } = new();
    public List<PrereqItem> Prerequisites { get; set; } = new();
}

public sealed class PrereqItem
{
    public string Id { get; set; } = "";
    public bool Required { get; set; }
    public string? Description { get; set; }
    public PrereqDetect Detect { get; set; } = new();
    public PrereqDownload? Download { get; set; }
    public PrereqInstall? Install { get; set; }
    public string? FallbackUrl { get; set; }
}

public sealed class PrereqDetect
{
    public string Type { get; set; } = "registry"; // registry | file
    public string? Key { get; set; }
    public string? Value { get; set; }
    public string? EqualsValue { get; set; }
    public string? Path { get; set; }
    public string? Sha256 { get; set; }
}

public sealed class PrereqDownload
{
    public string Url { get; set; } = "";
    public string Verify { get; set; } = "pinned-hash"; // pinned-hash | signed-by
    public string? Sha256 { get; set; }
    public string? Publisher { get; set; }
}

public sealed class PrereqInstall
{
    public string? Args { get; set; }
    public string Elevation { get; set; } = "required";
}

public enum PrereqState
{
    Installed,
    Missing,
    OptionalMissing,
    ManualAction,
    Downloaded,
    Failed,
}

public sealed class PrereqStatus
{
    public string Id { get; set; } = "";
    public bool Required { get; set; }
    public PrereqState State { get; set; }
    public string Message { get; set; } = "";
    public string? FallbackUrl { get; set; }
}

/// <summary>
/// Optional component bootstrap. Nothing is executed unless the manifest entry has a
/// verified hash/signature and an explicit installer argument. Default manifest is empty.
/// </summary>
public sealed class PrereqManager
{
    private readonly PrereqManifest _manifest;
    private readonly string _manifestPath;

    public PrereqManager(string manifestPath)
    {
        _manifestPath = manifestPath;
        _manifest = Load(manifestPath);
    }

    public PrereqManifest Manifest => _manifest;
    public string ManifestPath => _manifestPath;

    public static PrereqManifest Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new PrereqManifest();
            string json = File.ReadAllText(path);
            return JsonUtil.Deserialize<PrereqManifest>(json) ?? new PrereqManifest();
        }
        catch (Exception ex)
        {
            Log.Warn("prereqs.json không đọc được: " + ex.Message);
            return new PrereqManifest();
        }
    }

    public List<PrereqStatus> CheckAll()
    {
        var list = new List<PrereqStatus>();
        foreach (var item in _manifest.Prerequisites)
        {
            bool installed = IsInstalled(item);
            list.Add(new PrereqStatus
            {
                Id = item.Id,
                Required = item.Required,
                State = installed ? PrereqState.Installed
                    : item.Required ? PrereqState.Missing : PrereqState.OptionalMissing,
                Message = installed ? "Đã có" : (item.Required ? "Thiếu (bắt buộc)" : "Thiếu (tuỳ chọn)"),
                FallbackUrl = item.FallbackUrl,
            });
        }
        return list;
    }

    public bool IsInstalled(PrereqItem item)
    {
        try
        {
            switch ((item.Detect.Type ?? "registry").ToLowerInvariant())
            {
                case "file":
                    if (string.IsNullOrWhiteSpace(item.Detect.Path) || !File.Exists(item.Detect.Path))
                        return false;
                    if (string.IsNullOrWhiteSpace(item.Detect.Sha256)) return true;
                    return HashFile(item.Detect.Path).Equals(item.Detect.Sha256, StringComparison.OrdinalIgnoreCase);
                case "registry":
                    using (var key = Registry.LocalMachine.OpenSubKey(item.Detect.Key ?? ""))
                    {
                        object? value = key?.GetValue(item.Detect.Value ?? "");
                        if (value == null) return false;
                        if (item.Detect.EqualsValue == null) return true;
                        return value.ToString() == item.Detect.EqualsValue;
                    }
                default:
                    return false;
            }
        }
        catch
        {
            return false;
        }
    }

    public async Task<PrereqStatus> InstallAsync(PrereqItem item, CancellationToken ct)
    {
        if (IsInstalled(item))
            return new PrereqStatus { Id = item.Id, Required = item.Required, State = PrereqState.Installed, Message = "Đã có" };

        if (item.Download == null || string.IsNullOrWhiteSpace(item.Download.Url) ||
            item.Install == null || string.IsNullOrWhiteSpace(item.Install.Args))
        {
            return new PrereqStatus
            {
                Id = item.Id, Required = item.Required, State = PrereqState.ManualAction,
                Message = "Không có bộ cài đã xác minh; mở trang chính thức để cài thủ công.",
                FallbackUrl = item.FallbackUrl,
            };
        }

        try
        {
            var uri = new Uri(item.Download.Url, UriKind.Absolute);
            if (uri.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("Chỉ cho phép HTTPS.");
            if (_manifest.AllowedHosts.Count > 0 &&
                !_manifest.AllowedHosts.Any(h => h.Equals(uri.Host, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Host không nằm trong allow-list.");

            Directory.CreateDirectory(AppPaths.CacheDirectory);
            string file = Path.Combine(AppPaths.CacheDirectory, item.Id + Path.GetExtension(uri.AbsolutePath));
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            using (var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                await using var fs = File.Create(file);
                await response.Content.CopyToAsync(fs, ct);
            }

            if (!Verify(item.Download, file))
            {
                try { File.Delete(file); } catch { }
                return new PrereqStatus
                {
                    Id = item.Id, Required = item.Required, State = PrereqState.Failed,
                    Message = "Xác minh thất bại; file đã bị xoá.", FallbackUrl = item.FallbackUrl,
                };
            }

            if (!string.Equals(item.Install.Elevation, "required", StringComparison.OrdinalIgnoreCase))
            {
                return new PrereqStatus
                {
                    Id = item.Id, Required = item.Required, State = PrereqState.Downloaded,
                    Message = "Đã tải và xác minh: " + file, FallbackUrl = item.FallbackUrl,
                };
            }

            var psi = new System.Diagnostics.ProcessStartInfo(file, item.Install.Args)
            {
                UseShellExecute = true,
                Verb = "runas",
            };
            using var process = System.Diagnostics.Process.Start(psi);
            if (process != null) await process.WaitForExitAsync(ct);
            return new PrereqStatus
            {
                Id = item.Id, Required = item.Required,
                State = IsInstalled(item) ? PrereqState.Installed : PrereqState.Failed,
                Message = IsInstalled(item) ? "Đã cài" : "Bộ cài kết thúc nhưng chưa phát hiện được.",
                FallbackUrl = item.FallbackUrl,
            };
        }
        catch (Exception ex)
        {
            Log.Warn("Prereq " + item.Id + ": " + ex.Message);
            return new PrereqStatus
            {
                Id = item.Id, Required = item.Required, State = PrereqState.Failed,
                Message = SecretRedactor.Redact(ex.Message), FallbackUrl = item.FallbackUrl,
            };
        }
    }

    private static bool Verify(PrereqDownload download, string file)
    {
        if (download.Verify.Equals("pinned-hash", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(download.Sha256)) return false;
            return HashFile(file).Equals(download.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        if (download.Verify.Equals("signed-by", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(download.Publisher)) return false;
            try
            {
                var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
                using var chain = new X509Chain();
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
                if (!chain.Build(cert)) return false;
                string publisher = cert.GetNameInfo(X509NameType.SimpleName, false);
                return publisher.Equals(download.Publisher, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    private static string HashFile(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs));
    }

    public static void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("Mở URL: " + ex.Message);
        }
    }
}
