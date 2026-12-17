using System.Net;
using System.Net.Http.Headers;
using System.Text;
using AiUsage.Core;

namespace AiUsage.Providers;

internal static class ProviderHttp
{
    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            AllowAutoRedirect = false,
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url,
        string? bearerKey, string accept, TimeSpan timeout, CancellationToken ct,
        string? extraHeaderName = null, string? extraHeaderValue = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.UserAgent.ParseAdd("AiUsageOverlay/" + AppInfo.Version);
        if (!string.IsNullOrWhiteSpace(bearerKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerKey);
        if (!string.IsNullOrWhiteSpace(extraHeaderName) && extraHeaderValue != null)
            request.Headers.TryAddWithoutValidation(extraHeaderName, extraHeaderValue);
        try
        {
            return await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ProviderApiException("Timeout gọi " + SafeUrl(url), inner: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new ProviderApiException("Lỗi mạng: " + ex.Message, inner: ex);
        }
    }

    public static async Task<string> GetStringAsync(string url, string? bearerKey, string accept,
        TimeSpan timeout, CancellationToken ct, string? extraHeaderName = null, string? extraHeaderValue = null)
    {
        using var response = await SendAsync(HttpMethod.Get, url, bearerKey, accept, timeout, ct,
            extraHeaderName, extraHeaderValue);
        string body = await ReadBodyLimitedAsync(response, 2_000_000, ct);
        if (!response.IsSuccessStatusCode)
            throw ToException(response, body, url);
        return body;
    }

    public static async Task<string> ReadBodyLimitedAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (ms.Length + read > maxBytes)
            {
                ms.Write(buffer, 0, (int)Math.Max(0, maxBytes - ms.Length));
                break;
            }
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static ProviderApiException ToException(HttpResponseMessage response, string body, string url)
    {
        int status = (int)response.StatusCode;
        string snippet = SecretRedactor.Redact(body.Length > 1200 ? body[..1200] : body);
        string code = response.StatusCode.ToString();
        string message = $"HTTP {status} {code} từ {SafeUrl(url)}" +
                         (string.IsNullOrWhiteSpace(snippet) ? "" : ": " + snippet);
        return new ProviderApiException(message, status, ParseRetryAfter(response), code);
    }

    public static TimeSpan? ParseRetryAfter(HttpResponseMessage response)
    {
        var retry = response.Headers.RetryAfter;
        if (retry?.Delta != null) return retry.Delta;
        if (retry?.Date != null)
        {
            var delta = retry.Date.Value - DateTimeOffset.UtcNow;
            return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
        }
        return null;
    }

    public static string BuildUrl(string baseUrl, string relative)
    {
        string b = (baseUrl ?? "").TrimEnd('/');
        string r = (relative ?? "").TrimStart('/');
        return b + "/" + r;
    }

    private static string SafeUrl(string url)
    {
        try
        {
            var uri = new Uri(url);
            return uri.GetLeftPart(UriPartial.Path);
        }
        catch
        {
            return "<url>";
        }
    }
}
