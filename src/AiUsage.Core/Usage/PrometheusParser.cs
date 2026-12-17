using System.Globalization;

namespace AiUsage.Core;

public sealed class PrometheusSample
{
    public string Name { get; set; } = "";
    public Dictionary<string, string> Labels { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public double Value { get; set; }
    public long? TimestampMs { get; set; }
}

public sealed class PrometheusFamily
{
    public string Name { get; set; } = "";
    public string? Help { get; set; }
    public string? Type { get; set; }
    public List<PrometheusSample> Samples { get; } = new();
}

public static class PrometheusParser
{
    public static List<PrometheusFamily> Parse(string text)
    {
        var families = new Dictionary<string, PrometheusFamily>(StringComparer.Ordinal);
        var order = new List<string>();
        PrometheusFamily? current = null;

        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r').Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("# HELP ", StringComparison.Ordinal))
            {
                var (name, rest) = SplitMeta(line[7..]);
                current = GetFamily(families, order, name);
                current.Help = rest;
                continue;
            }
            if (line.StartsWith("# TYPE ", StringComparison.Ordinal))
            {
                var (name, rest) = SplitMeta(line[7..]);
                current = GetFamily(families, order, name);
                current.Type = rest.Trim();
                continue;
            }
            if (line.StartsWith("#")) continue;

            int nameEnd = 0;
            while (nameEnd < line.Length && line[nameEnd] != '{' && !char.IsWhiteSpace(line[nameEnd])) nameEnd++;
            string metricName = line[..nameEnd];
            if (metricName.Length == 0) continue;

            string? labelsText = null;
            int pos = nameEnd;
            if (pos < line.Length && line[pos] == '{')
            {
                int close = FindClosingBrace(line, pos);
                if (close < 0) continue;
                labelsText = line[(pos + 1)..close];
                pos = close + 1;
            }
            while (pos < line.Length && char.IsWhiteSpace(line[pos])) pos++;
            int valueStart = pos;
            while (pos < line.Length && !char.IsWhiteSpace(line[pos])) pos++;
            string valueText = line[valueStart..pos];
            if (!double.TryParse(valueText, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                continue;
            if (double.IsNaN(value) || double.IsInfinity(value)) continue;

            long? timestamp = null;
            while (pos < line.Length && char.IsWhiteSpace(line[pos])) pos++;
            if (pos < line.Length)
            {
                string ts = line[pos..].Trim();
                if (long.TryParse(ts, out long t)) timestamp = t > 10_000_000_000 ? t : t * 1000;
            }

            var family = GetFamily(families, order, metricName);
            family.Samples.Add(new PrometheusSample
            {
                Name = metricName,
                Labels = ParseLabels(labelsText),
                Value = value,
                TimestampMs = timestamp,
            });
            current = family;
        }

        return order.Select(name => families[name]).ToList();
    }

    private static (string Name, string Remaining) SplitMeta(string text)
    {
        int sp = text.IndexOf(' ');
        return sp < 0 ? (text.Trim(), "") : (text[..sp].Trim(), text[(sp + 1)..]);
    }

    private static PrometheusFamily GetFamily(Dictionary<string, PrometheusFamily> families,
        List<string> order, string name)
    {
        if (!families.TryGetValue(name, out var family))
        {
            family = new PrometheusFamily { Name = name };
            families[name] = family;
            order.Add(name);
        }
        return family;
    }

    private static int FindClosingBrace(string line, int open)
    {
        bool inQuote = false;
        for (int i = open + 1; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\\' && inQuote) { i++; continue; }
            if (c == '"') { inQuote = !inQuote; continue; }
            if (c == '}' && !inQuote) return i;
        }
        return -1;
    }

    private static Dictionary<string, string> ParseLabels(string? text)
    {
        var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return labels;
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == ',')) i++;
            int keyStart = i;
            while (i < text.Length && text[i] != '=') i++;
            if (i >= text.Length) break;
            string key = text[keyStart..i].Trim();
            i++;
            if (i >= text.Length || text[i] != '"') continue;
            i++;
            var value = new System.Text.StringBuilder();
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '\\' && i + 1 < text.Length)
                {
                    char next = text[i + 1];
                    value.Append(next switch { 'n' => '\n', 't' => '\t', _ => next });
                    i += 2;
                    continue;
                }
                if (c == '"') { i++; break; }
                value.Append(c);
                i++;
            }
            if (key.Length > 0) labels[key] = value.ToString();
        }
        return labels;
    }
}

public static class OrcaMetricMapper
{
    public static WorkspaceMetrics Map(string text, ProviderKind provider = ProviderKind.OrcaRouter)
    {
        var families = PrometheusParser.Parse(text);
        var metrics = new WorkspaceMetrics
        {
            Provider = provider,
            CapturedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            RawJson = SecretRedactor.Redact(text.Length > 200_000 ? text[..200_000] : text),
        };

        var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var family in families)
        {
            double sum = family.Samples.Sum(s => s.Value);
            if (!values.ContainsKey(family.Name)) values[family.Name] = sum;
        }
        metrics.Values = values;

        double? Find(params string[] contains)
        {
            foreach (var family in families)
            {
                string n = family.Name.ToLowerInvariant();
                if (contains.All(c => n.Contains(c, StringComparison.OrdinalIgnoreCase)))
                    return family.Samples.Sum(s => s.Value);
            }
            return null;
        }

        metrics.Requests = Find("request", "total") ?? Find("requests") ?? Find("request", "count");
        metrics.CostUsd = Find("cost", "total") ?? Find("cost", "usd") ?? Find("spend", "usd") ?? Find("spend");
        metrics.InputTokens = Find("token", "input") ?? Find("tokens", "prompt") ?? Find("prompt", "tokens");
        metrics.OutputTokens = Find("token", "output") ?? Find("completion", "tokens");
        metrics.CachedReadTokens = Find("cache", "read") ?? Find("cached", "tokens") ?? Find("cache", "hit", "tokens");
        metrics.CacheWriteTokens = Find("cache", "write") ?? Find("cache", "creation");

        double? explicitRate = Find("cache", "hit", "rate") ?? Find("cache", "hit", "ratio");
        if (explicitRate.HasValue)
            metrics.CacheHitRate = explicitRate.Value <= 1 ? explicitRate.Value * 100 : explicitRate.Value;
        else if (metrics.CachedReadTokens.HasValue && metrics.InputTokens.HasValue)
        {
            double denom = metrics.InputTokens.Value + metrics.CachedReadTokens.Value;
            if (denom > 0) metrics.CacheHitRate = metrics.CachedReadTokens.Value * 100d / denom;
        }

        return metrics;
    }
}
