using System.Net;
using System.Net.Sockets;
using System.Text;
using AiUsage.Core;
using AiUsage.Providers;
using Xunit;

namespace AiUsage.Tests;

/// <summary>
/// Data-layer guarantees: an unreadable provider is never rendered as a real zero,
/// /activity is authoritative per UTC day+model without double counting, and every
/// aggregate is token-weighted / unrounded.
/// </summary>
public class DataCoverageTests
{
    private static readonly TimeZoneInfo Gmt7 = TimeZoneInfo.CreateCustomTimeZone(
        "Test/GMT+7", TimeSpan.FromHours(7), "GMT+7", "GMT+7");

    private static long Utc(int year, int month, int day) =>
        new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    // ── (a) no management key / 401 / 403 ───────────────────────────

    [Fact]
    public async Task ActivityImport_WithoutManagementKey_ReportsCoverageAndKeepsData()
    {
        string path = TempDbPath();
        try
        {
            var db = new Db(path);
            db.Initialize();
            var account = db.EnsureAccount(ProviderKind.OpenRouter, "OpenRouter",
                "provider.openrouter.api_key");

            // Traffic the gateway already captured must survive a failed import.
            var gateway = new UsageEvent
            {
                ProviderAccountId = account.Id,
                Provider = ProviderKind.OpenRouter,
                ProviderRequestId = "gen-local-1",
                LocalCorrelationId = "gen-local-1",
                ActualModel = "openai/gpt-4o",
                Status = RequestStatus.Success,
                CompletedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                LocallyObservedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                PromptTokensReported = 100,
                InputTotalTokensNormalized = 100,
                OutputTokens = 10,
                CostUsd = 0.001,
                CostBasis = CostBasis.Exact,
            };
            db.InsertEvent(gateway);

            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var adapter = new OpenRouterAdapter(new ProviderSettings
            {
                BaseUrl = "https://openrouter.invalid/api/v1",
            }, () => "test-key", managementKey: null);

            var result = await adapter.ReconcileHistoryAsync(
                new TimeRange(now - 30L * 24 * 3600 * 1000, now), CancellationToken.None);

            Assert.NotNull(result);
            Assert.Equal("skipped", result!.Status);
            Assert.True(result.NeedsManagementKey);
            Assert.False(string.IsNullOrWhiteSpace(result.Reason));
            Assert.Contains("Management key", result.Reason);
            Assert.Empty(result.Events);

            // Nothing wiped, no duplicate invented.
            Assert.Equal(1, db.GetEventCount());
            Assert.Equal(1L, db.AggregateByProvider(now - 86_400_000L, now).Single().Requests);
        }
        finally
        {
            CleanupDb(path);
        }
    }

    [Fact]
    public async Task ActivityImport_WhenKeyIsNotManagementKey_ReturnsReasonNotException()
    {
        using var server = new JsonServer((path, _) => path.Split('?')[0] switch
        {
            "/api/v1/activity" => (403,
                """{"error":{"code":403,"message":"Only management keys can fetch activity for an account"}}"""),
            _ => (404, """{"error":"not found"}"""),
        });

        var adapter = new OpenRouterAdapter(new ProviderSettings
        {
            BaseUrl = "http://127.0.0.1:" + server.Port + "/api/v1",
        }, () => "inference-key", () => "not-a-management-key");

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var result = await adapter.ReconcileHistoryAsync(
            new TimeRange(now - 30L * 24 * 3600 * 1000, now), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal("error", result!.Status);
        Assert.True(result.NeedsManagementKey);
        Assert.Contains("403", result.Reason);
    }

    [Fact]
    public async Task Balance_FallsBackToInferenceKeyBeforeKeyLimit_AndMatchesCredits()
    {
        var seen = new List<string>();
        using var server = new JsonServer((path, auth) =>
        {
            string route = path.Split('?')[0];
            lock (seen) seen.Add(auth + " " + route);
            bool management = auth == "Bearer mgmt-key";
            return route switch
            {
                "/api/v1/credits" when management => (403,
                    """{"error":{"code":403,"message":"Only management keys can perform this operation"}}"""),
                "/api/v1/credits" => (200, """{"data":{"total_credits":11,"total_usage":7.709480854}}"""),
                "/api/v1/key" => (200, """{"data":{"limit":5.0,"usage":0.58,"limit_remaining":4.42}}"""),
                _ => (404, """{"error":"not found"}"""),
            };
        });

        var adapter = new OpenRouterAdapter(new ProviderSettings
        {
            BaseUrl = "http://127.0.0.1:" + server.Port + "/api/v1",
        }, () => "inference-key", () => "mgmt-key");

        var balance = await adapter.FetchBalanceAsync(CancellationToken.None);

        Assert.NotNull(balance);
        Assert.Equal("credits", balance!.Source);                 // not the $4.42 /key limit
        Assert.Equal(3.290519146, balance.AmountUsd!.Value, 12);   // 11 - 7.709480854
        Assert.Equal("$3.29", Fmt.Money(balance.AmountUsd));
        lock (seen)
        {
            Assert.Contains("Bearer mgmt-key /api/v1/credits", seen);
            Assert.Contains("Bearer inference-key /api/v1/credits", seen);
        }
    }

    [Fact]
    public async Task Balance_CreditsServerError_DoesNotSilentlyFallBackToKeyLimit()
    {
        var seen = new List<string>();
        using var server = new JsonServer((path, auth) =>
        {
            string route = path.Split('?')[0];
            lock (seen) seen.Add(route);
            return route switch
            {
                "/api/v1/credits" => (500, """{"error":{"message":"upstream boom"}}"""),
                "/api/v1/key" => (200, """{"data":{"limit":5.0,"limit_remaining":4.42}}"""),
                _ => (404, """{"error":"not found"}"""),
            };
        });

        var adapter = new OpenRouterAdapter(new ProviderSettings
        {
            BaseUrl = "http://127.0.0.1:" + server.Port + "/api/v1",
        }, () => "inference-key");

        await Assert.ThrowsAsync<ProviderApiException>(() =>
            adapter.FetchBalanceAsync(CancellationToken.None));
        lock (seen)
        {
            Assert.DoesNotContain("/api/v1/key", seen);
        }
    }

    // ── (b) gateway + activity overlap ──────────────────────────────

    [Fact]
    public void ActivityRow_SupersedesGatewayRows_AndCountsDirectUsageOnce()
    {
        string path = TempDbPath();
        try
        {
            var db = new Db(path);
            db.Initialize();
            var account = db.EnsureAccount(ProviderKind.OpenRouter, "OpenRouter",
                "provider.openrouter.api_key");
            long day = Utc(2026, 3, 10);

            // Gateway captured two of the day's requests; 3 more were direct (non-gateway).
            db.InsertEvent(GatewayEvent(account.Id, "gen-a", day + 3_600_000L, 0.01, 100, 50));
            db.InsertEvent(GatewayEvent(account.Id, "gen-b", day + 7_200_000L, 0.01, 100, 50));

            // /activity says 5 requests for that day+model, all traffic included.
            var activity = ActivityEvent(account.Id, "2026-03-10", "openai/gpt-4o", day + 86_399_999L,
                requests: 5, prompt: 1000, cached: 800, output: 100, cost: 0.05);
            Assert.Equal(InsertEventResult.Inserted, db.InsertEvent(activity));

            var aggregate = db.AggregateByProvider(day, day + 86_400_000L).Single();
            Assert.Equal(5L, aggregate.Requests);          // not 7 (double) and not 3 (dropped)
            Assert.Equal(1000L, aggregate.InputTokens);    // activity tokens only
            Assert.Equal(800L, aggregate.CachedReadTokens);
            Assert.Equal(0.05, aggregate.CostExact, 9);    // gateway 0.02 is not added on top

            // Rows are kept on disk for auditing, hidden from default queries.
            Assert.Equal(3, db.GetEventCount());
            var page = db.QueryEvents(new EventFilter { Limit = 50 });
            Assert.Equal(1L, page.TotalCount);
            Assert.Equal(5L, page.TotalRequests);   // SUM(request_count), not row count
            Assert.Equal(3L, db.QueryEvents(new EventFilter { Limit = 50, IncludeSuperseded = true }).TotalCount);

            // Trend + model breakdown use SUM(request_count) and honour the supersede flag.
            Assert.Equal(5L, db.GetTrend(day, day + 86_400_000L).Sum(p => p.Requests));
            Assert.Equal(5L, db.GetModelBreakdown(day, day + 86_400_000L).Single().Requests);

            // Re-import is idempotent (upsert by provider_request_id activity:<date>:<model>).
            var reimport = ActivityEvent(account.Id, "2026-03-10", "openai/gpt-4o", day + 86_399_999L,
                requests: 7, prompt: 1200, cached: 900, output: 140, cost: 0.07);
            Assert.Equal(InsertEventResult.Updated, db.InsertEvent(reimport));
            Assert.Equal(3, db.GetEventCount());
            var updated = db.AggregateByProvider(day, day + 86_400_000L).Single();
            Assert.Equal(7L, updated.Requests);
            Assert.Equal(1200L, updated.InputTokens);
            Assert.Equal(0.07, updated.CostExact, 9);

            // A later gateway request for the same day/model is new traffic, not counted twice.
            db.InsertEvent(GatewayEvent(account.Id, "gen-c", day + 20_000_000L, 0.02, 300, 100));
            Assert.Equal(8L, db.AggregateByProvider(day, day + 86_400_000L).Single().Requests);
        }
        finally
        {
            CleanupDb(path);
        }
    }

    // ── (c) token-weighted cache hit rate ───────────────────────────

    [Fact]
    public void CacheHitRate_IsTokenWeighted_NotAnAverageOfRowRates()
    {
        string path = TempDbPath();
        try
        {
            var db = new Db(path);
            db.Initialize();
            var account = db.EnsureAccount(ProviderKind.OpenRouter, "OpenRouter",
                "provider.openrouter.api_key");
            long day = Utc(2026, 3, 10);

            // 90% of 1000 tokens, then 10% of 100 tokens: 910/1100 = 82.7%, not 50%.
            db.InsertEvent(ActivityEvent(account.Id, "2026-03-10", "openai/gpt-4o",
                day + 86_399_999L, 5, prompt: 1000, cached: 900, output: 10, cost: 0.02));
            db.InsertEvent(ActivityEvent(account.Id, "2026-03-10", "z-ai/glm-4.6",
                day + 86_399_999L, 1, prompt: 100, cached: 10, output: 2, cost: 0.001));

            var row = db.AggregateByProvider(day, day + 86_400_000L).Single();
            Assert.Equal(910L, row.CachedReadForRate);
            Assert.Equal(1100L, row.CacheEligibleForRate);
            Assert.Equal(82.727272, row.TokenCacheHitRate!.Value, 5);

            var totals = db.GetTotals(day, day + 86_400_000L);
            Assert.Equal(82.727272, totals.CacheHitRate!.Value, 5);
        }
        finally
        {
            CleanupDb(path);
        }
    }

    // ── (d) cost precision + blended $/1M ───────────────────────────

    [Fact]
    public void CostAndBlendedPerMillion_KeepFullPrecision()
    {
        string path = TempDbPath();
        try
        {
            var db = new Db(path);
            db.Initialize();
            var account = db.EnsureAccount(ProviderKind.OpenRouter, "OpenRouter",
                "provider.openrouter.api_key");
            long day = Utc(2026, 3, 10);

            db.InsertEvent(ActivityEvent(account.Id, "2026-03-10", "openai/gpt-4o",
                day + 86_399_999L, 5, prompt: 700_000, cached: 0, output: 300_000, cost: 1.2345678901));
            db.InsertEvent(ActivityEvent(account.Id, "2026-03-10", "z-ai/glm-4.6",
                day + 86_399_999L, 1, prompt: 200_000, cached: 0, output: 800_000, cost: 0.0000098765));

            var totals = db.GetTotals(day, day + 86_400_000L);
            double expectedCost = 1.2345678901 + 0.0000098765;
            Assert.Equal(expectedCost, totals.CostExact, 12);
            Assert.NotEqual(Math.Round(totals.CostExact, 2), totals.CostExact);
            Assert.Equal(2_000_000L, totals.TotalTokens);

            // 1.2345777666 / 2M tokens * 1e6 = $0.6172888833 per 1M tokens.
            Assert.Equal(0.6172888833, totals.BlendedCostPerMillionTokens!.Value, 8);

            var usage = new ProviderUsage
            {
                InputTokens = totals.InputTokens,
                OutputTokens = totals.OutputTokens,
                CostExact = totals.CostExact,
            };
            Assert.Equal(totals.BlendedCostPerMillionTokens!.Value,
                usage.BlendedCostPerMillionTokens!.Value, 10);
            Assert.Equal("$0.6173", Fmt.PerMillion(totals.CostExact, totals.TotalTokens));
        }
        finally
        {
            CleanupDb(path);
        }
    }

    // ── (e) GMT+7 window edges ──────────────────────────────────────

    [Fact]
    public void TodayWindow_OverGmt7_IncludesTheUtcDayHoldingLocalMidnight()
    {
        // 2026-03-11 01:30 in GMT+7 == 2026-03-10 18:30 UTC.
        long now = new DateTimeOffset(2026, 3, 10, 18, 30, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var range = StatsWindowRange.Today(now, Gmt7);

        Assert.Equal(Utc(2026, 3, 10), range.FromMs);   // not 17:00 UTC, and not an empty window
        Assert.Equal(now, range.ToMs);

        string path = TempDbPath();
        try
        {
            var db = new Db(path);
            db.Initialize();
            var account = db.EnsureAccount(ProviderKind.OpenRouter, "OpenRouter",
                "provider.openrouter.api_key");

            // The import ran right after GMT+7 midnight, so /activity's newest row is for
            // UTC 2026-03-10 and is anchored at "now" (the UTC day is still in progress).
            db.InsertEvent(ActivityEvent(account.Id, "2026-03-10", "openai/gpt-4o", now,
                requests: 42, prompt: 10_000, cached: 5_000, output: 1_000, cost: 0.11));

            var totals = db.GetTotals(range.FromMs, range.ToMs);
            Assert.Equal(42L, totals.Requests);
            Assert.Equal(0.11, totals.CostExact, 9);
        }
        finally
        {
            CleanupDb(path);
        }
    }

    [Fact]
    public void TodayWindow_Gmt7EveningImport_IsVisibleInToday()
    {
        // 2026-03-10 20:00 in GMT+7 == 2026-03-10 13:00 UTC (a GMT+7 evening).
        long now = new DateTimeOffset(2026, 3, 10, 13, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var range = StatsWindowRange.Today(now, Gmt7);

        // Local date 2026-03-10 starts 2026-03-09 17:00 UTC; the window starts at UTC midnight
        // of that day so the /activity row for UTC 2026-03-09 (local morning) is included.
        Assert.Equal(Utc(2026, 3, 9), range.FromMs);

        string path = TempDbPath();
        try
        {
            var db = new Db(path);
            db.Initialize();
            var account = db.EnsureAccount(ProviderKind.OpenRouter, "OpenRouter",
                "provider.openrouter.api_key");
            db.InsertEvent(ActivityEvent(account.Id, "2026-03-09", "openai/gpt-4o", Utc(2026, 3, 9) + 86_399_999L,
                requests: 9, prompt: 900, cached: 90, output: 90, cost: 0.02));

            Assert.Equal(9L, db.GetTotals(range.FromMs, range.ToMs).Requests);
        }
        finally
        {
            CleanupDb(path);
        }
    }

    [Fact]
    public void LastUtcDays_AreDayAligned()
    {
        long now = new DateTimeOffset(2026, 3, 10, 18, 30, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var range = StatsWindowRange.LastUtcDays(7, now);
        Assert.Equal(Utc(2026, 3, 4), range.FromMs);    // 7 UTC buckets including today
        Assert.Equal(now, range.ToMs);

        var previous = StatsWindowRange.Previous(range);
        Assert.Equal(range.FromMs - (range.ToMs - range.FromMs), previous.FromMs);
        Assert.True(previous.ToMs < range.FromMs);
    }

    [Fact]
    public void NoPriorData_OnlyWhenThePreviousWindowHasNoRows()
    {
        string path = TempDbPath();
        try
        {
            var db = new Db(path);
            db.Initialize();
            var account = db.EnsureAccount(ProviderKind.OpenRouter, "OpenRouter",
                "provider.openrouter.api_key");
            long day = Utc(2026, 3, 10);
            var current = new TimeRange(day, day + 86_400_000L);

            db.InsertEvent(ActivityEvent(account.Id, "2026-03-10", "openai/gpt-4o", day + 1_000,
                5, prompt: 100, cached: 10, output: 10, cost: 0.01));

            var (previous, hasPrior) = StatsComparison.PreviousWindow(db, ProviderKind.OpenRouter, current);
            Assert.False(hasPrior);
            Assert.Equal(day - 86_400_000L, previous.FromMs);
            Assert.Null(StatsComparison.PercentChange(5, 0, hasPrior));

            // Add a row inside the previous window: the delta becomes meaningful.
            db.InsertEvent(ActivityEvent(account.Id, "2026-03-09", "openai/gpt-4o",
                day - 86_400_000L + 1_000, 4, prompt: 100, cached: 10, output: 10, cost: 0.01));
            (previous, hasPrior) = StatsComparison.PreviousWindow(db, ProviderKind.OpenRouter, current);
            Assert.True(hasPrior);
            Assert.Equal(25d, StatsComparison.PercentChange(5, 4, hasPrior)!.Value, 6);
        }
        finally
        {
            CleanupDb(path);
        }
    }

    // ── (f) /key stats parsing ──────────────────────────────────────

    [Fact]
    public void ParseKeyUsage_ReadsPerKeySpendLimitAndFreeRequests()
    {
        const string json = """
        {
          "data": {
            "label": "khang_heavy",
            "usage": 0.9,
            "usage_daily": 0.245180016,
            "usage_weekly": 0.9,
            "usage_monthly": 1.753021931,
            "byok_usage": 0.1,
            "byok_usage_daily": 0.01,
            "byok_usage_weekly": 0.05,
            "byok_usage_monthly": 0.1,
            "limit": 10.0,
            "limit_reset": "monthly",
            "limit_remaining": 9.1,
            "is_free_tier": false,
            "is_management_key": false,
            "is_provisioning_key": false,
            "expires_at": 1790000000,
            "free_model_daily_requests": { "used": 3, "limit": 50, "remaining": 47 }
          }
        }
        """;

        var key = OpenRouterAdapter.ParseKeyUsage(json, "sk-or-v1-abcdefgh1234");

        Assert.NotNull(key);
        Assert.Equal("khang_heavy", key!.Label);
        Assert.Equal("1234", key.Last4);
        Assert.False(key.IsManagementKey);
        Assert.False(key.IsProvisioningKey);
        Assert.False(key.IsFreeTier);
        Assert.Equal(0.245180016, key.UsageDailyUsd!.Value, 12);
        Assert.Equal(1.753021931, key.UsageMonthlyUsd!.Value, 12);
        Assert.Equal(0.9, key.UsageUsd!.Value, 9);
        Assert.Equal(0.1, key.ByokUsageMonthlyUsd!.Value, 9);
        Assert.Equal(10.0, key.LimitUsd!.Value, 9);
        Assert.Equal(9.1, key.LimitRemainingUsd!.Value, 9);
        Assert.Equal("monthly", key.LimitReset);
        Assert.Equal(3L, key.FreeModelRequestsUsed);
        Assert.Equal(50L, key.FreeModelRequestsLimit);
        Assert.Equal(47L, key.FreeModelRequestsRemaining);
        Assert.Equal(1_790_000_000_000L, key.ExpiresAtMs);
    }

    [Fact]
    public void BalanceSnapshot_PersistsKeyStatsInTheBalancePayload()
    {
        string path = TempDbPath();
        try
        {
            var db = new Db(path);
            db.Initialize();
            var account = db.EnsureAccount(ProviderKind.OpenRouter, "OpenRouter",
                "provider.openrouter.api_key");

            var balance = new BalanceSnapshot
            {
                Provider = ProviderKind.OpenRouter,
                AmountUsd = 11 - 7.709480854,
                Source = "credits",
                CreditsTotalUsd = 11,
                CreditsUsageUsd = 7.709480854,
                CapturedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Key = new KeyUsageSnapshot
                {
                    Label = "khang_heavy",
                    Last4 = "0b4f",
                    IsManagementKey = false,
                    UsageMonthlyUsd = 1.753021931,
                },
            };

            Assert.True(db.SaveSnapshotIfChanged(account.Id, ProviderKind.OpenRouter, "balance",
                balance.CapturedAtMs, null, JsonUtil.Serialize(balance), FreshnessStatus.Recent));

            var stored = db.GetLatestSnapshot(account.Id, "balance");
            Assert.NotNull(stored);
            var roundTrip = JsonUtil.Deserialize<BalanceSnapshot>(stored!.PayloadJson);
            Assert.NotNull(roundTrip);
            Assert.Equal(3.290519146, roundTrip!.AmountUsd!.Value, 12);
            Assert.Equal("credits", roundTrip.Source);
            Assert.Equal(11.0, roundTrip.CreditsTotalUsd!.Value, 9);
            Assert.Equal("khang_heavy", roundTrip.Key!.Label);
            Assert.Equal("0b4f", roundTrip.Key.Last4);
            Assert.False(roundTrip.Key.IsManagementKey);
            Assert.Equal(1.753021931, roundTrip.Key.UsageMonthlyUsd!.Value, 12);
        }
        finally
        {
            CleanupDb(path);
        }
    }

    // ── (h) snapshot coverage state ─────────────────────────────────

    [Fact]
    public void Snapshot_WithoutManagementKey_FlagsPartialCoverageAndReason()
    {
        string path = TempDbPath();
        try
        {
            var db = new Db(path);
            db.Initialize();
            var account = db.EnsureAccount(ProviderKind.OpenRouter, "OpenRouter",
                "provider.openrouter.api_key");
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            db.InsertEvent(GatewayEvent(account.Id, "gen-1", now - 60_000, 0.001, 100, 10));

            var config = new AppSettings();
            config.EnsureDefaults();
            config.Provider(ProviderKind.OpenRouter).Enabled = true;
            config.Overlay.StatsWindow = "today";

            var state = new UsageState(db, config, _ => false);
            state.Refresh();
            var snapshot = state.Current;

            var usage = snapshot.For(ProviderKind.OpenRouter);
            Assert.NotNull(usage);
            Assert.True(usage!.Coverage.IsPartial);
            Assert.True(usage.Coverage.NeedsManagementKey);
            Assert.Equal("gateway", usage.Coverage.Source);
            Assert.Equal(1L, usage.Coverage.GatewayRequests);
            Assert.NotNull(usage.Coverage.CoveredFromUtcMs);
            Assert.Contains("Management key", usage.Coverage.Reason);

            Assert.True(snapshot.Coverage.NeedsManagementKey);
            Assert.True(snapshot.Coverage.IsPartial);
            Assert.Contains("Management key", snapshot.Coverage.Reason);

            // With a management key present the reason changes: history is importable,
            // it just has not been imported yet.
            var withKey = new UsageState(db, config, _ => true);
            withKey.Refresh();
            var covered = withKey.Current.For(ProviderKind.OpenRouter)!;
            Assert.False(covered.Coverage.NeedsManagementKey);
            Assert.True(covered.Coverage.IsPartial);
            Assert.Contains("import /activity", covered.Coverage.Reason);
        }
        finally
        {
            CleanupDb(path);
        }
    }

    [Fact]
    public void Snapshot_WithoutAnyRowsButWithKeyStats_UsesKeySource()
    {
        string path = TempDbPath();
        try
        {
            var db = new Db(path);
            db.Initialize();
            db.EnsureAccount(ProviderKind.OpenRouter, "OpenRouter", "provider.openrouter.api_key");

            var config = new AppSettings();
            config.EnsureDefaults();
            config.Provider(ProviderKind.OpenRouter).Enabled = true;
            config.Overlay.StatsWindow = "today";

            var state = new UsageState(db, config, _ => false);
            state.ApplyBalance(new BalanceSnapshot
            {
                Provider = ProviderKind.OpenRouter,
                AmountUsd = 3.290519146,
                Source = "credits",
                CreditsTotalUsd = 11,
                CreditsUsageUsd = 7.709480854,
                CapturedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Key = new KeyUsageSnapshot
                {
                    Label = "khang_free_1",
                    Last4 = "0b4f",
                    IsManagementKey = false,
                    UsageDailyUsd = 0.245180016,
                },
            });
            state.Refresh();

            var snapshot = state.Current;
            Assert.Equal("key", snapshot.Coverage.Source);
            Assert.True(snapshot.Coverage.NeedsManagementKey);
            Assert.Contains("theo key", snapshot.Coverage.Reason);
            Assert.NotNull(snapshot.OpenRouterKey);
            Assert.Equal("khang_free_1", snapshot.OpenRouterKey!.Label);
            Assert.Equal("0b4f", snapshot.OpenRouterKey.Last4);
            Assert.False(snapshot.OpenRouterKey.IsManagementKey);
            Assert.Equal(0.245180016, snapshot.OpenRouterKey.UsageDailyUsd!.Value, 12);
            Assert.Equal("key", snapshot.OpenRouterKey.Scope);

            var balance = snapshot.Balances.Single(b => b.Provider == ProviderKind.OpenRouter);
            Assert.Equal("credits", balance.Source);
            Assert.Equal(3.290519146, balance.AmountUsd!.Value, 12);
            Assert.Equal(11.0, balance.CreditsTotalUsd!.Value, 9);
        }
        finally
        {
            CleanupDb(path);
        }
    }

    [Fact]
    public void CoverageState_PersistsAcrossRestart_AndLastImportTimeIsExposed()
    {
        string path = TempDbPath();
        try
        {
            var db = new Db(path);
            db.Initialize();
            var account = db.EnsureAccount(ProviderKind.OpenRouter, "OpenRouter",
                "provider.openrouter.api_key");

            var failed = new DataCoverageRow
            {
                ProviderAccountId = account.Id,
                Provider = ProviderKind.OpenRouter,
                Scope = "history",
                Source = "none",
                IsPartial = true,
                NeedsManagementKey = true,
                Reason = "Chưa có Management key: /activity chỉ đọc được bằng management key.",
                LastAttemptAtMs = 1_700_000_000_000,
            };
            db.SaveCoverage(failed);

            var stored = db.GetCoverage(account.Id);
            Assert.NotNull(stored);
            Assert.True(stored!.NeedsManagementKey);
            Assert.Equal(1_700_000_000_000, stored.LastAttemptAtMs);

            // A successful import later must be able to replace the failure state.
            stored.Source = "activity";
            stored.IsPartial = false;
            stored.NeedsManagementKey = false;
            stored.Reason = null;
            stored.CoveredFromUtcMs = Utc(2026, 2, 10);
            stored.CoveredToUtcMs = Utc(2026, 3, 10);
            stored.LastSuccessAtMs = 1_700_000_100_000;
            db.SaveCoverage(stored);

            var updated = db.GetCoverage(account.Id)!;
            Assert.Equal("activity", updated.Source);
            Assert.False(updated.IsPartial);
            Assert.Null(updated.Reason);
            Assert.Equal(Utc(2026, 2, 10), updated.CoveredFromUtcMs);
        }
        finally
        {
            CleanupDb(path);
        }
    }

    // ── helpers ─────────────────────────────────────────────────────

    private static UsageEvent GatewayEvent(string accountId, string requestId, long completedAtMs,
        double cost, long prompt, long completion)
    {
        return new UsageEvent
        {
            ProviderAccountId = accountId,
            Provider = ProviderKind.OpenRouter,
            ProviderRequestId = requestId,
            LocalCorrelationId = requestId,
            ActualModel = "openai/gpt-4o",
            RequestedModel = "openai/gpt-4o",
            Status = RequestStatus.Success,
            CompletedAtMs = completedAtMs,
            LocallyObservedAtMs = completedAtMs,
            PromptTokensReported = prompt,
            InputTotalTokensNormalized = prompt,
            OutputTokens = completion,
            CostUsd = cost,
            CostBasis = CostBasis.Exact,
            CaptureSource = CaptureSource.LocalGateway,
        };
    }

    private static UsageEvent ActivityEvent(string accountId, string date, string model,
        long completedAtMs, long requests, long prompt, long cached, long output, double cost)
    {
        string key = "activity:" + date + ":" + model;
        return new UsageEvent
        {
            ProviderAccountId = accountId,
            Provider = ProviderKind.OpenRouter,
            ProviderRequestId = key,
            LocalCorrelationId = "openrouter-activity:" + key,
            ActualModel = model,
            RequestedModel = model,
            Status = RequestStatus.Success,
            CompletedAtMs = completedAtMs,
            LocallyObservedAtMs = completedAtMs,
            RequestCount = requests,
            PromptTokensReported = prompt,
            InputTotalTokensNormalized = prompt,
            InputUncachedTokensNormalized = Math.Max(0, prompt - cached),
            CachedReadTokens = cached,
            CacheEligibleTokens = prompt,
            CacheHitRate = prompt > 0 ? cached * 100d / prompt : null,
            OutputTokens = output,
            TotalTokensReported = prompt + output,
            CostUsd = cost,
            CostBasis = CostBasis.Exact,
            CaptureSource = CaptureSource.Analytics,
        };
    }

    private static string TempDbPath() =>
        Path.Combine(Path.GetTempPath(), "aiusage-cov-" + Guid.NewGuid().ToString("N") + ".db");

    private static void CleanupDb(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (string p in new[] { path, path + "-wal", path + "-shm" })
        {
            try { if (File.Exists(p)) File.Delete(p); } catch { }
        }
    }

    private sealed class JsonServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        public JsonServer(Func<string, string?, (int Status, string Body)> handler)
        {
            Handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }
        private Func<string, string?, (int Status, string Body)> Handler { get; }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch { return; }

                try
                {
                    using (client)
                    using (var stream = client.GetStream())
                    using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true))
                    {
                        string? line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        string[] parts = line.Split(' ');
                        string path = parts.Length > 1 ? parts[1] : "/";
                        string? auth = null;
                        while (true)
                        {
                            string? header = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
                            if (string.IsNullOrEmpty(header)) break;
                            if (header.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                                auth = header["Authorization:".Length..].Trim();
                        }
                        var (status, body) = Handler(path, auth);
                        byte[] payload = Encoding.UTF8.GetBytes(body);
                        string head = "HTTP/1.1 " + status + " X\r\nContent-Type: application/json\r\n" +
                                      "Content-Length: " + payload.Length + "\r\nConnection: close\r\n\r\n";
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
                        await stream.WriteAsync(payload);
                        await stream.FlushAsync();
                    }
                }
                catch { /* keep serving */ }
            }
        }

        public void Dispose()
        {
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            try { _loop.Wait(1000); } catch { }
            _cts.Dispose();
        }
    }
}
