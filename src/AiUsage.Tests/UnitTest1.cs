using System.Net;
using System.Net.Sockets;
using System.Text;
using AiUsage.Core;
using AiUsage.Gateway;
using AiUsage.Providers;
using Xunit;

namespace AiUsage.Tests;

public class UsageParserTests
{
    [Fact]
    public void OpenRouterChatCompletion_NormalizesCacheAndCost()
    {
        const string json = """
        {
          "id": "gen-123",
          "model": "openai/gpt-4o",
          "choices": [{ "index": 0, "message": { "role": "assistant", "content": "ok" } }],
          "usage": {
            "prompt_tokens": 1000,
            "completion_tokens": 50,
            "total_tokens": 1050,
            "prompt_tokens_details": { "cached_tokens": 800 },
            "cost": 0.0123
          }
        }
        """;

        var e = UsageParsers.ParseJson(ProviderKind.OpenRouter, ProtocolKind.ChatCompletions, json);

        Assert.NotNull(e);
        Assert.Equal("gen-123", e!.ProviderRequestId);
        Assert.Equal("openai/gpt-4o", e.ActualModel);
        Assert.Equal(1000L, e.PromptTokensReported);
        Assert.Equal(1000L, e.InputTotalTokensNormalized);
        Assert.Equal(200L, e.InputUncachedTokensNormalized);
        Assert.Equal(800L, e.CachedReadTokens);
        Assert.Equal(80d, e.CacheHitRate!.Value, 6);
        Assert.Equal("cached_tokens/prompt_tokens", e.CacheHitRateBasis);
        Assert.Equal(50L, e.OutputTokens);
        Assert.Equal(0.0123, e.CostUsd);
        Assert.Equal(CostBasis.Exact, e.CostBasis);
    }

    [Fact]
    public void OpenRouterSse_MergesTerminalUsageChunk()
    {
        const string sse = """
        data: {"id":"gen-sse","model":"openai/gpt-4o","choices":[{"delta":{"content":"hel"}}]}

        data: {"id":"gen-sse","model":"openai/gpt-4o","choices":[{"delta":{"content":"lo"}}]}

        data: {"id":"gen-sse","model":"openai/gpt-4o","choices":[],"usage":{"prompt_tokens":20,"completion_tokens":5,"total_tokens":25,"cost":0.0004}}

        data: [DONE]

        """;

        var e = UsageParsers.ParseSse(ProviderKind.OpenRouter, sse, null, "gen-sse", "openai/gpt-4o");

        Assert.NotNull(e);
        Assert.Equal("gen-sse", e!.ProviderRequestId);
        Assert.Equal(20L, e.PromptTokensReported);
        Assert.Equal(5L, e.OutputTokens);
        Assert.Equal(0.0004, e.CostUsd);
    }

    [Fact]
    public void OpenRouterActivity_ParsesDateTimeFromLiveApi()
    {
        // The live endpoint returns "YYYY-MM-DD HH:MM:SS"; the old parser only accepted a
        // bare date and silently dropped every row.
        string date = DateTimeOffset.UtcNow.AddDays(-1).ToString("yyyy-MM-dd") + " 00:00:00";
        string json = $$"""
        {
          "data": [
            {
              "date": "{{date}}",
              "model": "z-ai/glm-4.6",
              "endpoint_id": "ep-live",
              "requests": 1500,
              "prompt_tokens": 241000000,
              "completion_tokens": 5000,
              "reasoning_tokens": 0,
              "cached_tokens": 1000,
              "usage": 1.58,
              "byok_usage_inference": 0
            }
          ]
        }
        """;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var result = OpenRouterAdapter.ParseActivity(json, new TimeRange(now - 30L * 24 * 3600 * 1000, now));

        Assert.NotNull(result);
        var e = Assert.Single(result!.Events);
        Assert.Equal(1500L, e.RequestCount);
        Assert.Equal(241000000L, e.PromptTokensReported);
        Assert.StartsWith("activity:", e.ProviderRequestId);
        Assert.DoesNotContain(" 00:00:00", e.ProviderRequestId);
    }

    [Fact]
    public void OpenRouterActivity_ParsesDailyRollupsAndMetrics()
    {
        string date = DateTimeOffset.UtcNow.AddDays(-2).ToString("yyyy-MM-dd");
        string json = $$"""
        {
          "data": [
            {
              "date": "{{date}}",
              "model": "openai/gpt-4o",
              "endpoint_id": "ep-a",
              "requests": 12,
              "prompt_tokens": 1000,
              "completion_tokens": 100,
              "reasoning_tokens": 10,
              "cached_tokens": 750,
              "usage": 0.034,
              "byok_usage_inference": 0.001
            },
            {
              "date": "{{date}}",
              "model": "z-ai/glm-4.6",
              "endpoint_id": "ep-b",
              "requests": 3,
              "prompt_tokens": 200,
              "completion_tokens": 40,
              "cached_tokens": 0,
              "usage": 0.002
            }
          ]
        }
        """;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var result = OpenRouterAdapter.ParseActivity(json, new TimeRange(now - 30L * 24 * 3600 * 1000, now));

        Assert.NotNull(result);
        Assert.Equal(2, result!.Events.Count);
        var first = result.Events.Single(e => e.ActualModel == "openai/gpt-4o");
        Assert.Equal(12L, first.RequestCount);
        Assert.Equal(1000L, first.PromptTokensReported);
        Assert.Equal(250L, first.InputUncachedTokensNormalized);
        Assert.Equal(75d, first.CacheHitRate!.Value, 6);
        Assert.Equal(0.034, first.CostUsd!.Value, 8);
        Assert.Equal(CostBasis.Exact, first.CostBasis);
        Assert.Equal(CaptureSource.Analytics, first.CaptureSource);
        Assert.Equal("activity:" + date + ":openai/gpt-4o:ep-a", first.ProviderRequestId);

        var metrics = OpenRouterAdapter.ParseActivityMetrics(json);
        Assert.NotNull(metrics);
        Assert.Equal(15d, metrics!.Requests!.Value, 6);
        Assert.Equal(1200d, metrics.InputTokens!.Value, 6);
        Assert.Equal(140d, metrics.OutputTokens!.Value, 6);
        Assert.Equal(750d, metrics.CachedReadTokens!.Value, 6);
        Assert.Equal(0.036, metrics.CostUsd!.Value, 6);
    }

    [Fact]
    public void OpenRouterActivity_IgnoresRowsOutsideRange()
    {
        string old = DateTimeOffset.UtcNow.AddDays(-45).ToString("yyyy-MM-dd");
        string json = $$"""
        {"data":[{"date":"{{old}}","model":"openai/gpt-4o","requests":5,"usage":1.0}]}
        """;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var result = OpenRouterAdapter.ParseActivity(json, new TimeRange(now - 30L * 24 * 3600 * 1000, now));
        Assert.NotNull(result);
        Assert.Empty(result!.Events);
    }
}

public class VaultTests
{
    [Fact]
    public void Vault_RoundTripsSecretsAndRejectsWrongPassphrase()
    {
        string path = Path.Combine(Path.GetTempPath(), "aiusage-vault-" + Guid.NewGuid().ToString("N") + ".vault");
        try
        {
            using var vault = new Vault(path, iterations: 100_000);
            vault.Create("correct horse battery staple");
            vault.SetSecret("provider.openrouter.api_key", "sk-or-secret");
            vault.Lock();

            Assert.False(vault.UnlockWithPassphrase("wrong passphrase"));
            Assert.True(vault.UnlockWithPassphrase("correct horse battery staple"));
            Assert.Equal("sk-or-secret", vault.GetSecret("provider.openrouter.api_key"));
            Assert.Contains("provider.openrouter.api_key", vault.SecretNames);
        }
        finally
        {
            foreach (string p in new[] { path, path + ".bak" })
            {
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
        }
    }
}

public class DbTests
{
    [Fact]
    public void AnalyticsRows_UseRequestCountAndUpsertInsteadOfDuplicating()
    {
        string path = Path.Combine(Path.GetTempPath(), "aiusage-db-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var db = new Db(path);
            db.Initialize();
            var account = db.EnsureAccount(ProviderKind.OpenRouter, "OpenRouter",
                "provider.openrouter.api_key");
            var utc = DateTime.UtcNow;
            long day = new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero)
                .ToUnixTimeMilliseconds();
            long completed = day + 12 * 3600_000L;

            var first = new UsageEvent
            {
                ProviderAccountId = account.Id,
                Provider = ProviderKind.OpenRouter,
                ProviderRequestId = "activity:test:openai/gpt-4o",
                LocalCorrelationId = "openrouter-activity:test",
                ActualModel = "openai/gpt-4o",
                Status = RequestStatus.Success,
                CompletedAtMs = completed,
                LocallyObservedAtMs = completed,
                RequestCount = 5,
                PromptTokensReported = 1000,
                InputTotalTokensNormalized = 1000,
                CachedReadTokens = 800,
                CacheEligibleTokens = 1000,
                CacheHitRate = 80,
                OutputTokens = 100,
                CostUsd = 0.01,
                CostBasis = CostBasis.Exact,
                CaptureSource = CaptureSource.Analytics,
            };
            Assert.Equal(InsertEventResult.Inserted, db.InsertEvent(first));

            var aggregate = db.AggregateByProvider(day, day + 86_400_000L).Single();
            Assert.Equal(5L, aggregate.Requests);
            Assert.Equal(0.01, aggregate.CostExact, 8);
            Assert.Equal(80d, aggregate.TokenCacheHitRate!.Value, 6);

            var trend = db.GetTrend(day, day + 86_400_000L);
            Assert.Equal(5L, trend.Sum(p => p.Requests));

            var second = first.Clone();
            second.RequestCount = 7;
            second.PromptTokensReported = 1200;
            second.InputTotalTokensNormalized = 1200;
            second.CachedReadTokens = 900;
            second.OutputTokens = 120;
            second.CostUsd = 0.02;
            Assert.Equal(InsertEventResult.Updated, db.InsertEvent(second));

            Assert.Equal(1, db.GetEventCount());
            var updated = db.AggregateByProvider(day, day + 86_400_000L).Single();
            Assert.Equal(7L, updated.Requests);
            Assert.Equal(1200L, updated.InputTokens);
            Assert.Equal(0.02, updated.CostExact, 8);

            var pending = new UsageEvent
            {
                ProviderAccountId = account.Id,
                Provider = ProviderKind.OpenRouter,
                ProviderRequestId = "activity:pending",
                LocalCorrelationId = "openrouter-activity:pending",
                Status = RequestStatus.Success,
                CompletedAtMs = completed,
                LocallyObservedAtMs = completed,
                CaptureSource = CaptureSource.Analytics,
                CostBasis = CostBasis.Unavailable,
            };
            db.InsertEvent(pending);
            Assert.Empty(db.GetPendingReconciliation(ProviderKind.OpenRouter));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (string p in new[] { path, path + "-wal", path + "-shm" })
            {
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
        }
    }

    [Fact]
    public void GatewayModelDays_SkipRowsSupersededByActivity()
    {
        string path = Path.Combine(Path.GetTempPath(), "aiusage-db-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            var db = new Db(path);
            db.Initialize();
            var account = db.EnsureAccount(ProviderKind.OpenRouter, "OpenRouter",
                "provider.openrouter.api_key");
            var utc = DateTime.UtcNow;
            long day = new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero)
                .ToUnixTimeMilliseconds();
            long completed = day + 10 * 3600_000L;

            UsageEvent Make(string model, CaptureSource source, long count) => new()
            {
                ProviderAccountId = account.Id,
                Provider = ProviderKind.OpenRouter,
                ProviderRequestId = source + ":" + model,
                LocalCorrelationId = source + ":" + model,
                ActualModel = model,
                Status = RequestStatus.Success,
                CompletedAtMs = completed,
                LocallyObservedAtMs = completed,
                RequestCount = count,
                CaptureSource = source,
            };

            db.InsertEvent(Make("openai/gpt-4o", CaptureSource.LocalGateway, 2));
            db.InsertEvent(Make("z-ai/glm-4.6", CaptureSource.LocalGateway, 1));

            var days = db.GetGatewayModelDays(account.Id, day, day + 86_400_000L);
            Assert.Contains((day, "openai/gpt-4o"), days);
            Assert.Contains((day, "z-ai/glm-4.6"), days);
            Assert.Equal(2, days.Count);

            // Once /activity covers that day+model the gateway rows are superseded, so
            // they are no longer reported as live local captures (the analytics row is).
            db.InsertEvent(Make("openai/gpt-4o", CaptureSource.Analytics, 5));
            days = db.GetGatewayModelDays(account.Id, day, day + 86_400_000L);
            Assert.DoesNotContain((day, "openai/gpt-4o"), days);
            Assert.Contains((day, "z-ai/glm-4.6"), days);
            Assert.Single(days);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (string p in new[] { path, path + "-wal", path + "-shm" })
            {
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
        }
    }

    [Fact]
    public void ConfigDefaults_KeepOpenRouterManagementKey()
    {
        var settings = new AppSettings();
        settings.EnsureDefaults();
        var provider = settings.Provider(ProviderKind.OpenRouter);
        Assert.Equal("provider.openrouter.api_key", provider.VaultKey);
        Assert.Equal("provider.openrouter.management_key", provider.ManagementVaultKey);
        Assert.True(provider.ReconcileHistory);
        Assert.False(provider.Enabled);
    }
}

public class OpenRouterIntegrationTests
{
    [Fact]
    public async Task Adapter_UsesManagementKeyForActivityAndInferenceKeyElsewhere()
    {
        string date = DateTimeOffset.UtcNow.AddDays(-1).ToString("yyyy-MM-dd");
        string activity = $$"""
        {"data":[
          {"date":"{{date}}","model":"openai/gpt-4o","endpoint_id":"ep-a","requests":12,
           "prompt_tokens":1000,"completion_tokens":100,"reasoning_tokens":10,
           "cached_tokens":750,"usage":0.034,"byok_usage_inference":0.001},
          {"date":"{{date}}","model":"z-ai/glm-4.6","endpoint_id":"ep-b","requests":3,
           "prompt_tokens":200,"completion_tokens":40,"cached_tokens":0,"usage":0.002}
        ]}
        """;

        var seen = new List<(string Path, string? Auth)>();
        using var server = new MockHttpServer((path, auth) =>
        {
            lock (seen) seen.Add((path, auth));
            string route = path.Split('?')[0];
            return route switch
            {
                "/api/v1/credits" => (200, """{"data":{"total_credits":10.0,"total_usage":2.5}}"""),
                "/api/v1/key" => (200, """{"data":{"limit":10.0,"usage":4.0,"limit_remaining":6.0}}"""),
                "/api/v1/activity" => (200, activity),
                "/api/v1/generation" => (200,
                    """{"data":{"id":"gen-1","model":"openai/gpt-4o","total_cost":0.5,"tokens_prompt":100,"tokens_completion":20,"native_tokens_cached":40}}"""),
                _ => (404, """{"error":"not found"}"""),
            };
        });

        var settings = new ProviderSettings
        {
            BaseUrl = "http://127.0.0.1:" + server.Port + "/api/v1",
        };
        var adapter = new OpenRouterAdapter(settings,
            () => "sk-or-inference", () => "sk-or-management");

        var balance = await adapter.FetchBalanceAsync(CancellationToken.None);
        Assert.NotNull(balance);
        Assert.Equal(7.5, balance!.AmountUsd!.Value, 6);

        var quota = await adapter.FetchQuotaAsync(CancellationToken.None);
        Assert.NotNull(quota);
        Assert.Equal(40d, quota!.MonthlyPercent!.Value, 6);

        var metrics = await adapter.FetchMetricsAsync(CancellationToken.None);
        Assert.NotNull(metrics);
        Assert.Equal(15d, metrics!.Requests!.Value, 6);
        Assert.Equal(1200d, metrics.InputTokens!.Value, 6);
        Assert.Equal(140d, metrics.OutputTokens!.Value, 6);

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var history = await adapter.ReconcileHistoryAsync(
            new TimeRange(now - 30L * 24 * 3600 * 1000, now), CancellationToken.None);
        Assert.NotNull(history);
        Assert.Equal(2, history!.Events.Count);

        var reconciled = await adapter.ReconcileEventAsync(new UsageEvent
        {
            Provider = ProviderKind.OpenRouter,
            ProviderRequestId = "gen-1",
            CompletedAtMs = now,
            LocallyObservedAtMs = now,
        }, CancellationToken.None);
        Assert.NotNull(reconciled);
        Assert.Equal(0.5, reconciled!.CostUsd!.Value, 6);
        Assert.Equal(100L, reconciled.PromptTokensReported);
        Assert.Equal(20L, reconciled.OutputTokens);
        Assert.Equal(40L, reconciled.CachedReadTokens);
        Assert.Equal(60L, reconciled.InputUncachedTokensNormalized);
        Assert.Equal(CostBasis.Exact, reconciled.CostBasis);

        lock (seen)
        {
            Assert.Contains(seen, s => s.Path.StartsWith("/api/v1/credits") &&
                                       s.Auth == "Bearer sk-or-management");
            Assert.Contains(seen, s => s.Path.StartsWith("/api/v1/key") &&
                                       s.Auth == "Bearer sk-or-inference");
            Assert.Contains(seen, s => s.Path.StartsWith("/api/v1/generation") &&
                                       s.Auth == "Bearer sk-or-inference");
            Assert.Equal(2, seen.Count(s => s.Path.StartsWith("/api/v1/activity")));
            Assert.All(seen.Where(s => s.Path.StartsWith("/api/v1/activity")),
                s => Assert.Equal("Bearer sk-or-management", s.Auth));
        }
    }

    [Fact]
    public async Task Balance_WithoutManagementKey_FallsBackToKeyLimit()
    {
        var seen = new List<string>();
        using var server = new MockHttpServer((path, _) =>
        {
            string route = path.Split('?')[0];
            lock (seen) seen.Add(route);
            return route switch
            {
                "/api/v1/credits" => (403,
                    """{"error":{"code":403,"message":"Only management keys can perform this operation"}}"""),
                "/api/v1/key" => (200,
                    """{"data":{"limit":10.0,"usage":4.0,"limit_remaining":6.0}}"""),
                _ => (404, """{"error":"not found"}"""),
            };
        });

        var adapter = new OpenRouterAdapter(new ProviderSettings
        {
            BaseUrl = "http://127.0.0.1:" + server.Port + "/api/v1",
        }, () => "sk-or-inference");

        var balance = await adapter.FetchBalanceAsync(CancellationToken.None);
        Assert.NotNull(balance);
        Assert.Equal(6.0, balance!.AmountUsd!.Value, 6);

        lock (seen)
        {
            Assert.Single(seen.Where(path => path == "/api/v1/credits"));
            Assert.Contains("/api/v1/key", seen);
        }
    }

    [Fact]
    public async Task Balance_WithoutManagementKey_UsesCreditsWhenKeyMayReadThem()
    {
        var seen = new List<string>();
        using var server = new MockHttpServer((path, _) =>
        {
            string route = path.Split('?')[0];
            lock (seen) seen.Add(route);
            return route switch
            {
                "/api/v1/credits" => (200,
                    """{"data":{"total_credits":10.0,"total_usage":2.5}}"""),
                "/api/v1/key" => (200,
                    """{"data":{"usage":4.0}}"""),
                _ => (404, """{"error":"not found"}"""),
            };
        });

        var adapter = new OpenRouterAdapter(new ProviderSettings
        {
            BaseUrl = "http://127.0.0.1:" + server.Port + "/api/v1",
        }, () => "test-key");

        var balance = await adapter.FetchBalanceAsync(CancellationToken.None);
        Assert.NotNull(balance);
        Assert.Equal(7.5, balance!.AmountUsd!.Value, 6);
        Assert.Equal("credits", balance.Source);
        Assert.Equal(10.0, balance.CreditsTotalUsd!.Value, 9);
        Assert.Equal(2.5, balance.CreditsUsageUsd!.Value, 9);

        lock (seen)
        {
            Assert.Contains("/api/v1/credits", seen);
            // /key is still read, but only for key-scoped stats (usage/limit/label),
            // never as the balance source once /credits answered.
            Assert.Contains("/api/v1/key", seen);
        }
    }

    [Fact]
    public async Task Gateway_ProxiesOpenRouterAndCapturesUsage()
    {
        const string upstreamBody =
            """{"id":"gen-1","model":"openai/gpt-4o","choices":[{"index":0,"message":{"role":"assistant","content":"ok"}}],"usage":{"prompt_tokens":100,"completion_tokens":20,"total_tokens":120,"cost":0.001}}""";

        string? upstreamPath = null;
        string? upstreamAuth = null;
        using var upstream = new MockHttpServer((path, auth) =>
        {
            upstreamPath = path;
            upstreamAuth = auth;
            return (200, upstreamBody);
        });

        int gatewayPort = FreePort();
        var captured = new TaskCompletionSource<UsageEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var gateway = new GatewayServer(new GatewayOptions
        {
            Settings = new GatewaySettings { Port = gatewayPort, IncludeUsageOption = false },
            LocalToken = "local-token",
            AccountIdResolver = _ => "acct-openrouter",
            KeyResolver = _ => "sk-or-upstream",
            BaseUrlResolver = _ => "http://127.0.0.1:" + upstream.Port + "/api/v1",
            EventSink = e =>
            {
                captured.TrySetResult(e);
                return Task.CompletedTask;
            },
        });

        Assert.True(await gateway.StartAsync());

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "http://127.0.0.1:" + gateway.ActualPort + "/openrouter/chat/completions");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer local-token");
        request.Content = new StringContent(
            """{"model":"openai/gpt-4o","messages":[{"role":"user","content":"hi"}]}""",
            Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("gen-1", body);
        Assert.Equal("/api/v1/chat/completions", upstreamPath);
        Assert.Equal("Bearer sk-or-upstream", upstreamAuth);

        var e = await captured.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ProviderKind.OpenRouter, e.Provider);
        Assert.Equal("acct-openrouter", e.ProviderAccountId);
        Assert.Equal("gen-1", e.ProviderRequestId);
        Assert.Equal("openai/gpt-4o", e.ActualModel);
        Assert.Equal(100L, e.PromptTokensReported);
        Assert.Equal(20L, e.OutputTokens);
        Assert.Equal(0.001, e.CostUsd!.Value, 8);
        Assert.Equal(CostBasis.Exact, e.CostBasis);
        Assert.Equal(CaptureSource.LocalGateway, e.CaptureSource);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class MockHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        private readonly Func<string, string?, (int Status, string Body)> _handler;

        public MockHttpServer(Func<string, string?, (int Status, string Body)> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { return; }

                try { await HandleAsync(client); }
                catch { /* test server must not crash the suite */ }
                finally { client.Dispose(); }
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
            string? requestLine = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            if (string.IsNullOrWhiteSpace(requestLine)) return;

            string[] parts = requestLine.Split(' ');
            string path = parts.Length > 1 ? parts[1] : "/";
            string? auth = null;
            int contentLength = 0;
            while (true)
            {
                string? line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
                if (string.IsNullOrEmpty(line)) break;
                if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                    auth = line["Authorization:".Length..].Trim();
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(line["Content-Length:".Length..].Trim(), out contentLength);
            }
            if (contentLength > 0)
            {
                char[] bodyBuffer = new char[contentLength];
                int read = 0;
                while (read < contentLength)
                {
                    int n = await reader.ReadAsync(bodyBuffer.AsMemory(read, contentLength - read))
                        .AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                    if (n <= 0) break;
                    read += n;
                }
            }

            var (status, body) = _handler(path, auth);
            byte[] payload = Encoding.UTF8.GetBytes(body);
            string reason = status == 200 ? "OK" : status == 404 ? "Not Found" : "Error";
            string head = "HTTP/1.1 " + status + " " + reason + "\r\n" +
                          "Content-Type: application/json\r\n" +
                          "Content-Length: " + payload.Length + "\r\n" +
                          "Connection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
            await stream.WriteAsync(payload);
            await stream.FlushAsync();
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

public class OverlayReadabilityTests
{
    [Fact]
    public void HeaderRow_NamesEnabledColumnsInVietnamese()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var settings = new AppSettings();
        settings.EnsureDefaults();
        var rows = AiOverlayRows.Build(Snapshot(now), settings, now);

        var header = rows[0];
        Assert.StartsWith("AI USAGE", header.Cells[0].Text);
        Assert.Equal(OverlayPalette.Dim, header.Cells[0].Argb);
    }

    [Fact]
    public void HiddenMetrics_RemoveHeaderLabelsAndCells()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var settings = new AppSettings();
        settings.EnsureDefaults();
        var m = settings.Overlay.Metrics;
        m.Requests = false;
        m.LastAge = false;
        m.Cache = false;

        var rows = AiOverlayRows.Build(Snapshot(now), settings, now);

        var header = rows[0];
        Assert.StartsWith("AI USAGE", header.Cells[0].Text);

        var or = rows.Single(r => r.Cells[0].Text == "OpenRouter");
        Assert.DoesNotContain(or.Cells, c => c.Text.Contains("yêu cầu"));
        Assert.DoesNotContain(or.Cells, c => c.Text.Contains("cách"));
        Assert.DoesNotContain(or.Cells, c => c.Text.Contains("cache"));
        Assert.Contains(or.Cells, c => c.Text.Contains("tok"));
        Assert.Contains(or.Cells, c => c.Text.Contains("$"));
    }

    [Fact]
    public void ThreeProviders_KeepStableOrderAndDistinctColors()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var settings = new AppSettings();
        settings.EnsureDefaults();
        var snapshot = Snapshot(now);
        snapshot.Providers = snapshot.Providers.Reverse().ToArray();

        var rows = AiOverlayRows.Build(snapshot, settings, now);
        var providerRows = rows.Where(r => r.Cells[0].Text is "OpenRouter" or "OrcaRouter" or "OpenCode Go").ToList();

        Assert.Equal(new[] { "OpenRouter", "OrcaRouter", "OpenCode Go" },
            providerRows.Select(r => r.Cells[0].Text).ToArray());
        Assert.Equal(3, providerRows.Select(r => r.Cells[0].Argb).Distinct().Count());
    }

    [Fact]
    public void ThreeProviders_WithMiddleProviderMissing_KeepOrderAndShowReason()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var settings = new AppSettings();
        settings.EnsureDefaults();
        settings.Provider(ProviderKind.OrcaRouter).Enabled = true;

        var snapshot = Snapshot(now);
        snapshot.Providers = snapshot.Providers
            .Where(p => p.Provider != ProviderKind.OrcaRouter).ToArray();

        var rows = AiOverlayRows.Build(snapshot, settings, now);
        var providerRows = rows.Where(r => r.Cells[0].Text is "OpenRouter" or "OrcaRouter" or "OpenCode Go").ToList();

        Assert.Equal(new[] { "OpenRouter", "OrcaRouter", "OpenCode Go" },
            providerRows.Select(r => r.Cells[0].Text).ToArray());
        Assert.Equal(3, providerRows.Select(r => r.Cells[0].Argb).Distinct().Count());
        var orca = providerRows[1];
        Assert.Contains("–", orca.Cells[1].Text);
        Assert.Contains("không có dữ liệu", orca.Cells[1].Text);
    }

    [Fact]
    public void EveryRow_StaysOnOneLine_AndFitsSchemaColumns()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var settings = new AppSettings();
        settings.EnsureDefaults();
        var schema = OverlaySchema.For(settings.Overlay.Metrics);

        var rows = AiOverlayRows.Build(Snapshot(now), settings, now);

        Assert.NotEmpty(rows);
        Assert.All(rows, row =>
            Assert.Equal(schema.ColumnCount, row.Cells.Sum(c => Math.Max(1, c.ColSpan))));
    }

    [Fact]
    public void MissingConfiguredProvider_ShowsDashAndNoDataReason()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var settings = new AppSettings();
        settings.EnsureDefaults();
        settings.Provider(ProviderKind.OrcaRouter).Enabled = true;

        var snapshot = Snapshot(now);
        snapshot.Providers = snapshot.Providers
            .Where(p => p.Provider != ProviderKind.OrcaRouter).ToArray();

        var rows = AiOverlayRows.Build(snapshot, settings, now);
        var orca = rows.Single(r => r.Cells[0].Text == "OrcaRouter");

        Assert.Contains("–", orca.Cells[1].Text);
        Assert.Contains("không có dữ liệu", orca.Cells[1].Text);
    }

    [Fact]
    public void MissingUnconfiguredProvider_ShowsChuaCauHinhReason()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var settings = new AppSettings();
        settings.EnsureDefaults();

        var snapshot = Snapshot(now);
        snapshot.Providers = snapshot.Providers
            .Where(p => p.Provider != ProviderKind.OrcaRouter).ToArray();

        var rows = AiOverlayRows.Build(snapshot, settings, now);
        var orca = rows.Single(r => r.Cells[0].Text == "OrcaRouter");

        Assert.Contains("–", orca.Cells[1].Text);
        Assert.Contains("chưa cấu hình", orca.Cells[1].Text);
    }

    [Fact]
    public void ProviderRow_UsesReadableVietnameseLabels()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var settings = new AppSettings();
        settings.EnsureDefaults();

        var rows = AiOverlayRows.Build(Snapshot(now), settings, now);
        var or = rows.Single(r => r.Cells[0].Text == "OpenRouter");

        Assert.Equal(new[] { "OpenRouter", "1.63K yêu cầu", "6h39m trước", "263M → 2.17M tok", "96.7% cache", "$1.51" },
            or.Cells.Select(c => c.Text).ToArray());
    }

    [Fact]
    public void LastRow_ShowsModelWithProviderTagAndReadableLabels()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var settings = new AppSettings();
        settings.EnsureDefaults();
        var snapshot = Snapshot(now);
        snapshot.LastEvent = new UsageEvent
        {
            Provider = ProviderKind.OpenRouter,
            ActualModel = "deepseek-v4.1-flash-1017",
            Status = RequestStatus.Success,
            CompletedAtMs = now,
            InputTotalTokensNormalized = 2100,
            OutputTokens = 20300,
            CacheHitRate = 12.2,
            CostUsd = 0.01,
            CostBasis = CostBasis.Exact,
        };

        var rows = AiOverlayRows.Build(snapshot, settings, now);
        var last = rows.Single(r => r.Cells[0].Text.StartsWith("Mới nhất", StringComparison.Ordinal));
        string text = string.Join(" ", last.Cells.Select(c => c.Text));

        Assert.Contains("deepseek-v4.1-flash-1017 (OR)", text);
        Assert.Contains("2.1K→20.3K tok", text);
        Assert.Contains("cache 12.2%", text);
        Assert.Contains("$0.01", text);
    }

    [Fact]
    public void BalanceRow_ShowsReadableUpdateAge()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var settings = new AppSettings();
        settings.EnsureDefaults();

        var rows = AiOverlayRows.Build(Snapshot(now), settings, now);
        var bal = rows.Single(r => r.Cells[0].Text == "BAL");
        string text = string.Join(" ", bal.Cells.Select(c => c.Text));

        Assert.Contains("OR $2.15", text);
        Assert.Contains("cập nhật 0s trước", text);
    }

    [Fact]
    public void LongModelName_IsEllipsized()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var settings = new AppSettings();
        settings.EnsureDefaults();
        var snapshot = Snapshot(now);
        snapshot.LastEvent = new UsageEvent
        {
            Provider = ProviderKind.OpenRouter,
            ActualModel = "openrouter/this-is-a-very-long-model-name-that-must-not-wrap",
            Status = RequestStatus.Success,
            CompletedAtMs = now,
            InputTotalTokensNormalized = 100,
            OutputTokens = 20,
            CostUsd = 0.001,
            CostBasis = CostBasis.Exact,
        };

        var rows = AiOverlayRows.Build(snapshot, settings, now);
        var last = rows.Single(r => r.Cells[0].Text.StartsWith("Mới nhất", StringComparison.Ordinal));
        string text = string.Join(" ", last.Cells.Select(c => c.Text));

        Assert.Contains("…", text);
        Assert.DoesNotContain("this-is-a-very-long-model-name-that-must-not-wrap", text);
    }

    private static UsageSnapshot Snapshot(long now) => new()
    {
        GeneratedAtMs = now,
        Providers = new[]
        {
            Provider(ProviderKind.OpenRouter, now),
            Provider(ProviderKind.OrcaRouter, now),
            Provider(ProviderKind.OpenCodeGo, now),
        },
        LastEvent = new UsageEvent
        {
            Provider = ProviderKind.OpenRouter,
            ActualModel = "deepseek-v4.1-flash-1017",
            Status = RequestStatus.Success,
            CompletedAtMs = now,
            InputTotalTokensNormalized = 2100,
            OutputTokens = 20300,
            CacheHitRate = 12.2,
            CostUsd = 0.01,
            CostBasis = CostBasis.Exact,
        },
        GoQuota = new QuotaSnapshot
        {
            RollingPercent = 10,
            WeeklyPercent = 20,
            MonthlyPercent = 30,
            Status = "ok",
            ResetsAtMs = now + 3600_000,
            CapturedAtMs = now,
        },
        Balances = new[]
        {
            new BalanceInfo { Provider = ProviderKind.OpenRouter, Label = "OR", AmountUsd = 2.15, CapturedAtMs = now },
            new BalanceInfo { Provider = ProviderKind.OrcaRouter, Label = "ORCA", AmountUsd = 20, CapturedAtMs = now },
            new BalanceInfo { Provider = ProviderKind.OpenCodeGo, Label = "GO", AmountUsd = 30, CapturedAtMs = now },
        },
    };

    private static ProviderUsage Provider(ProviderKind kind, long now) => new()
    {
        Provider = kind,
        Requests = 1630,
        InputTokens = 263_000_000,
        OutputTokens = 2_170_000,
        CacheHitRate = 96.7,
        CostExact = 1.51,
        Freshness = FreshnessStatus.Live,
        Connection = ConnectionStatus.Connected,
        LastRequestAtMs = now - 23_940_000,
    };
}
