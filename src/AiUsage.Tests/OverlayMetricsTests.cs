using System.Text.Json;
using AiUsage.Core;
using Xunit;

namespace AiUsage.Tests;

public class OverlayMetricsTests
{
    [Fact]
    public void OldConfigWithoutMetrics_GetsAllFiveDefaults()
    {
        const string json = """
        {
          "version": 1,
          "overlay": {
            "enabled": true,
            "modules": { "providers": true, "lastRequest": true, "balance": true }
          }
        }
        """;

        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var settings = JsonSerializer.Deserialize<AppSettings>(json, options);
        Assert.NotNull(settings);
        settings!.EnsureDefaults();

        Assert.True(settings.Overlay.Metrics.Requests);
        Assert.True(settings.Overlay.Metrics.LastAge);
        Assert.True(settings.Overlay.Metrics.Tokens);
        Assert.True(settings.Overlay.Metrics.Cache);
        Assert.True(settings.Overlay.Metrics.Cost);
        Assert.Equal(5, settings.Overlay.Metrics.Enabled);
        Assert.Equal(2, settings.Version);
    }

    [Fact]
    public void EnsureDefaults_ReEnablesCostWhenAllMetricsOff()
    {
        var settings = new AppSettings();
        settings.Overlay.Metrics.Requests = false;
        settings.Overlay.Metrics.LastAge = false;
        settings.Overlay.Metrics.Tokens = false;
        settings.Overlay.Metrics.Cache = false;
        settings.Overlay.Metrics.Cost = false;

        settings.EnsureDefaults();

        Assert.True(settings.Overlay.Metrics.Cost);
        Assert.Equal(1, settings.Overlay.Metrics.Enabled);
    }

    [Fact]
    public void OnlyOpenRouter_HidesOtherProvidersAndGoQuota()
    {
        var modules = new ModulesSettings();
        modules.OnlyOpenRouter();

        Assert.True(modules.ShowOpenRouter);
        Assert.False(modules.ShowOrcaRouter);
        Assert.False(modules.ShowOpenCodeGo);
        Assert.False(modules.GoQuota);
    }

    [Fact]
    public void Schema_UsesOneColumnPerEnabledMetric()
    {
        var metrics = new MetricsSettings
        {
            Requests = true,
            LastAge = false,
            Tokens = true,
            Cache = false,
            Cost = true,
        };

        var schema = OverlaySchema.For(metrics);

        Assert.Equal(4, schema.ColumnCount);
        Assert.Equal(new[] { "ORCA", "999 req", "999.9k\u2192999.9k", "A$999.99" }, schema.MinRefs);
    }

    [Fact]
    public void OnlyOpenRouter_FiltersProviderLastBalanceAndQuotaRows()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var settings = new AppSettings();
        settings.EnsureDefaults();
        settings.Overlay.Modules.ShowOpenRouter = true;
        settings.Overlay.Modules.ShowOrcaRouter = false;
        settings.Overlay.Modules.ShowOpenCodeGo = false;
        settings.Overlay.Modules.GoQuota = true;
        settings.Overlay.Modules.Balance = true;
        settings.Overlay.Modules.LastRequest = true;

        var snapshot = Snapshot(now);
        snapshot.LastEvent = new UsageEvent
        {
            Provider = ProviderKind.OrcaRouter,
            ActualModel = "hidden/model",
            Status = RequestStatus.Success,
            CompletedAtMs = now,
            InputTotalTokensNormalized = 10,
            OutputTokens = 2,
        };

        var rows = AiOverlayRows.Build(snapshot, settings, now);

        Assert.DoesNotContain(rows, row => row.Cells[0].Text == "LAST");
        Assert.DoesNotContain(rows, row => row.Cells[0].Text == "GOQ");

        var providerRows = rows.Where(row => row.Cells[0].Text is "OpenRouter" or "OrcaRouter" or "OpenCode Go").ToList();
        Assert.Single(providerRows);
        Assert.Equal("OpenRouter", providerRows[0].Cells[0].Text);

        var balance = Assert.Single(rows, row => row.Cells[0].Text == "BAL");
        string balanceText = string.Join(" ", balance.Cells.Select(cell => cell.Text));
        Assert.Contains("OR", balanceText);
        Assert.DoesNotContain("ORCA", balanceText);
        Assert.DoesNotContain(" GO ", balanceText);
    }

    [Fact]
    public void EveryMetricCombination_KeepsEveryRowAtColumnCount()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var snapshot = Snapshot(now);

        for (int mask = 1; mask < 32; mask++)
        {
            var settings = new AppSettings();
            settings.EnsureDefaults();
            var m = settings.Overlay.Metrics;
            m.Requests = (mask & 1) != 0;
            m.LastAge = (mask & 2) != 0;
            m.Tokens = (mask & 4) != 0;
            m.Cache = (mask & 8) != 0;
            m.Cost = (mask & 16) != 0;

            var schema = OverlaySchema.For(m);
            var rows = AiOverlayRows.Build(snapshot, settings, now);
            Assert.NotEmpty(rows);

            foreach (var row in rows)
            {
                int span = row.Cells.Sum(cell => Math.Max(1, cell.ColSpan));
                Assert.True(span == schema.ColumnCount,
                    $"mask={mask} columns={schema.ColumnCount} span={span} row={row.Cells[0].Text}");
            }
        }
    }

    [Fact]
    public void BalanceColor_UsesConfiguredLowBalanceThreshold()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var settings = new AppSettings();
        settings.EnsureDefaults();
        settings.Overlay.Modules.Providers = false;
        settings.Overlay.Modules.LastRequest = false;
        settings.Overlay.Modules.GoQuota = false;
        settings.Overlay.Modules.Balance = true;
        settings.Alerts.LowBalanceUsd = 50;

        var snapshot = new UsageSnapshot
        {
            GeneratedAtMs = now,
            Balances = new[]
            {
                new BalanceInfo
                {
                    Provider = ProviderKind.OpenRouter,
                    Label = "OR",
                    AmountUsd = 40,
                    CapturedAtMs = now,
                },
            },
        };

        var lowRows = AiOverlayRows.Build(snapshot, settings, now);
        var lowRow = Assert.Single(lowRows, row => row.Cells[0].Text == "BAL");
        Assert.Equal(OverlayPalette.Orange, lowRow.Cells[1].Argb);

        settings.Alerts.LowBalanceUsd = 10;
        var highRows = AiOverlayRows.Build(snapshot, settings, now);
        var highRow = Assert.Single(highRows, row => row.Cells[0].Text == "BAL");
        Assert.Equal(OverlayPalette.Green, highRow.Cells[1].Argb);
    }

    [Fact]
    public void ConfigJson_DoesNotPersistComputedMetricCount()
    {
        var settings = new AppSettings();
        settings.EnsureDefaults();

        string json = JsonSerializer.Serialize(settings,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        using var doc = JsonDocument.Parse(json);
        var metrics = doc.RootElement.GetProperty("overlay").GetProperty("metrics");

        Assert.False(metrics.TryGetProperty("enabled", out _));
        Assert.True(metrics.GetProperty("cost").GetBoolean());
    }

    [Fact]
    public void ConfigJson_WithLegacyEnabledField_StillDeserializes()
    {
        const string json = """
        { "overlay": { "metrics": { "requests": false, "lastAge": false, "tokens": false,
                                    "cache": false, "cost": true, "enabled": 1 } } }
        """;

        var settings = JsonSerializer.Deserialize<AppSettings>(json,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        Assert.NotNull(settings);
        settings!.EnsureDefaults();

        Assert.True(settings.Overlay.Metrics.Cost);
        Assert.Equal(1, settings.Overlay.Metrics.Enabled);
    }

    [Fact]
    public void ConfigJson_WithMixedCaseProviderKey_DoesNotCreateDuplicate()
    {
        const string json = """
        { "providers": { "OpenRouter": { "enabled": true, "accountId": "keep-me" } } }
        """;

        var settings = JsonSerializer.Deserialize<AppSettings>(json,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        Assert.NotNull(settings);
        settings!.EnsureDefaults();

        var matches = settings.Providers.Keys
            .Where(k => k.Equals("openrouter", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Single(matches);
        Assert.Equal("keep-me", settings.Provider(ProviderKind.OpenRouter).AccountId);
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
            ActualModel = "openai/gpt-4o",
            Status = RequestStatus.Success,
            CompletedAtMs = now,
            InputTotalTokensNormalized = 1000,
            OutputTokens = 50,
            CacheHitRate = 80,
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
            new BalanceInfo { Provider = ProviderKind.OpenRouter, Label = "OR", AmountUsd = 10, CapturedAtMs = now },
            new BalanceInfo { Provider = ProviderKind.OrcaRouter, Label = "ORCA", AmountUsd = 20, CapturedAtMs = now },
            new BalanceInfo { Provider = ProviderKind.OpenCodeGo, Label = "GO", AmountUsd = 30, CapturedAtMs = now },
        },
    };

    private static ProviderUsage Provider(ProviderKind kind, long now) => new()
    {
        Provider = kind,
        Requests = 12,
        InputTokens = 1000,
        OutputTokens = 200,
        CacheHitRate = 80,
        CostExact = 0.5,
        Freshness = FreshnessStatus.Live,
        Connection = ConnectionStatus.Connected,
        LastRequestAtMs = now - 5_000,
    };
}
