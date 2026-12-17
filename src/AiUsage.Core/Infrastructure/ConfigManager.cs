using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiUsage.Core;

/// <summary>
/// Owns config.json. Atomic replace + debounced saves. Config is the source of truth
/// for desired autostart state; the registry is only a projection.
/// </summary>
public static class ConfigManager
{
    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private static System.Threading.Timer? _debounce;
    private static bool _dirty;

    public static AppSettings Current { get; private set; } = new();
    public static string ConfigPath { get; private set; } = "";
    public static event Action? OnConfigChanged;

    public static void Load(string path)
    {
        lock (Sync)
        {
            ConfigPath = path;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AppSettings settings = new();
            if (File.Exists(path))
            {
                try
                {
                    string json = File.ReadAllText(path, Encoding.UTF8);
                    settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
                }
                catch (Exception ex)
                {
                    string bad = path + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    try { File.Copy(path, bad, true); } catch { }
                    Log.Warn("config.json không đọc được, dùng mặc định: " + ex.Message);
                    settings = new AppSettings();
                }
            }
            settings.EnsureDefaults();
            Current = settings;
            _debounce = new System.Threading.Timer(_ =>
            {
                lock (Sync)
                {
                    if (!_dirty) return;
                    _dirty = false;
                    WriteNowLocked();
                }
            });
        }
        OnConfigChanged?.Invoke();
    }

    public static void Save()
    {
        lock (Sync)
        {
            _dirty = false;
            WriteNowLocked();
        }
        OnConfigChanged?.Invoke();
    }

    public static void SaveDeferred()
    {
        lock (Sync)
        {
            _dirty = true;
            _debounce?.Change(400, Timeout.Infinite);
        }
    }

    public static void Flush()
    {
        lock (Sync)
        {
            if (_dirty)
            {
                _dirty = false;
                WriteNowLocked();
            }
        }
    }

    private static void WriteNowLocked()
    {
        if (string.IsNullOrEmpty(ConfigPath)) return;
        try
        {
            Current.EnsureDefaults();
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            string json = JsonSerializer.Serialize(Current, JsonOptions);
            string temp = ConfigPath + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false));
            if (File.Exists(ConfigPath))
            {
                string backup = ConfigPath + ".bak";
                File.Replace(temp, ConfigPath, backup, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temp, ConfigPath);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Ghi config.json thất bại", ex);
        }
    }

    public static string? GetExtra(string key)
    {
        lock (Sync)
            return Current.Ui.TryGetValue(key, out var value) ? value : null;
    }

    public static void SetExtra(string key, string? value)
    {
        lock (Sync)
        {
            if (value == null) Current.Ui.Remove(key);
            else Current.Ui[key] = value;
            _dirty = true;
        }
        SaveDeferred();
    }
}

/// <summary>Minimal compatibility shim for the SensorOverlay G-Helper controls.</summary>
public static class AppConfig
{
    public static object? Get(string key) => ConfigManager.GetExtra(key);

    public static string? GetString(string key, string? fallback = null) =>
        ConfigManager.GetExtra(key) ?? fallback;

    public static void Set(string key, object? value) =>
        ConfigManager.SetExtra(key, value?.ToString());
}
