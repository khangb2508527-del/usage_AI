namespace AiUsage.Core;

public sealed class UsageState
{
    private readonly Db _db;
    private readonly AppSettings _config;
    private readonly Func<ProviderKind, bool>? _hasManagementKey;
    private readonly object _sync = new();
    private readonly Dictionary<ProviderKind, BalanceSnapshot> _balances = new();
    private readonly Dictionary<ProviderKind, WorkspaceMetrics> _metrics = new();
    private readonly Dictionary<ProviderKind, ConnectionStatus> _connections = new();

    private UsageSnapshot _snapshot;
    private QuotaSnapshot? _quota;
    private bool _vaultLocked;
    private bool _gatewayRunning;
    private int _gatewayPort;
    private long _gatewayRequests;
    private bool _demoMode;
    private long? _sessionStartMs;
    private DateTimeOffset _lastRefresh = DateTimeOffset.MinValue;

    public UsageState(Db db, AppSettings config, Func<ProviderKind, bool>? hasManagementKey = null)
    {
        _db = db;
        _config = config;
        _hasManagementKey = hasManagementKey;
        _sessionStartMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _snapshot = BuildEmpty();
    }

    public event Action? Changed;

    public UsageSnapshot Current
    {
        get { lock (_sync) return _snapshot; }
    }

    public bool VaultLocked
    {
        get { lock (_sync) return _vaultLocked; }
    }

    public void SetSessionStart(long ms)
    {
        lock (_sync) _sessionStartMs = ms;
    }

    public void SetStatsWindow(StatsWindow window)
    {
        _config.Overlay.StatsWindow = window.ToId();
        ConfigManager.SaveDeferred();
        Refresh();
    }

    public Task RefreshAsync() => Task.Run(Refresh);

    public void Refresh()
    {
        try
        {
            lock (_sync)
            {
                if (_demoMode) return;
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var window = StatsWindowExtensions.Parse(_config.Overlay.StatsWindow);
                var range = StatsWindowRange.Resolve(window, now, _sessionStartMs);
                var accounts = _db.GetAccounts();
                var aggregates = _db.AggregateByProvider(range.FromMs, range.ToMs);
                var last = _db.GetLastEvent();
                LoadLatestSnapshots(accounts);
                var providers = new List<ProviderUsage>();

                foreach (var kind in ProviderKindExtensions.All)
                {
                    var pcfg = _config.Provider(kind);
                    if (!pcfg.Enabled) continue;
                    var account = accounts.FirstOrDefault(a => a.Provider == kind);
                    var agg = aggregates.FirstOrDefault(a => a.Provider == kind);
                    var usage = new ProviderUsage
                    {
                        Provider = kind,
                        AccountId = account?.Id ?? pcfg.AccountId,
                        DisplayName = string.IsNullOrWhiteSpace(pcfg.DisplayName) ? kind.ToDisplay() : pcfg.DisplayName,
                        PollSeconds = pcfg.PollSeconds,
                        Requests = agg?.Requests ?? 0,
                        Failed = agg?.Failed ?? 0,
                        InputTokens = agg?.InputTokens,
                        OutputTokens = agg?.OutputTokens,
                        CachedReadTokens = agg?.CachedReadTokens,
                        CacheWriteTokens = agg?.CacheWriteTokens,
                        CacheEligibleTokens = agg?.CacheEligibleForRate,
                        CostExact = agg?.CostExact ?? 0,
                        CostEstimated = agg?.CostEstimated ?? 0,
                        AllowanceCost = agg?.AllowanceCost > 0 ? agg.AllowanceCost : null,
                        CostUnavailableRequests = agg?.CostUnavailableRequests ?? 0,
                        CacheKnownRequests = agg?.CacheKnownRequests ?? 0,
                        CacheHitRequests = agg?.CacheHitRequests ?? 0,
                        CacheHitRate = agg?.TokenCacheHitRate,
                        LastRequestAtMs = agg?.LastEventAtMs,
                        LastSuccessAtMs = agg?.LastSuccessAtMs,
                        LastEventAtMs = agg?.LastEventAtMs,
                        Connection = _vaultLocked
                            ? ConnectionStatus.Locked
                            : _connections.TryGetValue(kind, out var conn)
                                ? conn
                                : account?.ConnectionStatus ?? ConnectionStatus.Unknown,
                    };

                    if (kind == ProviderKind.OrcaRouter && _metrics.TryGetValue(kind, out var metrics))
                        ApplyMetricsToUsage(usage, metrics, now);

                    usage.Coverage = BuildCoverage(kind, account, range, usage);
                    // One-line, user-facing status the overlay/tray can show verbatim.
                    usage.StatusMessage = usage.Coverage.IsPartial ? usage.Coverage.Reason : null;
                    usage.Freshness = DetermineFreshness(usage, now);
                    providers.Add(usage);
                }

                // Balances / quota are captured data too: without this the "Data:" badge
                // reads Stale while /credits is returning fresh values every poll.
                foreach (var usage in providers)
                {
                    if (_balances.TryGetValue(usage.Provider, out var balance) && balance.CapturedAtMs > 0)
                        usage.DataCapturedAtMs = Max(usage.DataCapturedAtMs, balance.CapturedAtMs);
                    if (usage.Provider == ProviderKind.OpenCodeGo && _quota is { CapturedAtMs: > 0 })
                        usage.DataCapturedAtMs = Max(usage.DataCapturedAtMs, _quota.CapturedAtMs);
                    usage.Freshness = DetermineFreshness(usage, now);
                }

                var balances = _balances.Values
                    .Where(b => _config.Provider(b.Provider).Enabled)
                    .Select(b => new BalanceInfo
                    {
                        Provider = b.Provider,
                        Label = b.Label,
                        AmountUsd = b.AmountUsd,
                        CurrencyLabel = b.CurrencyLabel,
                        CapturedAtMs = b.CapturedAtMs,
                        Source = b.Source,
                        CreditsTotalUsd = b.CreditsTotalUsd,
                        CreditsUsageUsd = b.CreditsUsageUsd,
                        Freshness = AgeFreshness(now, b.CapturedAtMs, 60_000),
                    })
                    .OrderBy(b => b.Provider)
                    .ToList();

                _snapshot = new UsageSnapshot
                {
                    GeneratedAtMs = now,
                    Window = window,
                    WindowStartMs = range.FromMs,
                    WindowEndMs = range.ToMs,
                    Providers = providers,
                    LastEvent = last != null && _config.Provider(last.Provider).Enabled ? last : null,
                    GoQuota = _config.Provider(ProviderKind.OpenCodeGo).Enabled ? _quota : null,
                    Balances = balances,
                    Coverage = CombineCoverage(providers),
                    OpenRouterKey = _balances.TryGetValue(ProviderKind.OpenRouter, out var orBalance)
                        ? orBalance.Key
                        : null,
                    VaultLocked = _vaultLocked,
                    GatewayRunning = _gatewayRunning,
                    GatewayPort = _gatewayPort,
                    GatewayRequests = _gatewayRequests,
                    SessionStartMs = _sessionStartMs,
                };
                _lastRefresh = DateTimeOffset.UtcNow;
            }
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error("UsageState.Refresh", ex);
        }
    }

    private void LoadLatestSnapshots(List<ProviderAccountRow> accounts)
    {
        foreach (var account in accounts)
        {
            try
            {
                if (account.Provider == ProviderKind.OpenCodeGo && _quota == null)
                {
                    var snap = _db.GetLatestSnapshot(account.Id, "quota");
                    if (snap != null)
                    {
                        var q = JsonUtil.Deserialize<QuotaSnapshot>(snap.PayloadJson);
                        if (q != null) _quota = q;
                    }
                }
                else if (account.Provider == ProviderKind.OpenRouter && !_balances.ContainsKey(account.Provider))
                {
                    var snap = _db.GetLatestSnapshot(account.Id, "balance");
                    if (snap != null)
                    {
                        var b = JsonUtil.Deserialize<BalanceSnapshot>(snap.PayloadJson);
                        if (b != null) _balances[b.Provider] = b;
                    }
                }
                else if (account.Provider == ProviderKind.OrcaRouter && !_metrics.ContainsKey(account.Provider))
                {
                    var snap = _db.GetLatestSnapshot(account.Id, "workspace_metrics");
                    if (snap != null)
                    {
                        var m = JsonUtil.Deserialize<WorkspaceMetrics>(snap.PayloadJson);
                        if (m != null) _metrics[m.Provider] = m;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Snapshot không đọc được (" + account.Provider + "): " + ex.Message);
            }
        }
    }

    private void ApplyMetricsToUsage(ProviderUsage usage, WorkspaceMetrics metrics, long now)
    {
        usage.IsRolling30Day = metrics.Rolling30Day;
        if (metrics.Requests.HasValue) usage.Requests = (long)Math.Round(metrics.Requests.Value);
        if (metrics.InputTokens.HasValue) usage.InputTokens = (long)Math.Round(metrics.InputTokens.Value);
        if (metrics.OutputTokens.HasValue) usage.OutputTokens = (long)Math.Round(metrics.OutputTokens.Value);
        if (metrics.CachedReadTokens.HasValue) usage.CachedReadTokens = (long)Math.Round(metrics.CachedReadTokens.Value);
        if (metrics.CacheWriteTokens.HasValue) usage.CacheWriteTokens = (long)Math.Round(metrics.CacheWriteTokens.Value);
        if (metrics.CostUsd.HasValue)
        {
            usage.CostExact = metrics.CostUsd.Value;
            usage.CostEstimated = 0;
            usage.CostUnavailableRequests = 0;
        }
        usage.CacheHitRate = metrics.CacheHitRate;
        usage.DataCapturedAtMs = metrics.CapturedAtMs;
    }

    /// <summary>
    /// Describes how much of the requested window is really backed by rows. The extent is
    /// measured over a 400-day horizon (not just the window) so "history starts on day X"
    /// is reported even when today's window has no rows.
    /// </summary>
    private UsageCoverage BuildCoverage(ProviderKind kind, ProviderAccountRow? account,
        TimeRange window, ProviderUsage usage)
    {
        var coverage = new UsageCoverage();
        bool openRouter = kind == ProviderKind.OpenRouter;
        bool hasManagementKey = openRouter && (_hasManagementKey?.Invoke(kind) ?? false);
        coverage.NeedsManagementKey = openRouter && !hasManagementKey;

        DataCoverageRow? stored = null;
        var horizon = new TimeRange(window.FromMs - 400L * 86_400_000L, window.ToMs);
        if (account != null)
        {
            try
            {
                stored = _db.GetCoverage(account.Id);
                var analytics = _db.GetCaptureExtent(account.Id, CaptureSource.Analytics, horizon.FromMs, horizon.ToMs);
                var gateway = _db.GetCaptureExtent(account.Id, CaptureSource.LocalGateway, horizon.FromMs, horizon.ToMs);
                coverage.AnalyticsRequests = analytics.Requests;
                coverage.GatewayRequests = gateway.Requests;

                if (analytics.Rows > 0 && analytics.MinMs.HasValue)
                {
                    coverage.Source = "activity";
                    coverage.CoveredFromUtcMs = analytics.MinMs;
                    coverage.CoveredToUtcMs = analytics.MaxMs;
                    // Day-granular: one UTC day of slack before calling the window partial.
                    // "No rows for today" is a real zero when the last import happened after
                    // the window started; only a stale/absent import makes it partial.
                    bool staleImport = stored?.LastSuccessAtMs is long lastImported
                        ? lastImported < window.FromMs
                        : analytics.MaxMs.HasValue && analytics.MaxMs.Value < window.ToMs - 86_400_000L;
                    coverage.IsPartial = analytics.MinMs.Value > window.FromMs + 86_400_000L || staleImport;
                }
                else if (gateway.Rows > 0)
                {
                    coverage.Source = "gateway";
                    coverage.CoveredFromUtcMs = gateway.MinMs;
                    coverage.CoveredToUtcMs = gateway.MaxMs;
                    coverage.IsPartial = true;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Coverage không đọc được (" + kind + "): " + ex.Message);
            }
        }

        if (stored != null)
        {
            coverage.LastImportAttemptAtMs = stored.LastAttemptAtMs;
            coverage.LastImportSuccessAtMs = stored.LastSuccessAtMs;
            if (!string.IsNullOrWhiteSpace(stored.Reason)) coverage.Reason = stored.Reason;
        }

        if (coverage.Source == "activity")
        {
            if (coverage.IsPartial && string.IsNullOrWhiteSpace(coverage.Reason))
                coverage.Reason = "Dữ liệu /activity chưa phủ hết cửa sổ đang xem.";
            return coverage;
        }

        if (coverage.Source == "gateway")
        {
            coverage.Reason ??= hasManagementKey
                ? "Chưa import /activity 30 ngày: số liệu chỉ gồm traffic qua gateway nội bộ."
                : "Chưa có Management key nên không đọc được /activity: số liệu chỉ gồm traffic " +
                  "qua gateway nội bộ, request gọi trực tiếp OpenRouter không được đếm.";
            return coverage;
        }

        bool keyOnly = openRouter && usage.Requests == 0 &&
                       _balances.TryGetValue(kind, out var balance) && balance.Key != null;
        coverage.Source = keyOnly ? "key" : "none";
        coverage.IsPartial = true;
        if (keyOnly)
        {
            coverage.Reason ??= "Chưa có Management key: chỉ có số liệu theo key từ /key " +
                                "(daily/weekly/monthly), không phải tổng workspace của /activity; " +
                                "chưa có request nào đi qua gateway.";
            return coverage;
        }

        coverage.Reason ??= openRouter
            ? hasManagementKey
                ? "Chưa có dòng usage nào: bấm Đối soát lịch sử để import /activity 30 ngày."
                : "Chưa có Management key nên không thể import /activity; cũng chưa có request " +
                  "nào đi qua gateway."
            : "Chưa có dữ liệu usage cho provider này.";
        return coverage;
    }

    private static UsageCoverage CombineCoverage(IReadOnlyList<ProviderUsage> providers)
    {
        if (providers.Count == 0)
            return new UsageCoverage
            {
                Source = "none",
                IsPartial = true,
                Reason = "Chưa bật provider nào.",
            };

        var list = providers.Select(p => p.Coverage).ToList();
        long? from = null, to = null, attempted = null, imported = null;
        foreach (var c in list)
        {
            if (c.CoveredFromUtcMs.HasValue) from = from.HasValue ? Math.Min(from.Value, c.CoveredFromUtcMs.Value) : c.CoveredFromUtcMs;
            if (c.CoveredToUtcMs.HasValue) to = to.HasValue ? Math.Max(to.Value, c.CoveredToUtcMs.Value) : c.CoveredToUtcMs;
            if (c.LastImportAttemptAtMs.HasValue) attempted = attempted.HasValue ? Math.Max(attempted.Value, c.LastImportAttemptAtMs.Value) : c.LastImportAttemptAtMs;
            if (c.LastImportSuccessAtMs.HasValue) imported = imported.HasValue ? Math.Max(imported.Value, c.LastImportSuccessAtMs.Value) : c.LastImportSuccessAtMs;
        }
        return new UsageCoverage
        {
            Source = list.Any(c => c.Source == "activity") ? "activity"
                : list.Any(c => c.Source == "gateway") ? "gateway"
                : list.Any(c => c.Source == "key") ? "key"
                : "none",
            CoveredFromUtcMs = from,
            CoveredToUtcMs = to,
            IsPartial = list.Any(c => c.IsPartial),
            NeedsManagementKey = list.Any(c => c.NeedsManagementKey),
            AnalyticsRequests = list.Sum(c => c.AnalyticsRequests),
            GatewayRequests = list.Sum(c => c.GatewayRequests),
            LastImportAttemptAtMs = attempted,
            LastImportSuccessAtMs = imported,
            Reason = list.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c.Reason))?.Reason,
        };
    }

    private static FreshnessStatus DetermineFreshness(ProviderUsage usage, long now)
    {
        if (usage.Connection is ConnectionStatus.Locked or ConnectionStatus.Disconnected or ConnectionStatus.Error)
            return FreshnessStatus.Unavailable;

        long? newest = Max(usage.LastEventAtMs, usage.DataCapturedAtMs);
        if (!newest.HasValue) return FreshnessStatus.Unavailable;
        long threshold = Math.Max(90_000, usage.PollSeconds * 3_000L);
        if (now - newest.Value > threshold) return FreshnessStatus.Stale;
        if (usage.LastEventAtMs.HasValue && now - usage.LastEventAtMs.Value <= 60_000)
            return FreshnessStatus.Live;
        return FreshnessStatus.Recent;
    }

    private static long? Max(long? a, long? b) =>
        a.HasValue || b.HasValue ? Math.Max(a ?? 0, b ?? 0) : null;

    private static FreshnessStatus AgeFreshness(long now, long capturedAt, long threshold)
    {
        if (capturedAt <= 0) return FreshnessStatus.Unavailable;
        return now - capturedAt > threshold ? FreshnessStatus.Stale : FreshnessStatus.Recent;
    }

    public void ApplyQuota(QuotaSnapshot quota)
    {
        lock (_sync) _quota = quota;
        Changed?.Invoke();
    }

    public void ApplyBalance(BalanceSnapshot balance)
    {
        lock (_sync) _balances[balance.Provider] = balance;
        Changed?.Invoke();
    }

    public void ApplyMetrics(WorkspaceMetrics metrics)
    {
        lock (_sync) _metrics[metrics.Provider] = metrics;
        Changed?.Invoke();
    }

    public void SetConnection(ProviderKind provider, ConnectionStatus status)
    {
        lock (_sync) _connections[provider] = status;
        Changed?.Invoke();
    }

    public ConnectionStatus GetConnection(ProviderKind provider)
    {
        lock (_sync) return _connections.TryGetValue(provider, out var c) ? c : ConnectionStatus.Unknown;
    }

    public void SetVaultLocked(bool locked)
    {
        lock (_sync)
        {
            _vaultLocked = locked;
            if (locked)
                foreach (var kind in ProviderKindExtensions.All) _connections[kind] = ConnectionStatus.Locked;
        }
        if (!locked) Refresh(); else Changed?.Invoke();
    }

    public void SetGateway(bool running, int port, long requests)
    {
        lock (_sync)
        {
            _gatewayRunning = running;
            _gatewayPort = port;
            _gatewayRequests = requests;
        }
        Changed?.Invoke();
    }

    public void IncrementGatewayRequests()
    {
        lock (_sync) _gatewayRequests++;
        Changed?.Invoke();
    }

    public void SetDemoSnapshot(UsageSnapshot? snapshot)
    {
        lock (_sync)
        {
            _demoMode = snapshot != null;
            if (snapshot != null) _snapshot = snapshot;
        }
        if (snapshot == null) Refresh(); else Changed?.Invoke();
    }

    public bool IsDemo
    {
        get { lock (_sync) return _demoMode; }
    }

    public List<ProviderHealth> GetHealth()
    {
        var accounts = _db.GetAccounts();
        var result = new List<ProviderHealth>();
        foreach (var kind in ProviderKindExtensions.All)
        {
            var pcfg = _config.Provider(kind);
            var account = accounts.FirstOrDefault(a => a.Provider == kind);
            var lastSync = account == null ? null : _db.GetLastSync(account.Id);
            var latest = account == null ? null : _db.GetLatestSnapshot(account.Id,
                kind == ProviderKind.OpenCodeGo ? "quota" :
                kind == ProviderKind.OpenRouter ? "balance" : "workspace_metrics");
            result.Add(new ProviderHealth
            {
                Provider = kind,
                DisplayName = string.IsNullOrWhiteSpace(pcfg.DisplayName) ? kind.ToDisplay() : pcfg.DisplayName,
                Status = _connections.TryGetValue(kind, out var c)
                    ? c
                    : account?.ConnectionStatus ?? ConnectionStatus.Unknown,
                LastSyncAtMs = lastSync?.FinishedAtMs ?? lastSync?.StartedAtMs,
                LastError = lastSync?.ErrorMessageSanitized,
                LatestDataAtMs = latest?.CapturedAtMs,
                Source = kind switch
                {
                    ProviderKind.OpenCodeGo => "Provider API + local capture",
                    ProviderKind.OpenRouter => "Provider API + local capture",
                    _ => "Workspace metrics (30d gauge) + local capture",
                },
                PollSeconds = pcfg.PollSeconds,
                Enabled = pcfg.Enabled,
            });
        }
        return result;
    }

    private UsageSnapshot BuildEmpty()
    {
        var providers = new List<ProviderUsage>();
        foreach (var kind in ProviderKindExtensions.All)
        {
            var pcfg = _config.Provider(kind);
            if (!pcfg.Enabled) continue;
            providers.Add(new ProviderUsage
            {
                Provider = kind,
                AccountId = pcfg.AccountId,
                DisplayName = pcfg.DisplayName,
                PollSeconds = pcfg.PollSeconds,
                Connection = ConnectionStatus.Unknown,
                Freshness = FreshnessStatus.Unavailable,
            });
        }
        return new UsageSnapshot
        {
            GeneratedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Window = StatsWindowExtensions.Parse(_config.Overlay.StatsWindow),
            Providers = providers,
            VaultLocked = _vaultLocked,
            SessionStartMs = _sessionStartMs,
        };
    }
}

public static class DemoData
{
    public static UsageSnapshot CreateSnapshot()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var last = new UsageEvent
        {
            Provider = ProviderKind.OpenRouter,
            ActualModel = "z-ai/glm-4.6",
            RequestedModel = "z-ai/glm-4.6",
            Status = RequestStatus.Success,
            InputTotalTokensNormalized = 12_300,
            PromptTokensReported = 12_300,
            CachedReadTokens = 10_947,
            CacheEligibleTokens = 12_300,
            CacheHitRate = 89,
            OutputTokens = 420,
            CostUsd = 0.0042,
            CostBasis = CostBasis.Exact,
            CompletedAtMs = now - 12_000,
            LocallyObservedAtMs = now - 12_000,
            CaptureSource = CaptureSource.LocalGateway,
            CacheHitRateBasis = "demo",
        };
        var snapshot = new UsageSnapshot
        {
            GeneratedAtMs = now,
            Window = StatsWindow.Today,
            WindowStartMs = now - 3_600_000,
            WindowEndMs = now,
            Demo = true,
            Providers = new List<ProviderUsage>
            {
                new()
                {
                    Provider = ProviderKind.OpenRouter, DisplayName = "OpenRouter", Requests = 128,
                    InputTokens = 45_200, OutputTokens = 1_100, CachedReadTokens = 37_064,
                    CacheHitRate = 82, CostExact = 0.42, LastRequestAtMs = now - 12_000,
                    LastSuccessAtMs = now - 12_000, Freshness = FreshnessStatus.Live,
                    Connection = ConnectionStatus.Connected, PollSeconds = 60, IsDemo = true,
                },
                new()
                {
                    Provider = ProviderKind.OpenCodeGo, DisplayName = "OpenCode Go", Requests = 64,
                    InputTokens = 30_100, OutputTokens = 800, CachedReadTokens = 27_391,
                    CacheHitRate = 91, CostExact = 0, AllowanceCost = 0.31,
                    LastRequestAtMs = now - 185_000, LastSuccessAtMs = now - 185_000,
                    Freshness = FreshnessStatus.Live, Connection = ConnectionStatus.Connected,
                    PollSeconds = 20, IsDemo = true,
                },
                new()
                {
                    Provider = ProviderKind.OrcaRouter, DisplayName = "OrcaRouter", Requests = 210,
                    InputTokens = 88_000, OutputTokens = 2_400, CachedReadTokens = null,
                    CacheHitRate = null, CostExact = 3.10, LastRequestAtMs = now - 41_000,
                    Freshness = FreshnessStatus.Recent, Connection = ConnectionStatus.Connected,
                    IsRolling30Day = true, PollSeconds = 15, IsDemo = true,
                    DataCapturedAtMs = now - 8_000,
                },
            },
            LastEvent = last,
            GoQuota = new QuotaSnapshot
            {
                RollingPercent = 34, WeeklyPercent = 12, MonthlyPercent = 8,
                Status = "ok", ResetsAtMs = now + 80 * 60_000, CapturedAtMs = now - 5_000,
            },
            Balances = new List<BalanceInfo>
            {
                new()
                {
                    Provider = ProviderKind.OpenRouter, Label = "OR", AmountUsd = 18.20,
                    CapturedAtMs = now - 40_000, Freshness = FreshnessStatus.Recent,
                },
            },
            GatewayRunning = true,
            GatewayPort = 8787,
            GatewayRequests = 402,
            SessionStartMs = now - 7_200_000,
            Coverage = new UsageCoverage
            {
                Source = "activity",
                IsPartial = false,
                NeedsManagementKey = false,
                CoveredFromUtcMs = now - 30L * 24 * 3600 * 1000,
                CoveredToUtcMs = now,
                AnalyticsRequests = 128,
                LastImportSuccessAtMs = now - 600_000,
            },
        };
        foreach (var provider in snapshot.Providers) provider.Coverage = snapshot.Coverage;
        return snapshot;
    }
}
