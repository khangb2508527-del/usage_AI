namespace AiUsage.Core;

public static class AppInfo
{
    public const string Name = "AI Usage Monitor";
    public const string ExeName = "AiUsageOverlay";
    public static string Version =>
        typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
}
