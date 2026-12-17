namespace AiUsage.Core;

/// <summary>
/// Bounded background polling per provider. One provider's failure never blocks the
/// others. Backoff respects Retry-After; GET-only retries.
/// </summary>
public sealed class SyncScheduler : IDisposable
{
    private readonly Db _db;
    private readonly UsageState _state;
    private readonly AppSettings _config;
    private readonly Vault _vault;
    private readonly Dictionary<ProviderKind, IProviderAdapter> _adapters;
    /// <summary>
    /// Optional /activity importer, supplied by the app layer (it owns coverage + sync-run
    /// bookkeeping). When present the scheduler honours the "Tự đối soát 30 ngày" toggle
    /// instead of leaving history import to a manual button click.
    /// </summary>
    private readonly Func<CancellationToken, Task<ReconcileResult?>>? _historyImport;
    private readonly Dictionary<ProviderKind, SemaphoreSlim> _wake = new();
    private readonly Dictionary<ProviderKind, DateTimeOffset> _lastModels = new();
    private readonly Dictionary<ProviderKind, int> _failures = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _tasks = new();
    private bool _started;

    public SyncScheduler(Db db, UsageState state, AppSettings config, Vault vault,
        IEnumerable<IProviderAdapter> adapters,
        Func<CancellationToken, Task<ReconcileResult?>>? historyImport = null)
    {
        _historyImport = historyImport;
        _db = db;
        _state = state;
        _config = config;
        _vault = vault;
        _adapters = adapters.ToDictionary(a => a.Provider);
        foreach (var kind in ProviderKindExtensions.All) _wake[kind] = new SemaphoreSlim(0, 1);
    }

    public bool IsRunning => _started && !_cts.IsCancellationRequested;
    public event Action<ProviderKind, Exception?>? SyncCompleted;

    public void Start()
    {
        if (_started) return;
        _started = true;
        // Always keep one loop per provider so enabling a provider at runtime takes
        // effect immediately: SyncProviderAsync no-ops while it is disabled.
        foreach (var kind in ProviderKindExtensions.All)
            _tasks.Add(Task.Run(() => LoopAsync(kind, _cts.Token)));
        Log.Info("Scheduler started for " + _tasks.Count + " provider(s).");
    }

    public void SyncNow(ProviderKind? provider = null)
    {
        if (provider.HasValue)
        {
            if (_wake.TryGetValue(provider.Value, out var sem))
            {
                try { sem.Release(); } catch (SemaphoreFullException) { }
            }
        }
        else
        {
            foreach (var sem in _wake.Values)
            {
                try { sem.Release(); } catch (SemaphoreFullException) { }
            }
        }
    }

    private async Task LoopAsync(ProviderKind provider, CancellationToken ct)
    {
        // Stagger initial requests a little.
        try { await Task.Delay(provider switch
        {
            ProviderKind.OpenCodeGo => 300,
            ProviderKind.OpenRouter => 1200,
            _ => 2400,
        }, ct); } catch (OperationCanceledException) { return; }

        while (!ct.IsCancellationRequested)
        {
            int seconds = Math.Max(5, _config.Provider(provider).PollSeconds);
            try
            {
                await SyncProviderAsync(provider, ct);
                _failures[provider] = 0;
                SyncCompleted?.Invoke(provider, null);
            }
            catch (OperationCanceledException) { break; }
            catch (ProviderApiException ex)
            {
                _failures[provider] = Math.Min(8, _failures.GetValueOrDefault(provider) + 1);
                seconds = ComputeBackoff(provider, _failures[provider], ex.RetryAfter);
                Log.Warn($"Sync {provider}: {ex.Message}");
                SyncCompleted?.Invoke(provider, ex);
            }
            catch (Exception ex)
            {
                _failures[provider] = Math.Min(8, _failures.GetValueOrDefault(provider) + 1);
                seconds = ComputeBackoff(provider, _failures[provider], null);
                Log.Error("Sync " + provider, ex);
                SyncCompleted?.Invoke(provider, ex);
            }

            try
            {
                var delay = Task.Delay(TimeSpan.FromSeconds(seconds), ct);
                var wake = _wake[provider].WaitAsync(ct);
                await Task.WhenAny(delay, wake);
            }
            catch (OperationCanceledException) { break; }
        }
    }

    private int ComputeBackoff(ProviderKind provider, int failures, TimeSpan? retryAfter)
    {
        if (retryAfter.HasValue)
            return (int)Math.Clamp(retryAfter.Value.TotalSeconds, 5, 1800);
        int baseSeconds = Math.Max(5, _config.Provider(provider).PollSeconds);
        int exp = Math.Min(300, baseSeconds * (1 << Math.Min(5, failures)));
        int jitter = Random.Shared.Next(0, Math.Max(1, exp / 4));
        return Math.Clamp(exp + jitter, 5, 900);
    }

    private async Task SyncProviderAsync(ProviderKind provider, CancellationToken ct)
    {
        var pcfg = _config.Provider(provider);
        if (!pcfg.Enabled) return;
        if (!_adapters.TryGetValue(provider, out var adapter)) return;

        if (!_vault.IsUnlocked)
        {
            _state.SetConnection(provider, ConnectionStatus.Locked);
            return;
        }
        if (!_vault.HasSecret(pcfg.VaultKey))
        {
            _state.SetConnection(provider, ConnectionStatus.Disconnected);
            return;
        }

        var account = _db.GetAccounts().FirstOrDefault(a => a.Provider == provider);
        if (account == null)
        {
            _state.SetConnection(provider, ConnectionStatus.Disconnected);
            return;
        }

        long started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        int written = 0;
        string task = provider switch
        {
            ProviderKind.OpenCodeGo => "quota",
            ProviderKind.OpenRouter => "balance",
            _ => "metrics",
        };

        try
        {
            if (provider == ProviderKind.OpenCodeGo)
            {
                var quota = await adapter.FetchQuotaAsync(ct);
                if (quota != null)
                {
                    quota.CapturedAtMs = quota.CapturedAtMs == 0
                        ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : quota.CapturedAtMs;
                    string json = JsonUtil.Serialize(quota);
                    if (_db.SaveSnapshotIfChanged(account.Id, provider, "quota", quota.CapturedAtMs,
                            quota.ProviderTimestampMs, json, FreshnessStatus.Recent))
                        written++;
                    _state.ApplyQuota(quota);
                }
            }
            else if (provider == ProviderKind.OpenRouter)
            {
                var balance = await adapter.FetchBalanceAsync(ct);
                if (balance != null)
                {
                    balance.CapturedAtMs = balance.CapturedAtMs == 0
                        ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : balance.CapturedAtMs;
                    string json = JsonUtil.Serialize(balance);
                    if (_db.SaveSnapshotIfChanged(account.Id, provider, "balance", balance.CapturedAtMs,
                            balance.ProviderTimestampMs, json, FreshnessStatus.Recent))
                        written++;
                    _state.ApplyBalance(balance);
                    Log.Debug($"Balance OR source={balance.Source ?? "?"} amount={balance.AmountUsd?.ToString("0.000000") ?? "n/a"} " +
                              $"credits={balance.CreditsTotalUsd?.ToString("0.000000") ?? "n/a"} " +
                              $"usage={balance.CreditsUsageUsd?.ToString("0.000000") ?? "n/a"} " +
                              $"key={balance.Key?.Label ?? balance.Key?.Last4 ?? "n/a"} " +
                              $"mgmt={balance.Key?.IsManagementKey?.ToString() ?? "?"}");
                    if (balance.Source == "key_limit")
                        Log.Warn("Balance OR đang dùng /key limit_remaining, không phải /credits: " +
                                 "số dư có thể lệch so với dashboard OpenRouter.");
                }
                await ReconcileOpenRouterAsync(adapter, ct);
                await AutoImportHistoryAsync(account, provider, ct);
            }
            else
            {
                var metrics = await adapter.FetchMetricsAsync(ct);
                if (metrics != null)
                {
                    string json = JsonUtil.Serialize(metrics);
                    if (_db.SaveSnapshotIfChanged(account.Id, provider, "workspace_metrics", metrics.CapturedAtMs,
                            metrics.ProviderTimestampMs, json, FreshnessStatus.Recent))
                        written++;
                    _state.ApplyMetrics(metrics);
                }
            }

            // Model catalog: every 30 minutes or first run.
            if (!_lastModels.TryGetValue(provider, out var lastModels) ||
                DateTimeOffset.UtcNow - lastModels > TimeSpan.FromMinutes(30))
            {
                var models = await adapter.FetchModelsAsync(ct);
                if (models != null)
                {
                    string json = JsonUtil.Serialize(models);
                    long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    if (_db.SaveSnapshotIfChanged(account.Id, provider, "model_catalog", now, null, json,
                            FreshnessStatus.Recent))
                        written++;
                    _lastModels[provider] = DateTimeOffset.UtcNow;
                }
            }

            _state.SetConnection(provider, ConnectionStatus.Connected);
            _db.SetAccountStatus(account.Id, ConnectionStatus.Connected);
            _db.RecordSyncRun(account.Id, task, started,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "ok", 200, written, written, null, null, null);
            await _state.RefreshAsync();
        }
        catch (ProviderApiException ex)
        {
            var status = ex.IsAuthError ? ConnectionStatus.NeedsAttention
                : ex.IsRateLimited ? ConnectionStatus.NeedsAttention
                : ConnectionStatus.Error;
            _state.SetConnection(provider, status);
            _db.SetAccountStatus(account.Id, status);
            _db.RecordSyncRun(account.Id, task, started,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "error", ex.HttpStatus,
                0, written, ex.ErrorCode, ex.Message, null);
            throw;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _state.SetConnection(provider, ConnectionStatus.Error);
            _db.RecordSyncRun(account.Id, task, started,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "error", null,
                0, written, ex.GetType().Name, ex.Message, null);
            throw;
        }
    }

    /// <summary>
    /// Imports OpenRouter's 30-day /activity at most every 30 minutes when the provider
    /// toggle is on and a management key exists. This is what makes "Tự đối soát 30 ngày"
    /// actually fill models/trends instead of quietly doing nothing.
    /// </summary>
    private async Task AutoImportHistoryAsync(ProviderAccountRow account, ProviderKind provider, CancellationToken ct)
    {
        if (provider != ProviderKind.OpenRouter || _historyImport == null) return;
        var pcfg = _config.Provider(provider);
        if (!pcfg.ReconcileHistory) return;
        if (!_vault.IsUnlocked || !_vault.HasSecret(pcfg.ManagementVaultKey)) return;

        var coverage = _db.GetCoverage(account.Id, "history");
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        const long intervalMs = 30 * 60 * 1000L;
        long last = Math.Max(coverage?.LastSuccessAtMs ?? 0, coverage?.LastAttemptAtMs ?? 0);
        if (last > 0 && now - last < intervalMs) return;

        try
        {
            var result = await _historyImport(ct);
            if (result != null)
                Log.Info($"/activity tự đối soát: {result.Status}, đọc {result.RecordsRead} dòng, " +
                         $"ghi {result.RecordsWritten}.");
        }
        catch (Exception ex)
        {
            Log.Warn("/activity tự đối soát lỗi: " + SecretRedactor.Redact(ex.Message));
        }
    }

    private async Task ReconcileOpenRouterAsync(IProviderAdapter adapter, CancellationToken ct)
    {
        if (!_config.Provider(ProviderKind.OpenRouter).ReconcileHistory) return;
        var pending = _db.GetPendingReconciliation(ProviderKind.OpenRouter, 8);
        foreach (var local in pending)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var reconciled = await adapter.ReconcileEventAsync(local, ct);
                if (reconciled == null) continue;
                reconciled.ProviderAccountId = local.ProviderAccountId;
                reconciled.LocalCorrelationId = local.LocalCorrelationId;
                reconciled.ProviderRequestId = local.ProviderRequestId;
                reconciled.CaptureSource = CaptureSource.Analytics;
                _db.InsertEvent(reconciled);
            }
            catch (ProviderApiException ex)
            {
                Log.Warn("Reconcile generation: " + ex.Message);
                break;
            }
            catch (Exception ex)
            {
                Log.Warn("Reconcile generation: " + ex.Message);
            }
        }
    }

    public async Task StopAsync()
    {
        try { _cts.Cancel(); } catch { }
        try { await Task.WhenAll(_tasks).WaitAsync(TimeSpan.FromSeconds(3)); }
        catch { }
        _started = false;
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        foreach (var sem in _wake.Values) sem.Dispose();
        _cts.Dispose();
    }
}
