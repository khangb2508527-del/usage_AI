using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace AiUsage.Gateway;

public static class GatewaySecurity
{
    public static bool IsLoopback(IPAddress? address) =>
        address != null && (IPAddress.IsLoopback(address) ||
                            address.Equals(IPAddress.IPv6Loopback));

    public static bool IsAllowedHost(HostString host, int port)
    {
        string name = (host.Host ?? "").Trim().ToLowerInvariant();
        if (name is not ("127.0.0.1" or "localhost" or "::1" or "[::1]")) return false;
        if (host.Port.HasValue && host.Port.Value != port) return false;
        return true;
    }

    public static bool HasOrigin(IHeaderDictionary headers) =>
        headers.TryGetValue("Origin", out var value) && !string.IsNullOrWhiteSpace(value.ToString());

    public static string? ExtractToken(IHeaderDictionary headers)
    {
        if (headers.TryGetValue("Authorization", out var auth))
        {
            string value = auth.ToString().Trim();
            if (value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                return value[7..].Trim();
            return value;
        }
        if (headers.TryGetValue("x-api-key", out var xkey)) return xkey.ToString().Trim();
        if (headers.TryGetValue("api-key", out var key)) return key.ToString().Trim();
        return null;
    }

    public static bool TokenMatches(string? provided, string expected)
    {
        if (string.IsNullOrEmpty(provided) || string.IsNullOrEmpty(expected)) return false;
        byte[] a = Encoding.UTF8.GetBytes(provided);
        byte[] b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    public static string NewLocalToken()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
