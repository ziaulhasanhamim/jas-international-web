using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace JASIntWeb.Services.Analytics;

/// <summary>
/// Resolves city and country from public visitor IPs using an in-memory cache so
/// analytics tracking never blocks requests and never persists raw IPs.
/// </summary>
public sealed class IpGeolocationService : IIpGeolocationService
{
    private const int MaxCacheEntries = 4096;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromHours(12);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<IpGeolocationService> _logger;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);

    public IpGeolocationService(IHttpClientFactory httpClientFactory, ILogger<IpGeolocationService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<GeoLocationResult?> ResolveAsync(string? ipAddress, CancellationToken ct = default)
    {
        if (!TryNormalizePublicIp(ipAddress, out var normalizedIp))
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        if (_cache.TryGetValue(normalizedIp, out var cached) && cached.ExpiresAt > now)
        {
            return cached.Result;
        }

        GeoLocationResult? resolved = null;
        try
        {
            var client = _httpClientFactory.CreateClient("GeoIP");
            resolved = await QueryIpApiAsync(client, normalizedIp, ct)
                ?? await QueryIpWhoIsAsync(client, normalizedIp, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "GeoIP lookup failed cleanly for anonymized request.");
        }

        if (_cache.Count >= MaxCacheEntries)
        {
            _cache.Clear();
        }

        _cache[normalizedIp] = new CacheEntry(resolved, now.Add(resolved is null ? TimeSpan.FromMinutes(15) : CacheDuration));
        return resolved;
    }

    public static bool TryNormalizePublicIp(string? rawIp, out string normalizedIp)
    {
        normalizedIp = string.Empty;
        if (string.IsNullOrWhiteSpace(rawIp))
        {
            return false;
        }

        var candidate = rawIp.Trim();
        // Handle "ip:port" if forwarded by proxies without stripping port
        if (candidate.Count(c => c == ':') == 1 && candidate.Contains('.'))
        {
            candidate = candidate[..candidate.IndexOf(':')];
        }

        if (!IPAddress.TryParse(candidate, out var parsed))
        {
            return false;
        }

        if (parsed.IsIPv4MappedToIPv6)
        {
            parsed = parsed.MapToIPv4();
        }

        if (!IsPublicRoutableIp(parsed))
        {
            return false;
        }

        normalizedIp = parsed.ToString();
        return true;
    }

    public static bool IsPublicRoutableIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip))
        {
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = ip.GetAddressBytes();
            return bytes[0] switch
            {
                0 => false, // "This" network (0.0.0.0/8)
                10 => false, // RFC 1918 private
                100 when bytes[1] >= 64 && bytes[1] <= 127 => false, // CGNAT (100.64.0.0/10)
                127 => false, // Loopback
                169 when bytes[1] == 254 => false, // Link-local
                172 when bytes[1] >= 16 && bytes[1] <= 31 => false, // RFC 1918 private
                192 when bytes[1] == 0 && bytes[2] == 0 => false, // IETF protocol assignments
                192 when bytes[1] == 168 => false, // RFC 1918 private
                198 when bytes[1] is 18 or 19 => false, // Benchmarking
                >= 224 => false, // Multicast & reserved
                _ => true
            };
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.Equals(IPAddress.IPv6Any) || ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6SiteLocal)
            {
                return false;
            }

            var bytes = ip.GetAddressBytes();
            // Unique local addresses fc00::/7 (fc00..fdff)
            if ((bytes[0] & 0xFE) == 0xFC)
            {
                return false;
            }

            return true;
        }

        return false;
    }

    private static async Task<GeoLocationResult?> QueryIpApiAsync(HttpClient client, string ip, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(1500));

        try
        {
            var payload = await client.GetFromJsonAsync<IpApiResponse>(
                $"http://ip-api.com/json/{Uri.EscapeDataString(ip)}?fields=status,countryCode,city",
                cts.Token);

            if (payload is not null && string.Equals(payload.Status, "success", StringComparison.OrdinalIgnoreCase))
            {
                return NormalizeResult(payload.City, payload.CountryCode);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Timeout fallback handled cleanly by caller
        }
        catch
        {
            // Fall through to secondary provider
        }

        return null;
    }

    private static async Task<GeoLocationResult?> QueryIpWhoIsAsync(HttpClient client, string ip, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(1500));

        try
        {
            var payload = await client.GetFromJsonAsync<IpWhoIsResponse>(
                $"https://ipwho.is/{Uri.EscapeDataString(ip)}",
                cts.Token);

            if (payload is not null && payload.Success)
            {
                return NormalizeResult(payload.City, payload.CountryCode);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Timeout ignored gracefully
        }
        catch
        {
            // Provider unavailable
        }

        return null;
    }

    public static GeoLocationResult? NormalizeResult(string? rawCity, string? rawCountry)
    {
        var city = NormalizeLocationPart(rawCity, 100);
        var country = NormalizeCountryCode(rawCountry);
        if (city is null && country is null)
        {
            return null;
        }

        return new GeoLocationResult(city, country);
    }

    public static string? NormalizeLocationPart(string? value, int maxLength = 100)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var decoded = Uri.UnescapeDataString(value.Trim());
        if (string.IsNullOrWhiteSpace(decoded)
            || decoded.Equals("Unknown", StringComparison.OrdinalIgnoreCase)
            || decoded.Equals("(not set)", StringComparison.OrdinalIgnoreCase)
            || decoded.Equals("XX", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return decoded.Length > maxLength ? decoded[..maxLength] : decoded;
    }

    public static string? NormalizeCountryCode(string? value)
    {
        var cleaned = NormalizeLocationPart(value, 10);
        if (cleaned is null || cleaned.Equals("T1", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return cleaned.ToUpperInvariant();
    }

    private sealed record CacheEntry(GeoLocationResult? Result, DateTimeOffset ExpiresAt);

    private sealed class IpApiResponse
    {
        [JsonPropertyName("status")]
        public string? Status { get; set; }

        [JsonPropertyName("city")]
        public string? City { get; set; }

        [JsonPropertyName("countryCode")]
        public string? CountryCode { get; set; }
    }

    private sealed class IpWhoIsResponse
    {
        [JsonPropertyName("success")]
        public bool Success { get; set; }

        [JsonPropertyName("city")]
        public string? City { get; set; }

        [JsonPropertyName("country_code")]
        public string? CountryCode { get; set; }
    }
}
