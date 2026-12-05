using System;
using System.IO;
using System.Security.Claims;
using System.Text.Json;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Services.Analytics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace JASIntWeb.Endpoints;

public sealed class AnalyticsPayload
{
    public string? EventName { get; set; }
    public string? EventId { get; set; }
    public string? Detail { get; set; }
    public string? Vid { get; set; }
    public string? Sid { get; set; }
    public string? Path { get; set; }
    public string? Title { get; set; }
    public string? Referrer { get; set; }
    public string? UtmSource { get; set; }
    public string? UtmMedium { get; set; }
    public string? UtmCampaign { get; set; }
    public string? Fbclid { get; set; }
    public int Duration { get; set; }
    public bool IsUnload { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("is_unload")]
    public bool LegacyIsUnload { get; set; }
}

public static class AnalyticsEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    extension (IEndpointRouteBuilder endpoints)
    {
        public IEndpointRouteBuilder MapAnalyticsEndpoints()
        {
        var group = endpoints.MapGroup("/api/analytics");

        group.MapPost("/collect", async (
            HttpContext context,
            IVisitorAnalyticsQueue queue, AppDbContext db) =>
        {
            var userAgent = context.Request.Headers.UserAgent.ToString();

            // 1. Fast Bot & Crawler Filter (Googlebot, Bing, Meta crawler, uptime bots, etc.)
            if (UserAgentParser.IsBot(userAgent))
            {
                return Results.NoContent();
            }

            if (context.Request.Cookies["jas_cookie_consent"] == "essential") return Results.NoContent();
            if (context.Request.Headers.Origin.Count > 0 &&
                (!Uri.TryCreate(context.Request.Headers.Origin.ToString(), UriKind.Absolute, out var origin)
                 || !string.Equals(origin.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
                return Results.NoContent();
            AnalyticsPayload? payload;
            try
            {
                using var reader = new StreamReader(context.Request.Body);
                var buffer = new char[16385];
                var length = 0;
                while (length < buffer.Length)
                {
                    var read = await reader.ReadAsync(buffer.AsMemory(length), context.RequestAborted);
                    if (read == 0) break;
                    length += read;
                }
                if (length > 16384) return Results.NoContent();
                payload = JsonSerializer.Deserialize<AnalyticsPayload>(buffer.AsSpan(0, length), JsonOptions);
            }
            catch (JsonException) { return Results.NoContent(); }
            if (payload is null || string.IsNullOrWhiteSpace(payload.Vid) || payload.Vid.Length > 100
                || string.IsNullOrWhiteSpace(payload.Sid) || payload.Sid.Length > 100) return Results.NoContent();
            var eventName = payload.EventName ?? (payload.IsUnload || payload.LegacyIsUnload ? "heartbeat" : "page_view");
            if (eventName is not ("page_view" or "heartbeat" or "cart_view" or "cart_update" or "checkout_start"
                or "checkout_submit" or "checkout_error" or "outbound_click")) return Results.NoContent();
            var path = SafePath(payload.Path);
            if (path is null) return Results.NoContent();
            var eventId = payload.EventId is { Length: > 0 and <= 100 } ? payload.EventId : null;
            if (eventName == "heartbeat" && eventId is null) return Results.NoContent();
            var detail = eventName == "checkout_error" && payload.Detail is
                ("payment_phone_invalid" or "payment_reference_invalid" or "advance_required" or "coupon_payment_mismatch"
                 or "checkout_rejected" or "network_error" or "delivery_details_invalid") ? payload.Detail : null;
            if (eventName == "outbound_click") detail = UserAgentParser.ExtractDomain(payload.Detail);
            string? snapshot = null;
            if (eventName is "page_view" or "cart_view" or "cart_update" or "checkout_start" or "checkout_submit")
            {
                var token = Guid.TryParse(context.Request.Cookies[CartEndpoints.CartCookieName], out var parsed) ? parsed : Guid.Empty;
                var customerId = ShoppingService.UserId(context.User);
                if (token != Guid.Empty || customerId.HasValue)
                {
                    var cart = await db.Carts.AsNoTracking().Where(c => c.Status == CartStatus.Active &&
                        ((token != Guid.Empty && c.Token == token) || (customerId.HasValue && c.UserId == customerId)))
                        .OrderByDescending(c => c.LastActivityAt).Select(c => new { c.Id }).FirstOrDefaultAsync();
                    if (cart is not null)
                    {
                        var lines = await db.CartItems.AsNoTracking().Where(i => i.CartId == cart.Id).OrderBy(i => i.Id).Take(50)
                            .Select(i => new { Name = i.ProductVariant!.Product!.Name, i.ProductVariantId, i.Quantity }).ToListAsync();
                        snapshot = string.Join("\n", lines.Select(i => $"{i.Name} (variant #{i.ProductVariantId}) × {i.Quantity}"));
                        if (snapshot.Length > 8000) snapshot = snapshot[..8000];
                        if (snapshot.Length == 0) snapshot = "Cart empty";
                    }
                }
            }

            // 4. Client IP & Anonymization
            var rawIp = GetClientIp(context);
            var anonymizedIp = UserAgentParser.AnonymizeIp(rawIp);

            // 5. Geo Headers (Cloudflare / Reverse Proxy)
            var (city, country) = ResolveProxyGeo(context.Request.Headers);

            // 6. Device & User Agent Parsing
            var (deviceType, browser, os) = UserAgentParser.Parse(userAgent);
            var referrerDomain = UserAgentParser.ExtractDomain(payload.Referrer);

            int? userId = null;
            if (context.User.Identity?.IsAuthenticated == true)
            {
                userId = ShoppingService.UserId(context.User);
            }

            var log = new VisitorLog
            {
                EventName = eventName, EventId = eventId, Detail = detail, CartSnapshot = snapshot,
                VisitorId = string.IsNullOrWhiteSpace(payload.Vid) ? Guid.NewGuid().ToString("N") : payload.Vid.Trim(),
                SessionId = string.IsNullOrWhiteSpace(payload.Sid) ? Guid.NewGuid().ToString("N") : payload.Sid.Trim(),
                UserId = userId,
                Path = path,
                Title = path == "/order/[private]" || string.IsNullOrWhiteSpace(payload.Title) ? null : payload.Title[..Math.Min(200, payload.Title.Length)],
                Referrer = referrerDomain,
                ReferrerDomain = referrerDomain,
                IpAddress = anonymizedIp,
                City = city,
                Country = country,
                RawLookupIp = (string.IsNullOrWhiteSpace(city) || string.IsNullOrWhiteSpace(country)) ? rawIp : null,
                DeviceType = deviceType,
                Browser = browser,
                OperatingSystem = os,
                UserAgent = userAgent.Length > 500 ? userAgent[..500] : userAgent,
                UtmSource = string.IsNullOrWhiteSpace(payload.UtmSource) ? null : payload.UtmSource.Trim()[..Math.Min(200, payload.UtmSource.Trim().Length)],
                UtmMedium = string.IsNullOrWhiteSpace(payload.UtmMedium) ? null : payload.UtmMedium.Trim()[..Math.Min(200, payload.UtmMedium.Trim().Length)],
                UtmCampaign = string.IsNullOrWhiteSpace(payload.UtmCampaign) ? null : payload.UtmCampaign.Trim()[..Math.Min(200, payload.UtmCampaign.Trim().Length)],
                Fbclid = string.IsNullOrWhiteSpace(payload.Fbclid) ? null : payload.Fbclid.Trim()[..Math.Min(500, payload.Fbclid.Trim().Length)],
                DurationSeconds = Math.Clamp(payload.Duration, 0, 86400),
                Timestamp = DateTimeOffset.UtcNow,
                IsBounce = true
            };

            await queue.EnqueueAsync(log);

            return Results.NoContent();
        }).DisableAntiforgery();

        return endpoints;
    }
    }

    public static string? SafePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "/";
        var path = value.Split('?', '#')[0];
        if (!path.StartsWith('/') || path.StartsWith("//") || path.Length > 500 || path.Contains('\\')
            || path.StartsWith("/admin", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)) return null;
        if (path.StartsWith("/order/", StringComparison.OrdinalIgnoreCase)) return "/order/[private]";
        if (path.StartsWith("/account", StringComparison.OrdinalIgnoreCase)) return "/account";
        return path;
    }

    private static string GetClientIp(HttpContext httpContext)
    {
        if (httpContext.Request.Headers.TryGetValue("CF-Connecting-IP", out var cfIp) && !string.IsNullOrWhiteSpace(cfIp))
        {
            return cfIp.ToString().Trim();
        }

        if (httpContext.Request.Headers.TryGetValue("X-Forwarded-For", out var fwdIp) && !string.IsNullOrWhiteSpace(fwdIp))
        {
            var first = fwdIp.ToString().Split(',')[0].Trim();
            if (!string.IsNullOrEmpty(first)) return first;
        }

        if (httpContext.Request.Headers.TryGetValue("X-Real-IP", out var realIp) && !string.IsNullOrWhiteSpace(realIp))
        {
            return realIp.ToString().Trim();
        }

        return httpContext.Connection.RemoteIpAddress?.ToString() ?? "127.0.0.1";
    }

    public static (string? City, string? Country) ResolveProxyGeo(IHeaderDictionary headers)
    {
        string? city = null;
        foreach (var headerName in new[] { "CF-IPCity", "X-Vercel-IP-City", "CloudFront-Viewer-City", "X-Geo-City", "X-City" })
        {
            if (headers.TryGetValue(headerName, out var raw) && !string.IsNullOrWhiteSpace(raw))
            {
                city = IpGeolocationService.NormalizeLocationPart(raw.ToString());
                if (city is not null) break;
            }
        }

        string? country = null;
        foreach (var headerName in new[] { "CF-IPCountry", "X-Vercel-IP-Country", "CloudFront-Viewer-Country", "X-Geo-Country" })
        {
            if (headers.TryGetValue(headerName, out var raw) && !string.IsNullOrWhiteSpace(raw))
            {
                country = IpGeolocationService.NormalizeCountryCode(raw.ToString());
                if (country is not null) break;
            }
        }

        return (city, country);
    }
}
