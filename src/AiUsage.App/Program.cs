using AiUsage.Core;
using AiUsage.App.UI;

namespace AiUsage.App;

internal static class Program
{
    /// <summary>
    /// Entry point. Portable data root, single instance, DPAPI/passphrase vault, then
    /// the long-lived <see cref="AppRuntime"/> owns gateway, scheduler, overlay and tray.
    /// </summary>
    [STAThread]
    private static void Main(string[] args)
    {
        bool demo = HasArg(args, "--demo");
        bool autostart = HasArg(args, "--autostart");
        bool show = HasArg(args, "--show") || HasArg(args, "--show-panel");

        AppRuntime? runtime = null;
        Vault? vault = null;
        SingleInstance? instance = null;
        string? demoDbPath = null;

        try
        {
            AppPaths.Initialize();
            Log.Init(AppPaths.LogsDirectory);
            if (!string.IsNullOrWhiteSpace(AppPaths.Warning)) Log.Warn(AppPaths.Warning);
            if (AppPaths.IsCloudSynced)
                Log.Warn("Data directory nằm trong thư mục cloud-sync: " + AppPaths.DataDirectory);

            ConfigManager.Load(AppPaths.ConfigPath);
            Log.Info("Data: " + AppPaths.DataDirectory);
            if (!demo) StartupManager.Reconcile();

            string dbPath = AppPaths.DbPath;
            if (demo)
            {
                demoDbPath = Path.Combine(Path.GetTempPath(),
                    "aiusage-demo-" + Guid.NewGuid().ToString("N") + ".db");
                dbPath = demoDbPath;
            }
            var db = new Db(dbPath);
            db.Initialize();
            Log.Info("DB ready: " + dbPath);

            vault = new Vault(AppPaths.VaultPath, ConfigManager.Current.VaultIterations);
            if (!demo) vault.TryUnlockWithDpapi();
            Log.Info("Vault ready: unlocked=" + vault.IsUnlocked);

            // Must run before ApplicationConfiguration.Initialize / any control is created.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            ApplicationConfiguration.Initialize();
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            Application.ThreadException += (_, e) => ReportFatal(e.Exception, "UI thread");
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                ReportFatal(e.ExceptionObject as Exception, "AppDomain");
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                Log.Error("Unobserved task", e.Exception);
                e.SetObserved();
            };

            if (!SingleInstance.TryAcquire(out instance))
            {
                Log.Info("Another instance is running; asking it to show.");
                SingleInstance.NotifyExisting("show");
                return;
            }
            Log.Info("Single instance acquired.");

            // First run (or a vault that cannot be opened with DPAPI) asks once. Autostart
            // stays silent and leaves the app locked until the user opens the tray.
            while (!demo && !vault.IsUnlocked && !autostart)
            {
                using var unlock = new VaultUnlockForm(vault);
                if (unlock.ShowDialog() != DialogResult.Retry) break;
            }

            Log.Info("Creating runtime...");
            runtime = new AppRuntime(db, vault, ConfigManager.Current, demo);
            AppState.Runtime = runtime;
            AppState.Overlay = runtime.Overlay;
            AppState.Demo = demo;
            Log.Info("Runtime created.");

            instance.CommandReceived += command =>
            {
                if (command is "show" or "open" or "dashboard")
                    runtime.PostToUi(() => runtime.ShowDashboard());
            };

            runtime.Start();
            Log.Info("Runtime started.");

            // One control window: --show, the default interactive start and the demo all
            // open the same form (autostart stays in the tray).
            bool openControl = show || demo || !autostart;
            void OnIdle(object? sender, EventArgs e)
            {
                Application.Idle -= OnIdle;
                try
                {
                    if (openControl) runtime.ShowDashboard();
                }
                catch (Exception ex)
                {
                    Log.Error("Open start window", ex);
                }
            }
            Application.Idle += OnIdle;

            Log.Info(AppInfo.Name + " v" + AppInfo.Version + " starting" +
                     (demo ? " (DEMO)" : autostart ? " (autostart)" : ""));
            Application.Run();
        }
        catch (Exception ex)
        {
            ReportFatal(ex, "Startup");
        }
        finally
        {
            try { runtime?.Dispose(); } catch { }
            try { vault?.Dispose(); } catch { }
            try { instance?.Dispose(); } catch { }
            try { ConfigManager.Flush(); } catch { }
            if (demoDbPath != null)
            {
                foreach (string path in new[] { demoDbPath, demoDbPath + "-wal", demoDbPath + "-shm" })
                {
                    try { if (File.Exists(path)) File.Delete(path); } catch { }
                }
            }
        }
    }

    private static bool HasArg(string[] args, string name) =>
        args.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static void ReportFatal(Exception? ex, string source)
    {
        string message = ex == null ? "Unknown error" : SecretRedactor.Redact(ex.Message);
        Log.Error("Fatal (" + source + ")", ex);
        try
        {
            string logPath = string.IsNullOrWhiteSpace(AppPaths.LogsDirectory)
                ? "(log chưa khởi tạo)" : AppPaths.LogsDirectory;
            MessageBox.Show(
                "Không khởi động được " + AppInfo.Name + "." + Environment.NewLine +
                Environment.NewLine + message + Environment.NewLine + Environment.NewLine +
                "Log: " + logPath,
                AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { }
    }
}
