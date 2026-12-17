namespace AiUsage.Core;

/// <summary>
/// Portable path rules. The data root is always next to the executable unless that
/// location is not writable; then %LocalAppData%\AiUsageOverlay\data is used and a
/// warning is surfaced in the UI.
/// </summary>
public static class AppPaths
{
    private static readonly object Sync = new();
    private static bool _initialized;

    public static string BaseDirectory { get; private set; } = AppContext.BaseDirectory;
    public static string DataDirectory { get; private set; } = "";
    public static string LogsDirectory => Path.Combine(DataDirectory, "logs");
    public static string BackupsDirectory => Path.Combine(DataDirectory, "backups");
    public static string CacheDirectory => Path.Combine(BaseDirectory, "_cache");
    public static string ConfigPath => Path.Combine(DataDirectory, "config.json");
    public static string DbPath => Path.Combine(DataDirectory, "usage.db");
    public static string VaultPath => Path.Combine(DataDirectory, "secrets.vault");
    public static string PrereqsPath => Path.Combine(BaseDirectory, "prereqs.json");
    public static bool IsFallback { get; private set; }
    public static string? Warning { get; private set; }
    public static bool IsCloudSynced { get; private set; }

    public static void Initialize(string? baseDirectory = null, bool allowFallback = true)
    {
        lock (Sync)
        {
            if (_initialized) return;
            BaseDirectory = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory);
            string preferred = Path.Combine(BaseDirectory, "data");
            try
            {
                EnsureWritable(preferred);
                DataDirectory = preferred;
                IsFallback = false;
            }
            catch (Exception ex)
            {
                if (!allowFallback) throw;
                string local = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AiUsageOverlay", "data");
                EnsureWritable(local);
                DataDirectory = local;
                IsFallback = true;
                Warning = "Thư mục app không ghi được. Đang dùng " + local +
                          " (nguồn: " + ex.GetType().Name + ").";
            }

            Directory.CreateDirectory(LogsDirectory);
            Directory.CreateDirectory(BackupsDirectory);
            try { Directory.CreateDirectory(CacheDirectory); } catch { }

            IsCloudSynced = LooksCloudSynced(DataDirectory);
            _initialized = true;
        }
    }

    public static void EnsureLayout()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(BackupsDirectory);
    }

    private static void EnsureWritable(string dir)
    {
        Directory.CreateDirectory(dir);
        string probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
        using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            fs.WriteByte(0);
    }

    private static bool LooksCloudSynced(string dir)
    {
        try
        {
            string[] segments = dir.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string[] names = { "onedrive", "dropbox", "google drive", "googledrive", "icloud drive" };
            if (segments.Any(s => names.Any(n => s.Equals(n, StringComparison.OrdinalIgnoreCase) ||
                                                s.Contains(n, StringComparison.OrdinalIgnoreCase))))
                return true;

            var info = new DirectoryInfo(dir);
            return info.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
            return false;
        }
    }

    public static string ToPortableDisplay(string absolutePath)
    {
        try
        {
            string full = Path.GetFullPath(absolutePath);
            string root = Path.GetFullPath(BaseDirectory);
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                string rel = Path.GetRelativePath(root, full);
                return rel.StartsWith("..") ? full : rel;
            }
        }
        catch { }
        return absolutePath;
    }
}
