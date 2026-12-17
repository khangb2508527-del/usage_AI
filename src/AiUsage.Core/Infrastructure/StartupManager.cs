using Microsoft.Win32;

namespace AiUsage.Core;

/// <summary>
/// Config is the source of truth for desired autostart; HKCU Run is reconciled on
/// every launch. Respects the Windows "Startup apps" disabled flag.
/// </summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ValueName = "AiUsageOverlay";

    public sealed record StartupState(
        bool Desired,
        bool RegistryPresent,
        bool PathMatches,
        bool BlockedByWindows,
        string Message);

    public static string ExecutablePath
    {
        get
        {
            string exe = Environment.ProcessPath ?? "";
            if (string.IsNullOrWhiteSpace(exe))
                exe = Path.Combine(AppContext.BaseDirectory, "AiUsageOverlay.exe");
            return exe;
        }
    }

    private static string ExpectedCommand => "\"" + ExecutablePath + "\" --autostart";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
            return key?.GetValue(ValueName) is string value &&
                   value.Equals(ExpectedCommand, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static bool IsBlockedByWindows()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ApprovedKey, false);
            if (key?.GetValue(ValueName) is not byte[] data || data.Length == 0) return false;
            // 0x02/0x06 = enabled, 0x03 = disabled in the Startup Apps UI.
            return data[0] is 3 or 4 or 5;
        }
        catch { return false; }
    }

    public static StartupState GetState()
    {
        bool desired = ConfigManager.Current.Autostart;
        bool present = false;
        bool matches = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
            if (key?.GetValue(ValueName) is string value)
            {
                present = true;
                matches = value.Equals(ExpectedCommand, StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { }

        bool blocked = IsBlockedByWindows();
        string message = !desired
            ? "Đã tắt"
            : blocked
                ? "Windows đang tắt mục này"
                : present && matches
                    ? "Đã bật"
                    : present
                        ? "Đường dẫn đã được sửa"
                        : "Chưa đăng ký";

        return new StartupState(desired, present, matches, blocked, message);
    }

    public static void SetEnabled(bool enabled)
    {
        ConfigManager.Current.Autostart = enabled;
        ConfigManager.Save();
        Reconcile();
    }

    /// <summary>Repairs the Run key to match config and the current executable path.</summary>
    public static StartupState Reconcile()
    {
        bool desired = ConfigManager.Current.Autostart;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (desired)
            {
                if (key?.GetValue(ValueName) is not string current ||
                    !current.Equals(ExpectedCommand, StringComparison.OrdinalIgnoreCase))
                {
                    key?.SetValue(ValueName, ExpectedCommand, RegistryValueKind.String);
                    Log.Info("Autostart đã đồng bộ: " + ExpectedCommand);
                }
            }
            else
            {
                if (key?.GetValue(ValueName) != null)
                {
                    key.DeleteValue(ValueName, false);
                    Log.Info("Autostart đã gỡ theo config.");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Không cập nhật được HKCU Run", ex);
        }
        return GetState();
    }

    public static void RemoveAutostart()
    {
        ConfigManager.Current.Autostart = false;
        ConfigManager.Save();
        Reconcile();
    }

    public static void OpenStartupFolder()
    {
        try
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Không mở được thư mục Startup", ex);
        }
    }
}
