using AiUsage.Core;
using AiUsage.Gateway;
using AiUsage.Providers;

namespace AiUsage.App.UI;

/// <summary>Owns the long-lived objects and marshals data updates to the UI thread.</summary>
public sealed class AppRuntime : IDisposable
{
    private readonly Db _db;
    private readonly Vault _vault;
    private readonly AppSettings _config;
    private readonly UsageState _state;
    private readonly OverlayManager _overlay;
    private readonly SynchronizationContext _ui;
    private readonly bool _demo;
    private SyncScheduler? _scheduler;
    private GatewayServer? _gateway;
    private TrayController? _tray;
    private DashboardForm? _control;
    private int _uiUpdateQueued;
    private int _shuttingDown;
    private int _gatewayRequests;
    private readonly Dictionary<string, int> _alertLevels = new();
    private DateTimeOffset _lastAlertAt = DateTimeOffset.MinValue;

    public AppRuntime(Db db, Vault vault, AppSettings config, bool demo)
    {
        _db = db;
        _vault = vault;
        _config = config;
        _demo = demo;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        foreach (var kind in ProviderKindExtensions.All) EnsureProviderAccount(kind);
        _state = new UsageState(_db, _config, HasManagementKey);
        _state.SetSessionStart(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _state.SetVaultLocked(!_vault.IsUnlocked && !demo);
        _overlay = new OverlayManager(_state.Current);
        _state.Changed += OnStateChanged;
        _tray = new TrayController(this);
    }

    public AppSettings Config => _config;
    public Db Db => _db;
    public Vault Vault => _vault;
    public UsageState State => _state;
    public OverlayManager Overlay => _overlay;
    public bool IsDemo => _demo;
    public bool IsVaultUnlocked => _vault.IsUnlocked || _demo;
    public SyncScheduler? Scheduler => _scheduler;
    public GatewayServer? Gateway => _gateway;
    public int GatewayRequests => _gatewayRequests;

    /// <summary>Marshal an action from a pipe/scheduler thread onto the WinForms UI thread.</summary>
    public void PostToUi(Action action) => _ui.Post(_ => action(), null);

    public void Start()
    {
        _state.Refresh();
        _overlay.UpdateData(_state.Current);
        if (_config.Overlay.Enabled) _overlay.Show(); else _overlay.Hide();
        _tray?.Update(_state.Current);
        if (_demo)
        {
            _state.SetDemoSnapshot(DemoData.CreateSnapshot());
            Log.Info("DEMO mode: không gọi mạng, không ghi DB.");
            return;
        }
        _ = StartBackgroundAsync();
    }

    private async Task StartBackgroundAsync()
    {
        try
        {
            if (_vault.IsUnlocked)
            {
                await StartGatewayAsync();
                StartScheduler();
            }
            _state.Refresh();
        }
        catch (Exception ex)
        {
            Log.Error("StartBackground", ex);
            _tray?.ShowBalloon("AI Usage Monitor", "Lỗi khởi động: " + SecretRedactor.Redact(ex.Message),
                ToolTipIcon.Error);
        }
    }

    private async Task StartGatewayAsync()
    {
        if (!_config.Gateway.Enabled || !_vault.IsUnlocked)
        {
            _state.SetGateway(false, _config.Gateway.Port, _gatewayRequests);
            return;
        }
        try
        {
            string? token = _vault.GetSecret("gateway.local_token");
            if (string.IsNullOrWhiteSpace(token))
            {
                token = GatewaySecurity.NewLocalToken();
                _vault.SetSecret("gateway.local_token", token);
            }
            var options = new GatewayOptions
            {
                Settings = _config.Gateway,
                LocalToken = token,
                AccountIdResolver = kind => _config.Provider(kind).AccountId,
                KeyResolver = kind => _vault.GetSecret(_config.Provider(kind).VaultKey),
                BaseUrlResolver = kind => _config.Provider(kind).BaseUrl,
                EventSink = OnGatewayEventAsync,
                RequestObserved = () =>
                {
                    Interlocked.Increment(ref _gatewayRequests);
                    _state.SetGateway(true, _gateway?.ActualPort ?? _config.Gateway.Port, _gatewayRequests);
                },
            };
            _gateway = new GatewayServer(options);
            bool ok = await _gateway.StartAsync();
            _state.SetGateway(ok, _gateway.ActualPort, _gatewayRequests);
            if (ok && _gateway.ActualPort != _config.Gateway.Port)
            {
                _config.Gateway.Port = _gateway.ActualPort;
                ConfigManager.Save();
                _tray?.ShowBalloon("Gateway", "Cổng cấu hình bận; đang dùng " + _gateway.ActualPort,
                    ToolTipIcon.Warning);
            }
            if (!ok)
                _tray?.ShowBalloon("Gateway", _gateway.LastError ?? "Không khởi động được.",
                    ToolTipIcon.Error);
        }
        catch (Exception ex)
        {
            Log.Error("Gateway start", ex);
            _state.SetGateway(false, _config.Gateway.Port, _gatewayRequests);
            _tray?.ShowBalloon("Gateway", SecretRedactor.Redact(ex.Message), ToolTipIcon.Error);
        }
    }

    private void StartScheduler()
    {
        if (_scheduler != null || !_vault.IsUnlocked || _demo) return;
        var adapters = ProviderAdapterFactory.CreateAll(_config, _vault);
        _scheduler = new SyncScheduler(_db, _state, _config, _vault, adapters,
            _ => ImportOpenRouterHistoryAsync());
        _scheduler.SyncCompleted += (provider, ex) =>
        {
            if (ex == null) return;
            _ui.Post(_ => _tray?.ShowBalloon(provider.ToDisplay(),
                SecretRedactor.Redact(ex.Message), ToolTipIcon.Warning), null);
        };
        _scheduler.Start();
    }

    private async Task OnGatewayEventAsync(UsageEvent e)
    {
        try
        {
            var result = _db.InsertEvent(e);
            Log.Debug("Gateway event " + result + " " + e.Provider.ToId() + " " + e.ProviderRequestId);
            await _state.RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Gateway event insert", ex);
        }
    }

    private void OnStateChanged()
    {
        if (Volatile.Read(ref _shuttingDown) != 0) return;
        if (Interlocked.Exchange(ref _uiUpdateQueued, 1) != 0) return;
        _ui.Post(_ =>
        {
            Interlocked.Exchange(ref _uiUpdateQueued, 0);
            if (Volatile.Read(ref _shuttingDown) != 0) return;
            var snapshot = _state.Current;
            _overlay.UpdateData(snapshot);
            _control?.OnSnapshot(snapshot);
            _tray?.Update(snapshot);
            CheckAlerts(snapshot);
        }, null);
    }

    private void CheckAlerts(UsageSnapshot snapshot)
    {
        if (DateTimeOffset.UtcNow - _lastAlertAt < TimeSpan.FromSeconds(20)) return;
        int warn = _config.Alerts.WarnPercent;
        int hot = _config.Alerts.HotPercent;
        int hysteresis = _config.Alerts.HysteresisPercent;

        if (snapshot.GoQuota is { } q)
        {
            double max = new[] { q.RollingPercent, q.WeeklyPercent, q.MonthlyPercent }
                .Where(v => v.HasValue).Select(v => v!.Value).DefaultIfEmpty(double.NaN).Max();
            if (!double.IsNaN(max))
            {
                int level = max >= 100 ? 3 : max >= hot ? 2 : max >= warn ? 1 : 0;
                int previous = _alertLevels.GetValueOrDefault("goq");
                if (level > previous)
                {
                    _alertLevels["goq"] = level;
                    _lastAlertAt = DateTimeOffset.UtcNow;
                    _tray?.ShowBalloon("OpenCode Go quota",
                        $"Đã dùng {max:0.#}% (ngưỡng {warn}% / {hot}%).", ToolTipIcon.Warning);
                }
                else if (level == 0 && previous > 0 && max < warn - hysteresis)
                {
                    _alertLevels["goq"] = 0;
                }
            }
        }

        foreach (var balance in snapshot.Balances)
        {
            string key = "bal:" + balance.Provider.ToId();
            bool low = balance.AmountUsd.HasValue && balance.AmountUsd.Value <= _config.Alerts.LowBalanceUsd;
            int previous = _alertLevels.GetValueOrDefault(key);
            if (low && previous == 0)
            {
                _alertLevels[key] = 1;
                _lastAlertAt = DateTimeOffset.UtcNow;
                _tray?.ShowBalloon(balance.Label + " balance",
                    "Số dư thấp: " + Fmt.Money(balance.AmountUsd ?? 0), ToolTipIcon.Warning);
            }
            else if (!low && previous == 1 &&
                     (!balance.AmountUsd.HasValue || balance.AmountUsd.Value > _config.Alerts.LowBalanceUsd * 1.1))
            {
                _alertLevels[key] = 0;
            }
        }
    }

    /// <summary>
    /// True when an OpenRouter management/provisioning key is present in the unlocked
    /// vault. /activity (30-day history) is the only endpoint that requires it, so the
    /// dashboard uses this to explain gateway-only totals instead of showing zeros.
    /// </summary>
    private bool HasManagementKey(ProviderKind provider)
    {
        if (_demo || !_vault.IsUnlocked) return false;
        string name = _config.Provider(provider).ManagementVaultKey;
        return !string.IsNullOrWhiteSpace(name) && _vault.HasSecret(name);
    }

    public void EnsureProviderAccount(ProviderKind provider)
    {
        var pcfg = _config.Provider(provider);
        var account = _db.EnsureAccount(provider, pcfg.DisplayName, pcfg.VaultKey, pcfg.AccountId);
        if (!string.Equals(pcfg.AccountId, account.Id, StringComparison.OrdinalIgnoreCase))
        {
            pcfg.AccountId = account.Id;
            ConfigManager.SaveDeferred();
        }
    }

    public void SetProviderEnabled(ProviderKind provider, bool enabled)
    {
        _config.Provider(provider).Enabled = enabled;
        ConfigManager.Save();
        if (enabled)
        {
            EnsureProviderAccount(provider);
            SyncNow(provider);
        }
        _state.Refresh();
    }

    public void SyncNow(ProviderKind? provider = null)
    {
        _scheduler?.SyncNow(provider);
        _ = _state.RefreshAsync();
    }

    /// <summary>
    /// Manual OpenRouter 30-day import. Uses the management key from the vault and
    /// upserts daily/model activity rows; no prompt or completion content is stored.
    ///
    /// This never throws for "history is unavailable" (no management key, /activity
    /// 401/403): it records the outcome, persists coverage + a sync_runs row and returns
    /// a result with <see cref="ReconcileResult.Status"/> and
    /// <see cref="ReconcileResult.Reason"/> so the dashboard can say WHY history is
    /// missing instead of rendering zeros. Every attempt is logged with row counts and
    /// the failure reason, never with key material.
    /// </summary>
    public async Task<ReconcileResult?> ImportOpenRouterHistoryAsync()
    {
        var pcfg = _config.Provider(ProviderKind.OpenRouter);
        string? management = _vault.IsUnlocked ? _vault.GetSecret(pcfg.ManagementVaultKey) : null;

        var account = _db.GetAccounts().FirstOrDefault(a => a.Provider == ProviderKind.OpenRouter);
        if (account == null)
        {
            EnsureProviderAccount(ProviderKind.OpenRouter);
            account = _db.GetAccounts().FirstOrDefault(a => a.Provider == ProviderKind.OpenRouter);
        }
        if (account == null) throw new InvalidOperationException("Chưa có provider account OpenRouter.");

        long started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var range = new TimeRange(started - 30L * 24 * 3600 * 1000, started);

        if (string.IsNullOrWhiteSpace(management))
        {
            var skipped = new ReconcileResult
            {
                Status = "skipped",
                NeedsManagementKey = true,
                Reason = "Chưa có Management key: /activity (lịch sử 30 ngày) chỉ đọc được bằng " +
                         "management/provisioning key của OpenRouter.",
            };
            RecordHistoryFailure(account, started, skipped.Status, "missing_management_key",
                skipped.Reason!, httpStatus: null);
            Log.Warn("Import /activity bỏ qua: " + skipped.Reason);
            await _state.RefreshAsync();
            return skipped;
        }

        var adapter = new OpenRouterAdapter(pcfg,
            () => _vault.GetSecret(pcfg.VaultKey), () => management);
        try
        {
            var result = await adapter.ReconcileHistoryAsync(range, CancellationToken.None);
            if (result == null)
            {
                var empty = new ReconcileResult
                {
                    Status = "error",
                    Reason = "Không đọc được phản hồi /activity.",
                };
                RecordHistoryFailure(account, started, empty.Status, "activity_unreadable",
                    empty.Reason!, null);
                return empty;
            }

            if (result.Status != "ok")
            {
                RecordHistoryFailure(account, started, result.Status,
                    result.NeedsManagementKey ? "activity_forbidden" : "activity_error",
                    result.Reason ?? "Không đọc được /activity.", null);
                Log.Warn("Import /activity thất bại (" + result.Status + "): " +
                         (result.Reason ?? "không rõ lý do") +
                         $", đọc {result.RecordsRead} dòng, không ghi dòng nào.");
                await _state.RefreshAsync();
                return result;
            }

            // /activity is authoritative for the UTC day+model it covers. Store every row;
            // Db.InsertEvent supersedes the gateway rows for the same day+model so direct
            // (non-gateway) usage is counted exactly once instead of being dropped.
            int written = 0, duplicates = 0, superseded = 0;
            foreach (var e in result.Events)
            {
                e.ProviderAccountId = account.Id;
                long dayStart = ((e.CompletedAtMs ?? e.LocallyObservedAtMs) / 86_400_000L) * 86_400_000L;
                superseded += _db.CountLiveGatewayRows(account.Id, dayStart, e.ActualModel ?? "");
                var insert = _db.InsertEvent(e);
                if (insert == InsertEventResult.Duplicate) duplicates++;
                else written++;
            }

            long finished = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            result.RecordsWritten = written;
            result.SupersededGatewayRows = superseded;

            _db.SaveCoverage(new DataCoverageRow
            {
                ProviderAccountId = account.Id,
                Provider = ProviderKind.OpenRouter,
                Scope = "history",
                CoveredFromUtcMs = result.CoveredFromUtcMs,
                CoveredToUtcMs = result.CoveredToUtcMs,
                Source = "activity",
                IsPartial = false,
                NeedsManagementKey = false,
                Reason = null,
                LastAttemptAtMs = finished,
                LastSuccessAtMs = finished,
                RecordsRead = result.RecordsRead,
                RecordsWritten = written,
            });
            _db.RecordSyncRun(account.Id, "history", started, finished, "ok", 200,
                result.RecordsRead, written, null, null, null);
            Log.Info($"Import /activity: đọc {result.RecordsRead} dòng, ghi {written} " +
                     $"(trùng {duplicates}), supersede {superseded} dòng gateway, " +
                     $"phủ {CoveredText(result.CoveredFromUtcMs, result.CoveredToUtcMs)}.");
            await _state.RefreshAsync();
            return result;
        }
        catch (ProviderApiException ex)
        {
            RecordHistoryFailure(account, started, "error", ex.ErrorCode ?? "activity_error",
                ex.Message, ex.HttpStatus);
            Log.Warn("Import /activity lỗi HTTP: " + ex.Message);
            return new ReconcileResult { Status = "error", Reason = ex.Message };
        }
        catch (Exception ex)
        {
            RecordHistoryFailure(account, started, "error", ex.GetType().Name, ex.Message, null);
            Log.Error("Import /activity lỗi", ex);
            return new ReconcileResult { Status = "error", Reason = SecretRedactor.Redact(ex.Message) };
        }
    }

    /// <summary>
    /// Records a failed/skipped history import: keeps any previously imported coverage,
    /// refreshes the attempt time and reason, and writes a sync_runs row for diagnostics.
    /// </summary>
    private void RecordHistoryFailure(ProviderAccountRow account, long started, string status,
        string errorCode, string reason, int? httpStatus)
    {
        string safe = SecretRedactor.Redact(reason);
        try
        {
            var coverage = _db.GetCoverage(account.Id) ?? new DataCoverageRow
            {
                ProviderAccountId = account.Id,
                Provider = ProviderKind.OpenRouter,
                Scope = "history",
                Source = "none",
                IsPartial = true,
            };
            coverage.LastAttemptAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            coverage.Reason = safe;
            coverage.NeedsManagementKey = errorCode is "missing_management_key" or "activity_forbidden"
                or "activity_unauthorized";
            if (coverage.Source != "activity") coverage.IsPartial = true;
            _db.SaveCoverage(coverage);
            _db.RecordSyncRun(account.Id, "history", started,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), status, httpStatus,
                0, 0, errorCode, safe, null);
        }
        catch (Exception ex)
        {
            Log.Warn("Không ghi được trạng thái import: " + ex.Message);
        }
    }

    private static string CoveredText(long? fromMs, long? toMs) =>
        fromMs.HasValue && toMs.HasValue
            ? Fmt.LocalDate(fromMs) + " → " + Fmt.LocalDate(toMs)
            : "không rõ";

    public async Task RestartGatewayAsync()
    {
        await StopGatewayAsync();
        if (_vault.IsUnlocked && !_demo) await StartGatewayAsync();
        _state.Refresh();
    }

    public void ToggleOverlay()
    {
        if (_overlay.Visible) _overlay.Hide(); else _overlay.Show();
        _config.Overlay.Enabled = _overlay.Visible;
        ConfigManager.Save();
    }

    public void SetOverlayVisible(bool visible)
    {
        if (visible) _overlay.Show(); else _overlay.Hide();
        _config.Overlay.Enabled = visible;
        ConfigManager.Save();
    }

    /// <summary>
    /// Shows the single control window and selects a page. The window is created once,
    /// then only re-shown/focused: no second control Form is ever constructed.
    /// </summary>
    public void ShowDashboard(string panel = "overview")
    {
        if (_control == null || _control.IsDisposed)
        {
            _control = new DashboardForm(this);
            AppState.ControlForm = _control;
        }
        if (!_control.Visible) _control.Show();
        if (_control.WindowState == FormWindowState.Minimized) _control.WindowState = FormWindowState.Normal;
        _control.BringToFront();
        _control.Activate();
        _control.ShowPanel(panel);
    }

    /// <summary>Opens the control window on the Providers page (key management lives there).</summary>
    public void ShowProviders() => ShowDashboard("providers");

    public void ShowSettings()
    {
        ShowDashboard("settings");
    }

    public void UnlockVault()
    {
        if (_vault.IsUnlocked) return;
        using var form = new VaultUnlockForm(_vault);
        if (form.ShowDialog() == DialogResult.OK || form.DialogResult == DialogResult.Retry)
        {
            if (!_vault.IsUnlocked)
            {
                using var create = new VaultUnlockForm(_vault);
                if (create.ShowDialog() != DialogResult.OK) return;
            }
            AfterUnlock();
        }
    }

    private void AfterUnlock()
    {
        _state.SetVaultLocked(false);
        foreach (var kind in ProviderKindExtensions.All) EnsureProviderAccount(kind);
        _ = StartBackgroundAsync();
        _tray?.ShowBalloon("Vault", "Đã mở khoá. Provider sẽ kết nối lại.", ToolTipIcon.Info);
        _control?.OnSnapshot(_state.Current);
    }

    public void LockVault()
    {
        _vault.Lock();
        _state.SetVaultLocked(true);
        _ = StopGatewayAsync();
        _ = _scheduler?.StopAsync() ?? Task.CompletedTask;
        _scheduler?.Dispose();
        _scheduler = null;
        _state.Refresh();
        _tray?.ShowBalloon("Vault", "Đã khoá. Gateway tạm dừng.", ToolTipIcon.Info);
    }

    private async Task StopGatewayAsync()
    {
        if (_gateway != null)
        {
            await _gateway.StopAsync();
            _gateway = null;
        }
        _state.SetGateway(false, _config.Gateway.Port, _gatewayRequests);
    }

    public void BackupNow()
    {
        try
        {
            string path = _db.Backup();
            _tray?.ShowBalloon("Backup", Path.GetFileName(path), ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            Log.Error("Backup", ex);
            MessageBox.Show("Backup lỗi: " + SecretRedactor.Redact(ex.Message));
        }
    }

    public void ExportCsv()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "CSV (*.csv)|*.csv", FileName = "ai-usage-" + DateTime.Now.ToString("yyyyMMdd") + ".csv",
        };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        try
        {
            int count = Exporter.ExportCsv(_db, dialog.FileName, new EventFilter());
            MessageBox.Show("Đã xuất " + count + " request (metadata, không có nội dung prompt).",
                "Export", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Export lỗi: " + SecretRedactor.Redact(ex.Message));
        }
    }

    public void ExportJson()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "JSON (*.json)|*.json", FileName = "ai-usage-" + DateTime.Now.ToString("yyyyMMdd") + ".json",
        };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        try
        {
            int count = Exporter.ExportJson(_db, dialog.FileName, new EventFilter());
            MessageBox.Show("Đã xuất " + count + " request.", "Export",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Export lỗi: " + SecretRedactor.Redact(ex.Message));
        }
    }

    public void ExportDiagnostics()
    {
        try
        {
            string path = Exporter.ExportDiagnostics(_db, _config, !_vault.IsUnlocked);
            MessageBox.Show("Đã tạo chẩn đoán (không có key/nội dung):\n" + path,
                "Diagnostics", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Diagnostics lỗi: " + SecretRedactor.Redact(ex.Message));
        }
    }

    public void ClearData()
    {
        if (MessageBox.Show("Xoá toàn bộ request/snapshot/sync history?\nKhông xoá API key hay config.",
                "Xoá dữ liệu", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        _db.ClearUsageData();
        _state.Refresh();
        _tray?.ShowBalloon("Dữ liệu", "Đã xoá usage/snapshot/sync history.", ToolTipIcon.Info);
    }

    public void OpenAppFolder()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppPaths.BaseDirectory)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) { Log.Warn("Open folder: " + ex.Message); }
    }

    public void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppPaths.LogsDirectory)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex) { Log.Warn("Open logs: " + ex.Message); }
    }

    public void ShowPrerequisites()
    {
        var manager = new PrereqManager(AppPaths.PrereqsPath);
        var statuses = manager.CheckAll();
        string text = statuses.Count == 0
            ? "Không có thành phần bắt buộc. App self-contained."
            : string.Join(Environment.NewLine, statuses.Select(s => s.Id + ": " + s.Message));
        MessageBox.Show(text, "Prerequisites", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    public void Shutdown()
    {
        if (Interlocked.Exchange(ref _shuttingDown, 1) != 0) return;
        try
        {
            try { _scheduler?.StopAsync().GetAwaiter().GetResult(); } catch { }
            _scheduler?.Dispose();
            try { _gateway?.StopAsync().GetAwaiter().GetResult(); } catch { }
            _db.Checkpoint();
            ConfigManager.Flush();
            _vault.Lock();
            _overlay.Dispose();
            _tray?.Dispose();
            _control?.Dispose();
            Log.Info("Shutdown sạch.");
        }
        catch (Exception ex)
        {
            Log.Error("Shutdown", ex);
        }
        finally
        {
            Application.Exit();
        }
    }

    public void Dispose()
    {
        try { _state.Changed -= OnStateChanged; } catch { }
        try { _scheduler?.Dispose(); } catch { }
        try { _tray?.Dispose(); } catch { }
        try { _overlay.Dispose(); } catch { }
    }
}
