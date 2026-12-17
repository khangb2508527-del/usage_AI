using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiUsage.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AiUsage.Gateway;

public sealed class GatewayOptions
{
    public GatewaySettings Settings { get; set; } = new();
    public string LocalToken { get; set; } = "";
    public Func<ProviderKind, string>? AccountIdResolver { get; set; }
    public Func<ProviderKind, string?>? KeyResolver { get; set; }
    /// <summary>Optional provider API base URL (from provider settings) used by the proxy.</summary>
    public Func<ProviderKind, string?>? BaseUrlResolver { get; set; }
    public Func<UsageEvent, Task>? EventSink { get; set; }
    public Action? RequestObserved { get; set; }
}

/// <summary>
/// Authenticated loopback reverse proxy. Routes are fixed per provider; clients cannot
/// choose an arbitrary upstream. Streaming is forwarded immediately and a bounded tee
/// parses the terminal usage event.
/// </summary>
public sealed class GatewayServer : IAsyncDisposable
{
    private static readonly HttpClient Upstream = CreateClient();
    private readonly GatewayOptions _options;
    private WebApplication? _app;
    private int _actualPort;
    private long _requests;
    private string? _lastError;

    public GatewayServer(GatewayOptions options)
    {
        _options = options;
        if (string.IsNullOrWhiteSpace(_options.LocalToken))
            _options.LocalToken = GatewaySecurity.NewLocalToken();
    }

    public bool Running { get; private set; }
    public int ActualPort => _actualPort;
    public long RequestCount => Interlocked.Read(ref _requests);
    public string? LastError => _lastError;
    public string LocalToken => _options.LocalToken;

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task<bool> StartAsync(CancellationToken ct = default)
    {
        if (Running) return true;
        int startPort = _options.Settings.Port;
        for (int port = startPort; port < startPort + 10; port++)
        {
            var app = BuildApp(port);
            _actualPort = port;
            try
            {
                await app.StartAsync(ct);
                _app = app;
                Running = true;
                _lastError = null;
                Log.Info("Gateway loopback đang chạy tại 127.0.0.1:" + port);
                return true;
            }
            catch (Exception ex)
            {
                _lastError = "Cổng " + port + ": " + ex.Message;
                Log.Warn("Gateway không bind được cổng " + port + ": " + ex.Message);
                try { await app.DisposeAsync(); } catch { }
            }
        }
        Running = false;
        Log.Error("Gateway không khởi động được: " + _lastError);
        return false;
    }

    private WebApplication BuildApp(int port)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 32L * 1024 * 1024;
            k.Listen(IPAddress.Loopback, port);
        });
        var app = builder.Build();
        app.Run(HandleAsync);
        return app;
    }

    private async Task HandleAsync(HttpContext context)
    {
        try
        {
            if (!GatewaySecurity.IsLoopback(context.Connection.RemoteIpAddress))
            {
                await RejectAsync(context, 403, "loopback_only");
                return;
            }
            if (!GatewaySecurity.IsAllowedHost(context.Request.Host, _actualPort))
            {
                await RejectAsync(context, 403, "bad_host");
                return;
            }
            if (GatewaySecurity.HasOrigin(context.Request.Headers))
            {
                await RejectAsync(context, 403, "origin_not_allowed");
                return;
            }
            if (!GatewaySecurity.TokenMatches(GatewaySecurity.ExtractToken(context.Request.Headers),
                    _options.LocalToken))
            {
                await RejectAsync(context, 401, "invalid_local_token");
                return;
            }
            if (!TryResolveRoute(context.Request.Path.Value ?? "/", out var provider, out string rest))
            {
                await RejectAsync(context, 404, "unknown_route");
                return;
            }
            if (context.Request.Method is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE"))
            {
                await RejectAsync(context, 405, "method_not_allowed");
                return;
            }

            await ProxyAsync(context, provider, rest);
        }
        catch (OperationCanceledException)
        {
            // Client disconnected or idle timeout.
        }
        catch (Exception ex)
        {
            Log.Error("Gateway request", ex);
            if (!context.Response.HasStarted)
                await RejectAsync(context, 502, "gateway_error");
        }
    }

    private bool TryResolveRoute(string path, out ProviderKind provider, out string rest)
    {
        provider = default;
        rest = "";
        foreach (var (prefix, kind) in new[]
                 {
                     ("/opencode-go", ProviderKind.OpenCodeGo),
                     ("/openrouter", ProviderKind.OpenRouter),
                     ("/orcarouter", ProviderKind.OrcaRouter),
                 })
        {
            if (path.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
            {
                provider = kind;
                rest = path[prefix.Length..].TrimStart('/');
                return true;
            }
        }
        return false;
    }

    private async Task ProxyAsync(HttpContext context, ProviderKind provider, string rest)
    {
        string? key = _options.KeyResolver?.Invoke(provider);
        if (string.IsNullOrWhiteSpace(key))
        {
            await RejectAsync(context, 503, "provider_not_connected");
            return;
        }

        long startedUtc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long startedTicks = Stopwatch.GetTimestamp();
        byte[] body = await ReadRequestBodyAsync(context, 32 * 1024 * 1024, context.RequestAborted);
        string? requestedModel = TryReadModel(body);
        if (_options.Settings.IncludeUsageOption) body = TryEnableUsageOption(body);

        string upstreamUrl = BuildUpstreamUrl(provider, rest, context.Request.QueryString.Value);
        using var upstreamRequest = new HttpRequestMessage(new HttpMethod(context.Request.Method), upstreamUrl);
        if (body.Length > 0)
        {
            upstreamRequest.Content = new ByteArrayContent(body);
            if (context.Request.ContentType != null)
                upstreamRequest.Content.Headers.TryAddWithoutValidation("Content-Type", context.Request.ContentType);
        }
        CopyRequestHeaders(context, upstreamRequest);
        upstreamRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        upstreamRequest.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");

        Interlocked.Increment(ref _requests);
        _options.RequestObserved?.Invoke();

        HttpResponseMessage? upstreamResponse = null;
        bool cancelled = false;
        bool firstByte = false;
        long firstByteUtc = 0;
        try
        {
            upstreamResponse = await Upstream.SendAsync(upstreamRequest,
                HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);

            context.Response.StatusCode = (int)upstreamResponse.StatusCode;
            CopyResponseHeaders(upstreamResponse, context.Response);

            string? responseCacheStatus = null;
            if (upstreamResponse.Headers.TryGetValues("X-OpenRouter-Cache-Status", out var cacheValues))
                responseCacheStatus = cacheValues.FirstOrDefault();

            var tee = new BoundedTee(4 * 1024 * 1024);
            await using (var source = await upstreamResponse.Content.ReadAsStreamAsync(context.RequestAborted))
            {
                byte[] buffer = new byte[16 * 1024];
                while (true)
                {
                    int read;
                    try
                    {
                        using var idle = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                        idle.CancelAfter(TimeSpan.FromSeconds(120));
                        read = await source.ReadAsync(buffer, idle.Token);
                    }
                    catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
                    {
                        cancelled = true;
                        break;
                    }
                    if (read <= 0) break;
                    if (!firstByte)
                    {
                        firstByte = true;
                        firstByteUtc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    }
                    tee.Append(buffer.AsSpan(0, read));
                    await context.Response.Body.WriteAsync(buffer.AsMemory(0, read), context.RequestAborted);
                    await context.Response.Body.FlushAsync(context.RequestAborted);
                }
            }

            long completedUtc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await PublishEventAsync(provider, context, upstreamResponse, body, requestedModel,
                responseCacheStatus, startedUtc, firstByteUtc, completedUtc, startedTicks,
                firstByte, cancelled, tee);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            cancelled = true;
            Log.Warn("Gateway upstream: " + SecretRedactor.Redact(ex.Message));
            if (!context.Response.HasStarted)
                await RejectAsync(context, 502, "upstream_error");
        }
        finally
        {
            upstreamResponse?.Dispose();
        }
    }

    private async Task PublishEventAsync(ProviderKind provider, HttpContext context,
        HttpResponseMessage response, byte[] requestBody, string? requestedModel,
        string? responseCacheStatus, long startedUtc, long firstByteUtc, long completedUtc,
        long startedTicks, bool firstByte, bool cancelled, BoundedTee tee)
    {
        string contentType = response.Content.Headers.ContentType?.MediaType ?? "";
        string? providerRequestId = FirstHeader(response,
            "X-Generation-Id", "X-Orca-Request-Id", "x-request-id", "request-id");
        UsageEvent? parsed = null;
        string tail = tee.GetText();
        try
        {
            if (contentType.Contains("event-stream", StringComparison.OrdinalIgnoreCase))
                parsed = UsageParsers.ParseSse(provider, tail, responseCacheStatus, providerRequestId, requestedModel);
            else if (!string.IsNullOrWhiteSpace(tail))
                parsed = UsageParsers.ParseJson(provider,
                    UsageParsers.DetectProtocol(context.Request.Path.Value, contentType),
                    tail, responseCacheStatus, providerRequestId, requestedModel);
        }
        catch (Exception ex)
        {
            Log.Warn("Không parse được usage: " + ex.Message);
        }

        var status = cancelled ? RequestStatus.Cancelled
            : response.IsSuccessStatusCode ? RequestStatus.Success
            : RequestStatus.Failed;
        var e = parsed ?? new UsageEvent { Provider = provider };
        e.Provider = provider;
        e.ProviderAccountId = _options.AccountIdResolver?.Invoke(provider) ?? "";
        e.RequestedModel ??= requestedModel;
        e.ProviderRequestId ??= providerRequestId;
        e.Status = status;
        e.CaptureSource = CaptureSource.LocalGateway;
        e.RequestStartedAtMs = startedUtc;
        e.FirstByteAtMs = firstByte ? firstByteUtc : null;
        e.CompletedAtMs = completedUtc;
        e.LocallyObservedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        e.DurationMs = (long)Stopwatch.GetElapsedTime(startedTicks).TotalMilliseconds;
        e.TtftMs = firstByte ? firstByteUtc - startedUtc : null;
        e.ResponseCacheStatus = UsageParsers.NormalizeResponseCache(responseCacheStatus);
        if (string.IsNullOrWhiteSpace(e.RawUsageJson))
            e.RawUsageJson = SecretRedactor.Redact(tail.Length > 64_000 ? tail[^64_000..] : tail);
        if (string.IsNullOrWhiteSpace(e.ProviderAccountId))
        {
            Log.Warn("Gateway không có provider account id; event bị bỏ.");
            return;
        }
        if (_options.EventSink != null)
        {
            try { await _options.EventSink(e); }
            catch (Exception ex) { Log.Error("Gateway event sink", ex); }
        }
    }

    private static string? FirstHeader(HttpResponseMessage response, params string[] names)
    {
        foreach (string name in names)
        {
            if (response.Headers.TryGetValues(name, out var values))
                return values.FirstOrDefault();
            if (response.Content.Headers.TryGetValues(name, out var cvalues))
                return cvalues.FirstOrDefault();
        }
        return null;
    }

    private string BuildUpstreamUrl(ProviderKind provider, string rest, string? query)
    {
        string? baseUrl = _options.BaseUrlResolver?.Invoke(provider);
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            baseUrl = provider switch
            {
                ProviderKind.OpenRouter => _options.Settings.OpenRouterBaseUrl,
                ProviderKind.OpenCodeGo => _options.Settings.OpenCodeGoBaseUrl,
                _ => _options.Settings.OrcaRouterBaseUrl,
            };
        }
        baseUrl = (baseUrl ?? "").TrimEnd('/');
        if (provider == ProviderKind.OpenCodeGo)
        {
            if (rest.StartsWith("inference/go/", StringComparison.OrdinalIgnoreCase))
                rest = rest["inference/go/".Length..];
            else if (rest.StartsWith("inference/go", StringComparison.OrdinalIgnoreCase))
                rest = rest["inference/go".Length..].TrimStart('/');
        }
        string url = baseUrl + "/" + rest.TrimStart('/');
        if (!string.IsNullOrEmpty(query)) url += query;
        return url;
    }

    private static async Task<byte[]> ReadRequestBodyAsync(HttpContext context, int max, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (ms.Length + read > max) throw new InvalidOperationException("Request body quá lớn.");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static string? TryReadModel(byte[] body)
    {
        if (body.Length == 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                ? UsageParsers.GetString(doc.RootElement, "model")
                : null;
        }
        catch { return null; }
    }

    private static byte[] TryEnableUsageOption(byte[] body)
    {
        if (body.Length == 0) return body;
        try
        {
            var node = JsonNode.Parse(body);
            if (node is JsonObject obj && obj["stream"]?.GetValue<bool>() == true &&
                obj["stream_options"] is null)
            {
                obj["stream_options"] = new JsonObject { ["include_usage"] = true };
                return Encoding.UTF8.GetBytes(obj.ToJsonString());
            }
        }
        catch { }
        return body;
    }

    private static readonly HashSet<string> HopByHop = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization",
        "TE", "Trailer", "Transfer-Encoding", "Upgrade", "Host",
        "Content-Length", "Accept-Encoding",
    };

    private static void CopyRequestHeaders(HttpContext context, HttpRequestMessage request)
    {
        foreach (var header in context.Request.Headers)
        {
            if (HopByHop.Contains(header.Key)) continue;
            if (header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)) continue;
            if (header.Key.Equals("x-api-key", StringComparison.OrdinalIgnoreCase)) continue;
            if (header.Key.Equals("api-key", StringComparison.OrdinalIgnoreCase)) continue;
            if (header.Key.Equals("Origin", StringComparison.OrdinalIgnoreCase)) continue;
            request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
        }
    }

    private static void CopyResponseHeaders(HttpResponseMessage response, HttpResponse httpResponse)
    {
        foreach (var header in response.Headers)
        {
            if (HopByHop.Contains(header.Key)) continue;
            if (header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
            httpResponse.Headers[header.Key] = header.Value.ToArray();
        }
        foreach (var header in response.Content.Headers)
        {
            if (HopByHop.Contains(header.Key)) continue;
            if (header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
            httpResponse.Headers[header.Key] = header.Value.ToArray();
        }
        if (response.Content.Headers.ContentLength.HasValue)
            httpResponse.ContentLength = response.Content.Headers.ContentLength;
        httpResponse.Headers.Remove("Access-Control-Allow-Origin");
        httpResponse.Headers.Remove("Server");
    }

    private static async Task RejectAsync(HttpContext context, int status, string code)
    {
        if (context.Response.HasStarted) return;
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync("{\"error\":\"" + code + "\"}");
    }

    public async Task StopAsync()
    {
        if (_app == null) return;
        try { await _app.StopAsync(TimeSpan.FromSeconds(3)); } catch { }
        try { await _app.DisposeAsync(); } catch { }
        _app = null;
        Running = false;
        Log.Info("Gateway stopped.");
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private sealed class BoundedTee
    {
        private readonly int _max;
        private readonly MemoryStream _buffer = new();

        public BoundedTee(int max) => _max = max;

        public void Append(ReadOnlySpan<byte> data)
        {
            if (data.Length >= _max)
            {
                _buffer.SetLength(0);
                _buffer.Write(data[^_max..]);
                return;
            }
            if (_buffer.Length + data.Length > _max)
            {
                int drop = (int)(_buffer.Length + data.Length - _max);
                byte[] existing = _buffer.ToArray();
                _buffer.SetLength(0);
                _buffer.Write(existing, drop, existing.Length - drop);
            }
            _buffer.Write(data);
        }

        public string GetText() => Encoding.UTF8.GetString(_buffer.ToArray());
    }
}
