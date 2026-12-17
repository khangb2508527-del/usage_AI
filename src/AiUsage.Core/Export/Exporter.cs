using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace AiUsage.Core;

public static class Exporter
{
    public static int ExportCsv(Db db, string path, EventFilter filter)
    {
        var page = LoadAll(db, filter);
        var sb = new StringBuilder();
        sb.AppendLine("id,provider,account_id,provider_request_id,model,status,completed_at_utc,observed_at_utc," +
                      "input_tokens,prompt_tokens,input_total_normalized,input_uncached_normalized," +
                      "cached_read_tokens,cache_write_tokens,output_tokens,reasoning_tokens,total_tokens,request_count," +
                      "cache_hit_rate,cache_hit_rate_basis,response_cache_status," +
                      "cost_usd,cost_basis,list_cost_usd,allowance_cost_usd,billing_source," +
                      "capture_source,duration_ms,ttft_ms,reconciled_at_utc");
        foreach (var e in page)
        {
            sb.AppendLine(string.Join(",",
                Csv(e.Id), Csv(e.Provider.ToId()), Csv(e.ProviderAccountId), Csv(e.ProviderRequestId),
                Csv(e.ActualModel ?? e.RequestedModel), Csv(e.Status.ToDb()),
                Csv(Iso(e.CompletedAtMs)), Csv(Iso(e.LocallyObservedAtMs)),
                N(e.InputTokensReported), N(e.PromptTokensReported), N(e.InputTotalTokensNormalized),
                N(e.InputUncachedTokensNormalized), N(e.CachedReadTokens), N(e.CacheWriteTokens),
                N(e.OutputTokens), N(e.ReasoningTokens), N(e.TotalTokensReported),
                e.RequestCount.ToString(CultureInfo.InvariantCulture),
                e.CacheHitRate?.ToString("0.###", CultureInfo.InvariantCulture) ?? "",
                Csv(e.CacheHitRateBasis), Csv(e.ResponseCacheStatus),
                e.CostUsd?.ToString("0.########", CultureInfo.InvariantCulture) ?? "",
                Csv(e.CostBasis.ToDb()),
                e.ListCostUsd?.ToString("0.########", CultureInfo.InvariantCulture) ?? "",
                e.AllowanceCostUsd?.ToString("0.########", CultureInfo.InvariantCulture) ?? "",
                Csv(e.BillingSource), Csv(e.CaptureSource.ToDb()),
                N(e.DurationMs), N(e.TtftMs), Csv(Iso(e.ReconciledAtMs))));
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return page.Count;
    }

    public static int ExportJson(Db db, string path, EventFilter filter)
    {
        var page = LoadAll(db, filter);
        var rows = page.Select(e => new
        {
            e.Id,
            Provider = e.Provider.ToId(),
            e.ProviderAccountId,
            e.ProviderRequestId,
            Model = e.ActualModel ?? e.RequestedModel,
            Status = e.Status.ToDb(),
            CompletedAt = Iso(e.CompletedAtMs),
            ObservedAt = Iso(e.LocallyObservedAtMs),
            e.InputTokensReported,
            e.PromptTokensReported,
            e.InputTotalTokensNormalized,
            e.InputUncachedTokensNormalized,
            e.CachedReadTokens,
            e.CacheWriteTokens,
            e.OutputTokens,
            e.ReasoningTokens,
            e.TotalTokensReported,
            e.RequestCount,
            e.CacheHitRate,
            e.CacheHitRateBasis,
            e.ResponseCacheStatus,
            e.CostUsd,
            CostBasis = e.CostBasis.ToDb(),
            e.ListCostUsd,
            e.AllowanceCostUsd,
            e.BillingSource,
            CaptureSource = e.CaptureSource.ToDb(),
            e.DurationMs,
            e.TtftMs,
            ReconciledAt = Iso(e.ReconciledAtMs),
        }).ToList();
        File.WriteAllText(path, JsonUtil.Serialize(rows, indented: true), new UTF8Encoding(false));
        return rows.Count;
    }

    private static List<UsageEvent> LoadAll(Db db, EventFilter filter)
    {
        var all = new List<UsageEvent>();
        int offset = 0;
        while (true)
        {
            var page = db.QueryEvents(new EventFilter
            {
                Provider = filter.Provider,
                Status = filter.Status,
                ModelContains = filter.ModelContains,
                CaptureSource = filter.CaptureSource,
                FromMs = filter.FromMs,
                ToMs = filter.ToMs,
                Search = filter.Search,
                Offset = offset,
                Limit = 1000,
            });
            all.AddRange(page.Events);
            offset += page.Events.Count;
            if (page.Events.Count == 0 || offset >= page.TotalCount) break;
        }
        return all;
    }

    public static string ExportDiagnostics(Db db, AppSettings config, bool vaultLocked)
    {
        Directory.CreateDirectory(AppPaths.BackupsDirectory);
        string zipPath = Path.Combine(AppPaths.BackupsDirectory,
            "diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
        string temp = Path.Combine(Path.GetTempPath(), "aiusage-diag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            File.WriteAllText(Path.Combine(temp, "system.txt"),
                "AI Usage Monitor " + AppInfo.Version + Environment.NewLine +
                "OS: " + Environment.OSVersion + Environment.NewLine +
                "64-bit: " + Environment.Is64BitProcess + Environment.NewLine +
                ".NET: " + Environment.Version + Environment.NewLine +
                "Base: " + AppPaths.BaseDirectory + Environment.NewLine +
                "Data: " + AppPaths.DataDirectory + Environment.NewLine +
                "Fallback data dir: " + AppPaths.IsFallback + Environment.NewLine +
                "Cloud-synced data dir: " + AppPaths.IsCloudSynced + Environment.NewLine +
                "Vault locked: " + vaultLocked + Environment.NewLine +
                "DB: " + db.PathOnDisk + Environment.NewLine +
                "Events: " + db.GetEventCount() + Environment.NewLine +
                "quick_check: " + db.QuickCheck() + Environment.NewLine);

            if (File.Exists(AppPaths.ConfigPath))
            {
                string cfg = File.ReadAllText(AppPaths.ConfigPath);
                File.WriteAllText(Path.Combine(temp, "config.redacted.json"),
                    SecretRedactor.Redact(cfg), new UTF8Encoding(false));
            }

            if (Directory.Exists(AppPaths.LogsDirectory))
            {
                string logs = Path.Combine(temp, "logs");
                Directory.CreateDirectory(logs);
                foreach (string file in Directory.GetFiles(AppPaths.LogsDirectory, "*.log"))
                    File.Copy(file, Path.Combine(logs, Path.GetFileName(file)), true);
            }

            if (File.Exists(zipPath)) File.Delete(zipPath);
            ZipFile.CreateFromDirectory(temp, zipPath);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
        return zipPath;
    }

    private static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        bool quote = value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r');
        string v = value.Replace("\"", "\"\"");
        return quote ? "\"" + v + "\"" : v;
    }

    private static string N(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
    private static string Iso(long? ms) => ms.HasValue
        ? DateTimeOffset.FromUnixTimeMilliseconds(ms.Value).UtcDateTime.ToString("O", CultureInfo.InvariantCulture)
        : "";
}
