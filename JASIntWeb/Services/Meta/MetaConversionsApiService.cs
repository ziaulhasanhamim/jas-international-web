using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using JASIntWeb.Client.Dtos;
using JASIntWeb.Endpoints;
using JASIntWeb.Middleware;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services.Analytics;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace JASIntWeb.Services.Meta;

public sealed partial class MetaConversionsApiService(
    IHttpClientFactory httpClientFactory,
    IConfiguration config,
    DeliverySettingsService deliverySettingsService,
    IMetaCapiQueue queue,
    ILogger<MetaConversionsApiService> logger,
    IServiceScopeFactory? scopeFactory = null) : IMetaConversionsApiService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public async Task<MetaAdsConfig> GetEffectiveConfigAsync()
    {
        string? pixelId = null;
        string? accessToken = null;
        string? testEventCode = null;
        var enabled = true;

        try
        {
            var dbSettings = await deliverySettingsService.GetSettingsAsync();
            pixelId = dbSettings.MetaPixelId;
            accessToken = dbSettings.MetaAccessToken;
            testEventCode = dbSettings.MetaTestEventCode;
            enabled = dbSettings.MetaTrackingEnabled;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not fetch Meta Ads settings from database, falling back to configuration.");
        }

        pixelId = string.IsNullOrWhiteSpace(pixelId)
            ? (config["Meta:PixelId"] ?? config["META_PIXEL_ID"])
            : pixelId;

        accessToken = string.IsNullOrWhiteSpace(accessToken)
            ? (config["Meta:AccessToken"] ?? config["META_ACCESS_TOKEN"])
            : accessToken;

        testEventCode = string.IsNullOrWhiteSpace(testEventCode)
            ? (config["Meta:TestEventCode"] ?? config["META_TEST_EVENT_CODE"])
            : testEventCode;

        var isConfigured = !string.IsNullOrWhiteSpace(pixelId) && !string.IsNullOrWhiteSpace(accessToken);

        return new MetaAdsConfig(pixelId?.Trim(), accessToken?.Trim(), testEventCode?.Trim(), enabled, isConfigured);
    }

    public async Task<bool> SendPurchaseEventAsync(Order order, CheckoutRequest? request = null, HttpContext? httpContext = null, CancellationToken ct = default)
    {
        return await EnqueuePurchaseEventAsync(order, request, httpContext);
    }

    private static bool HasMarketingConsent(HttpContext? httpContext)
    {
        if (httpContext == null) return true;
        return httpContext.Request.Cookies["jas_cookie_consent"] != "essential";
    }

    public static string? ExtractFbclidFromFbc(string? fbc) => MetaClickId.Extract(fbc);

    public static string? BuildFbc(string? fbclid, DateTimeOffset? clickTime = null) => MetaClickId.Build(fbclid, clickTime);

    public static (string? Fbp, string? Fbc, string? Fbclid) ResolveAttributionIdentifiers(HttpContext? httpContext)
    {
        if (httpContext is null || !HasMarketingConsent(httpContext)) return (null, null, null);

        var request = httpContext.Request;
        if (httpContext.Items[MetaAttributionMiddleware.AttributionItemKey] is MetaAttributionDto attr)
            return (attr.Fbp, attr.Fbc, MetaClickId.Extract(attr.Fbc));

        var fbp = request.Cookies[MetaAttributionMiddleware.FbpCookieName];
        var fbc = MetaClickId.ValidateFbc(request.Cookies[MetaAttributionMiddleware.FbcCookieName]);
        if ((fbp is null || fbc is null) && request.Cookies[MetaAttributionMiddleware.AttributionCookieName] is { } raw)
        {
            try
            {
                var stored = JsonSerializer.Deserialize<MetaAttributionDto>(raw, MetaAttributionMiddleware.CookieJsonOptions);
                fbp ??= stored?.Fbp;
                fbc ??= MetaClickId.ValidatePair(stored?.Fbc, stored?.Fbclid);
            }
            catch (JsonException)
            {
                // Ignore malformed client attribution.
            }
        }

        fbc = MetaClickId.ResolveLanding(fbc, request.Query);
        return (fbp, fbc, MetaClickId.Extract(fbc));
    }

    [GeneratedRegex(@"(HeadlessChrome|curl/|python-requests|Go-http-client|AdsBot-Google|Discordbot|Slackbot|Wget/|PostmanRuntime|Playwright|Puppeteer|Bytespider|PetalBot|AhrefsBot|SemrushBot|GPTBot|ClaudeBot|YandexBot|Applebot|WhatsApp/|TelegramBot)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ExtraBotRegex();

    public static bool IsBotUserAgent(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return false;
        return UserAgentParser.IsBot(userAgent) || ExtraBotRegex().IsMatch(userAgent);
    }

    public static bool IsPrefetchRequest(HttpContext? context)
    {
        if (context is null) return false;
        return ContainsPrefetchToken(context.Request.Headers["Sec-Purpose"])
            || ContainsPrefetchToken(context.Request.Headers["Purpose"])
            || ContainsPrefetchToken(context.Request.Headers["X-Purpose"]);

        static bool ContainsPrefetchToken(string? header) =>
            !string.IsNullOrWhiteSpace(header)
            && (header.Contains("prefetch", StringComparison.OrdinalIgnoreCase)
                || header.Contains("preview", StringComparison.OrdinalIgnoreCase));
    }

    public static MetaUserData ExtractUserDataInternal(HttpContext? httpContext, CheckoutRequest? request = null) =>
        ExtractUserData(httpContext, request);

    private static string? ResolveExternalId(HttpContext? httpContext, CheckoutRequest? request = null)
    {
        var rawUserId = httpContext?.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!string.IsNullOrWhiteSpace(rawUserId))
        {
            return rawUserId.Trim();
        }

        if (httpContext?.Items[MetaAttributionMiddleware.VisitorIdItemKey] is string itemVid && !string.IsNullOrWhiteSpace(itemVid))
        {
            return itemVid.Trim();
        }

        if (httpContext != null &&
            httpContext.Request.Cookies.TryGetValue(MetaAttributionMiddleware.VisitorCookieName, out var cookieVid) &&
            !string.IsNullOrWhiteSpace(cookieVid))
        {
            return cookieVid.Trim();
        }

        if (!string.IsNullOrWhiteSpace(request?.ExternalId))
        {
            return request.ExternalId.Trim();
        }

        return null;
    }

    private static MetaUserData ExtractUserData(HttpContext? httpContext, CheckoutRequest? request = null)
    {
        string? clientIp = null;
        string? userAgent = null;
        string? proxyCity = null;
        string? proxyCountry = null;

        var (fbp, fbc, _) = ResolveAttributionIdentifiers(httpContext);
        var externalId = ResolveExternalId(httpContext, request);

        if (httpContext != null)
        {
            clientIp = (httpContext.Items[MetaAttributionMiddleware.ClientIpItemKey] as string)
                ?? ResolveClientIp(httpContext);
            userAgent = (httpContext.Items[MetaAttributionMiddleware.ClientUserAgentItemKey] as string)
                ?? httpContext.Request.Headers.UserAgent.ToString();
            (proxyCity, proxyCountry) = AnalyticsEndpoints.ResolveProxyGeo(httpContext.Request.Headers);
        }

        if (request != null)
        {
            if (string.IsNullOrWhiteSpace(fbp) && !string.IsNullOrWhiteSpace(request.Fbp)) fbp = request.Fbp.Trim();
            if (httpContext?.Request.Query.ContainsKey("fbclid") != true)
                fbc ??= MetaClickId.ValidatePair(request.Fbc, request.Fbclid);
        }

        return new MetaUserData
        {
            City = proxyCity,
            ClientIpAddress = string.IsNullOrWhiteSpace(clientIp) ? null : clientIp,
            ClientUserAgent = string.IsNullOrWhiteSpace(userAgent) ? null : userAgent,
            Fbp = fbp,
            Fbc = fbc,
            ExternalId = externalId,
            Country = proxyCountry ?? "BD"
        };
    }

    private async Task<MetaUserData> EnrichWithAuthenticatedUserAsync(MetaUserData baseData, int? authenticatedUserId)
    {
        if (!authenticatedUserId.HasValue || authenticatedUserId.Value <= 0 || scopeFactory is null)
        {
            return baseData;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.AsNoTracking()
                .Where(u => u.Id == authenticatedUserId.Value)
                .Select(u => new { u.Email, u.PhoneNumber })
                .FirstOrDefaultAsync();
            var address = await db.DeliveryAddresses.AsNoTracking()
                .Where(a => a.CustomerId == authenticatedUserId.Value)
                .OrderByDescending(a => a.Id)
                .Select(a => new { a.CustomerName, a.PhoneNumber, a.Email, a.City, a.District, a.Division })
                .FirstOrDefaultAsync();

            if (user is null && address is null) return baseData;

            var (firstName, lastName) = SplitName(address?.CustomerName ?? "");
            return new MetaUserData
            {
                Email = !string.IsNullOrWhiteSpace(user?.Email) ? user.Email : address?.Email,
                Phone = !string.IsNullOrWhiteSpace(user?.PhoneNumber) ? user.PhoneNumber : address?.PhoneNumber,
                FirstName = string.IsNullOrWhiteSpace(firstName) ? baseData.FirstName : firstName,
                LastName = string.IsNullOrWhiteSpace(lastName) ? baseData.LastName : lastName,
                City = !string.IsNullOrWhiteSpace(address?.City) ? address.City : (!string.IsNullOrWhiteSpace(address?.District) ? address.District : baseData.City),
                State = !string.IsNullOrWhiteSpace(address?.Division) ? address.Division : baseData.State,
                Country = baseData.Country ?? "BD",
                ClientIpAddress = baseData.ClientIpAddress,
                ClientUserAgent = baseData.ClientUserAgent,
                Fbp = baseData.Fbp,
                Fbc = baseData.Fbc,
                ExternalId = baseData.ExternalId ?? authenticatedUserId.Value.ToString()
            };
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Skipped authenticated user enrichment for Meta CAPI UserId {UserId}", authenticatedUserId);
            return baseData;
        }
    }

    private static bool TryCaptureBrowserContext(
        HttpContext? httpContext,
        bool includeQueryString,
        string fallbackUrl,
        out MetaUserData userData,
        out int? authUserId,
        out string eventSourceUrl)
    {
        if (!HasMarketingConsent(httpContext))
        {
            userData = default!;
            authUserId = null;
            eventSourceUrl = fallbackUrl;
            return false;
        }

        if (httpContext != null && (HttpMethods.IsHead(httpContext.Request.Method) || HttpMethods.IsOptions(httpContext.Request.Method) || IsPrefetchRequest(httpContext)))
        {
            userData = default!;
            authUserId = null;
            eventSourceUrl = fallbackUrl;
            return false;
        }

        // Snapshot HttpContext synchronously before any await so Kestrel request recycling cannot drop IP/cookies
        userData = ExtractUserData(httpContext);
        if ((httpContext != null && string.IsNullOrWhiteSpace(userData.ClientUserAgent)) || IsBotUserAgent(userData.ClientUserAgent))
        {
            authUserId = null;
            eventSourceUrl = fallbackUrl;
            return false;
        }

        authUserId = httpContext?.User is not null ? ShoppingService.UserId(httpContext.User) : null;
        eventSourceUrl = httpContext != null
            ? (includeQueryString
                ? $"{httpContext.Request.Scheme}://{httpContext.Request.Host}{httpContext.Request.Path}{httpContext.Request.QueryString}"
                : $"{httpContext.Request.Scheme}://{httpContext.Request.Host}{httpContext.Request.Path}")
            : fallbackUrl;
        return true;
    }

    public async Task<bool> EnqueueViewContentEventAsync(
        string sku,
        string productName,
        string? categoryName,
        decimal price,
        string eventId,
        HttpContext? httpContext = null)
    {
        if (!TryCaptureBrowserContext(httpContext, includeQueryString: true, "https://www.jasinternational.com.bd", out var userData, out var authUserId, out var eventSourceUrl))
        {
            return false;
        }

        try
        {
            var config = await GetEffectiveConfigAsync();
            if (!config.Enabled || !config.IsConfigured) return false;

            userData = await EnrichWithAuthenticatedUserAsync(userData, authUserId);
            var normalizedSku = sku.Trim().ToUpperInvariant();

            var customData = new MetaCustomData
            {
                Value = price,
                Currency = "BDT",
                ContentType = "product",
                ContentName = productName,
                ContentCategory = categoryName,
                ContentIds = [normalizedSku],
                Contents =
                [
                    new MetaContentItem
                    {
                        Id = normalizedSku,
                        Title = productName,
                        Quantity = 1,
                        ItemPrice = price
                    }
                ]
            };

            var payload = new MetaCapiEventPayload
            {
                EventName = "ViewContent",
                EventId = eventId,
                EventSourceUrl = eventSourceUrl,
                EventTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                UserData = userData,
                CustomData = customData
            };

            await queue.EnqueueAsync(payload);
            logger.LogDebug("Enqueued Meta CAPI ViewContent event for SKU {Sku} (EventId: {EventId})", normalizedSku, eventId);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to enqueue Meta CAPI ViewContent event for SKU {Sku}", sku);
            return false;
        }
    }

    public async Task<bool> EnqueueAddToCartEventAsync(
        string sku,
        string productName,
        string? categoryName,
        decimal price,
        int quantity,
        string eventId,
        HttpContext? httpContext = null)
    {
        if (!TryCaptureBrowserContext(httpContext, includeQueryString: false, "https://www.jasinternational.com.bd", out var userData, out var authUserId, out var eventSourceUrl))
        {
            return false;
        }

        try
        {
            var config = await GetEffectiveConfigAsync();
            if (!config.Enabled || !config.IsConfigured) return false;

            userData = await EnrichWithAuthenticatedUserAsync(userData, authUserId);
            var normalizedSku = sku.Trim().ToUpperInvariant();
            var qty = Math.Max(1, quantity);

            var customData = new MetaCustomData
            {
                Value = price * qty,
                Currency = "BDT",
                ContentType = "product",
                ContentName = productName,
                ContentCategory = categoryName,
                NumItems = qty,
                ContentIds = [normalizedSku],
                Contents =
                [
                    new MetaContentItem
                    {
                        Id = normalizedSku,
                        Title = productName,
                        Quantity = qty,
                        ItemPrice = price
                    }
                ]
            };

            var payload = new MetaCapiEventPayload
            {
                EventName = "AddToCart",
                EventId = eventId,
                EventSourceUrl = eventSourceUrl,
                EventTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                UserData = userData,
                CustomData = customData
            };

            await queue.EnqueueAsync(payload);
            logger.LogDebug("Enqueued Meta CAPI AddToCart event for SKU {Sku} (EventId: {EventId})", normalizedSku, eventId);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to enqueue Meta CAPI AddToCart event for SKU {Sku}", sku);
            return false;
        }
    }

    public async Task<bool> EnqueueInitiateCheckoutEventAsync(
        CartDto cart,
        string eventId,
        HttpContext? httpContext = null)
    {
        if (!TryCaptureBrowserContext(httpContext, includeQueryString: false, "https://www.jasinternational.com.bd/checkout", out var userData, out var authUserId, out var eventSourceUrl))
        {
            return false;
        }
        eventSourceUrl = httpContext != null
            ? $"{httpContext.Request.Scheme}://{httpContext.Request.Host}/checkout"
            : "https://www.jasinternational.com.bd/checkout";

        try
        {
            var config = await GetEffectiveConfigAsync();
            if (!config.Enabled || !config.IsConfigured) return false;

            userData = await EnrichWithAuthenticatedUserAsync(userData, authUserId);

            var items = cart.Items.Select(i => new MetaContentItem
            {
                Id = (!string.IsNullOrWhiteSpace(i.Sku) ? i.Sku : $"V{i.VariantId}").Trim().ToUpperInvariant(),
                Title = $"{i.Name} ({i.Variant})",
                Quantity = i.Quantity,
                ItemPrice = i.Price
            }).ToList();

            var customData = new MetaCustomData
            {
                Value = cart.Subtotal,
                Currency = "BDT",
                ContentType = "product",
                NumItems = cart.ItemCount,
                ContentIds = [.. items.Select(i => i.Id)],
                Contents = items
            };

            var payload = new MetaCapiEventPayload
            {
                EventName = "InitiateCheckout",
                EventId = eventId,
                EventSourceUrl = eventSourceUrl,
                EventTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                UserData = userData,
                CustomData = customData
            };

            await queue.EnqueueAsync(payload);
            logger.LogDebug("Enqueued Meta CAPI InitiateCheckout event (EventId: {EventId})", eventId);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to enqueue Meta CAPI InitiateCheckout event");
            return false;
        }
    }

    public Task<bool> EnqueuePurchaseEventAsync(Order order, CheckoutRequest? request = null, HttpContext? httpContext = null)
    {
        if (order.Status != OrderStatus.Processing || order.MetaPurchaseSent) return Task.FromResult(false);
        return EnqueueOrderEventAsync(order, "Purchase", order.PublicToken.ToString(), request, httpContext);
    }

    public Task<bool> EnqueueOrderPlacedEventAsync(Order order, CheckoutRequest? request = null, HttpContext? httpContext = null)
    {
        if (order.Status != OrderStatus.Pending) return Task.FromResult(false);
        return EnqueueOrderEventAsync(order, "OrderPlaced", $"placed_{order.PublicToken}", request, httpContext);
    }

    private async Task<bool> EnqueueOrderEventAsync(Order order, string eventName, string eventId, CheckoutRequest? request = null, HttpContext? httpContext = null)
    {
        if (!order.MarketingConsent || !HasMarketingConsent(httpContext)) return false;
        try
        {
            var eventSourceUrl = httpContext != null
                ? $"{httpContext.Request.Scheme}://{httpContext.Request.Host}/order/{order.PublicToken}"
                : $"https://www.jasinternational.com.bd/order/{order.PublicToken}";

            var customerName = order.DeliveryAddress?.CustomerName ?? request?.CustomerName ?? "";
            var (firstName, lastName) = SplitName(customerName);

            var email = order.DeliveryAddress?.Email ?? request?.Email;
            var phone = order.DeliveryAddress?.PhoneNumber ?? request?.PhoneNumber;
            var city = order.DeliveryAddress?.City ?? request?.City ?? order.DeliveryAddress?.District ?? request?.District;
            var state = order.DeliveryAddress?.Division ?? request?.Division;

            var userData = new MetaUserData
            {
                Email = email,
                Phone = phone,
                FirstName = firstName,
                LastName = lastName,
                City = city,
                State = state,
                Country = "BD",
                ClientIpAddress = order.ClientIpAddress,
                ClientUserAgent = order.ClientUserAgent,
                Fbp = order.Fbp,
                Fbc = MetaClickId.ValidatePair(order.Fbc, order.Fbclid),
                ExternalId = order.UserId.HasValue ? order.UserId.Value.ToString() : order.TrackingVisitorId
            };

            var items = order.Items?.Select(i => new MetaContentItem
            {
                Id = (!string.IsNullOrWhiteSpace(i.ProductVariant?.SKU)
                    ? i.ProductVariant.SKU
                    : (i.ProductVariantId > 0 ? $"V{i.ProductVariantId}" : i.ProductName)).Trim().ToUpperInvariant(),
                Title = $"{i.ProductName} ({i.VariantName})",
                Quantity = i.Quantity,
                ItemPrice = i.UnitPrice
            }).ToList() ?? [];

            var customData = new MetaCustomData
            {
                Value = order.Total,
                Currency = "BDT",
                ContentType = "product",
                OrderId = order.Id.ToString(),
                NumItems = order.Items?.Sum(i => i.Quantity) ?? 1,
                ContentIds = [.. items.Select(i => i.Id)],
                Contents = items
            };

            var payload = new MetaCapiEventPayload
            {
                EventName = eventName,
                EventId = eventId,
                EventSourceUrl = eventSourceUrl,
                EventTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                UserData = userData,
                CustomData = customData
            };

            await queue.EnqueueAsync(payload);
            logger.LogInformation("Enqueued Meta CAPI {EventName} event for Order #{OrderId} (EventId: {EventId})", eventName, order.Id, eventId);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to enqueue Meta CAPI {EventName} event for Order #{OrderId}", eventName, order.Id);
            return false;
        }
    }

    public async Task<bool> EnqueueDeliveredEventAsync(Order order, HttpContext? httpContext = null)
    {
        if (!order.MarketingConsent || order.Status != OrderStatus.Delivered) return false;
        try
        {
            var eventId = $"deliv_{order.PublicToken}";
            var customerName = order.DeliveryAddress?.CustomerName ?? "";
            var (firstName, lastName) = SplitName(customerName);

            var userData = new MetaUserData
            {
                Email = order.DeliveryAddress?.Email,
                Phone = order.DeliveryAddress?.PhoneNumber,
                FirstName = firstName,
                LastName = lastName,
                City = order.DeliveryAddress?.City ?? order.DeliveryAddress?.District,
                Country = "BD",
                ClientIpAddress = order.ClientIpAddress,
                ClientUserAgent = order.ClientUserAgent,
                Fbp = order.Fbp,
                Fbc = MetaClickId.ValidatePair(order.Fbc, order.Fbclid),
                ExternalId = order.UserId?.ToString()
            };

            var customData = new MetaCustomData
            {
                Value = order.Total,
                Currency = "BDT",
                ContentType = "product",
                OrderId = order.Id.ToString(),
                ContentName = "Order Delivered Confirmation"
            };

            var payload = new MetaCapiEventPayload
            {
                EventName = "OrderDelivered",
                EventId = eventId,
                EventSourceUrl = $"https://www.jasinternational.com.bd/checkout",
                EventTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                UserData = userData,
                CustomData = customData
            };

            await queue.EnqueueAsync(payload);
            logger.LogInformation("Enqueued Meta CAPI OrderDelivered event for Order #{OrderId}", order.Id);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to enqueue Meta CAPI OrderDelivered event for Order #{OrderId}", order.Id);
            return false;
        }
    }

    public async Task<bool> EnqueueCancelledEventAsync(Order order, HttpContext? httpContext = null)
    {
        if (!order.MarketingConsent || order.Status != OrderStatus.Cancelled) return false;
        try
        {
            var eventId = $"cancel_{order.PublicToken}";
            var customerName = order.DeliveryAddress?.CustomerName ?? "";
            var (firstName, lastName) = SplitName(customerName);

            var userData = new MetaUserData
            {
                Email = order.DeliveryAddress?.Email,
                Phone = order.DeliveryAddress?.PhoneNumber,
                FirstName = firstName,
                LastName = lastName,
                City = order.DeliveryAddress?.City ?? order.DeliveryAddress?.District,
                Country = "BD",
                ClientIpAddress = order.ClientIpAddress,
                ClientUserAgent = order.ClientUserAgent,
                Fbp = order.Fbp,
                Fbc = MetaClickId.ValidatePair(order.Fbc, order.Fbclid),
                ExternalId = order.UserId?.ToString()
            };

            var customData = new MetaCustomData
            {
                Value = order.Total,
                Currency = "BDT",
                ContentType = "product",
                OrderId = order.Id.ToString(),
                ContentName = "Order Cancelled"
            };

            var payload = new MetaCapiEventPayload
            {
                EventName = "OrderCancelled",
                EventId = eventId,
                EventSourceUrl = $"https://www.jasinternational.com.bd/checkout",
                EventTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                UserData = userData,
                CustomData = customData
            };

            await queue.EnqueueAsync(payload);
            logger.LogInformation("Enqueued Meta CAPI OrderCancelled event for Order #{OrderId}", order.Id);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to enqueue Meta CAPI OrderCancelled event for Order #{OrderId}", order.Id);
            return false;
        }
    }

    public async Task<bool> SendEventAsync(string eventName, string eventId, string? eventSourceUrl, MetaUserData userData, MetaCustomData? customData = null, CancellationToken ct = default)
    {
        var payload = new MetaCapiEventPayload
        {
            EventName = eventName,
            EventId = eventId,
            EventSourceUrl = eventSourceUrl,
            EventTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            UserData = userData,
            CustomData = customData
        };

        await queue.EnqueueAsync(payload);
        return true;
    }

    public async Task<(bool Success, string Message)> SendTestEventAsync(string pixelId, string accessToken, string? testEventCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(pixelId) || string.IsNullOrWhiteSpace(accessToken))
        {
            return (false, "Pixel ID and Access Token are required.");
        }

        var dummyUserData = new MetaUserData
        {
            Email = "test@jasinternational.com.bd",
            Phone = "01711465078",
            FirstName = "Test",
            LastName = "Customer",
            City = "Khulna",
            Country = "BD",
            ClientIpAddress = "103.230.104.1",
            ClientUserAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36"
        };

        var dummyCustomData = new MetaCustomData
        {
            Value = 1500m,
            Currency = "BDT",
            ContentType = "product",
            ContentName = "Meta CAPI Test Verification Event",
            OrderId = $"TEST-{Random.Shared.Next(1000, 9999)}"
        };

        var eventId = $"test_{Guid.NewGuid():N}";
        return await ExecuteSendDirectEventAsync(pixelId.Trim(), accessToken.Trim(), testEventCode?.Trim(), "TestEvent", eventId, "https://www.jasinternational.com.bd/admin/settings/meta-ads", dummyUserData, dummyCustomData, ct);
    }

    private async Task<(bool Success, string Message)> ExecuteSendDirectEventAsync(
        string pixelId,
        string accessToken,
        string? testEventCode,
        string eventName,
        string eventId,
        string? eventSourceUrl,
        MetaUserData userData,
        MetaCustomData? customData,
        CancellationToken ct)
    {
        try
        {
            var eventPayload = new Dictionary<string, object?>
            {
                ["event_name"] = eventName,
                ["event_time"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                ["event_id"] = eventId,
                ["event_source_url"] = eventSourceUrl ?? "https://www.jasinternational.com.bd",
                ["action_source"] = "website",
                ["user_data"] = FormatUserDataInternal(userData)
            };

            if (customData != null)
            {
                eventPayload["custom_data"] = FormatCustomDataInternal(customData);
            }

            var requestBody = new Dictionary<string, object?>
            {
                ["data"] = new[] { eventPayload }
            };

            if (!string.IsNullOrWhiteSpace(testEventCode))
            {
                requestBody["test_event_code"] = testEventCode.Trim();
            }

            var json = JsonSerializer.Serialize(requestBody, JsonOptions);
            using var client = httpClientFactory.CreateClient("MetaCAPI");

            var url = MetaAdsOptions.EventsUrl(config["Meta:ApiVersion"], pixelId, accessToken);
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };

            using var response = await client.SendAsync(request, ct);
            var responseContent = await response.Content.ReadAsStringAsync(ct);

            if (response.IsSuccessStatusCode)
            {
                logger.LogInformation("Meta CAPI direct event '{EventName}' sent successfully for EventId '{EventId}'. Response: {Response}", eventName, eventId, responseContent);
                return (true, $"Event received by Meta! ({response.StatusCode})");
            }
            else
            {
                logger.LogWarning("Meta CAPI direct event '{EventName}' failed with HTTP {Status}: {Response}", eventName, response.StatusCode, responseContent);
                return (false, $"Meta API error ({response.StatusCode}): {responseContent}");
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Exception while sending direct Meta CAPI event '{EventName}'", eventName);
            return (false, $"Exception: {ex.Message}");
        }
    }

    public static Dictionary<string, object?> FormatUserDataInternal(MetaUserData user)
    {
        var dict = new Dictionary<string, object?>();

        if (!string.IsNullOrWhiteSpace(user.Email))
            dict["em"] = new[] { HashSha256(NormalizeEmail(user.Email)) };

        if (!string.IsNullOrWhiteSpace(user.Phone))
            dict["ph"] = new[] { HashSha256(NormalizePhone(user.Phone)) };

        if (!string.IsNullOrWhiteSpace(user.FirstName))
            dict["fn"] = new[] { HashSha256(user.FirstName.Trim().ToLowerInvariant()) };

        if (!string.IsNullOrWhiteSpace(user.LastName))
            dict["ln"] = new[] { HashSha256(user.LastName.Trim().ToLowerInvariant()) };

        if (!string.IsNullOrWhiteSpace(user.City))
            dict["ct"] = new[] { HashSha256(user.City.Trim().ToLowerInvariant()) };

        if (!string.IsNullOrWhiteSpace(user.State))
            dict["st"] = new[] { HashSha256(user.State.Trim().ToLowerInvariant()) };

        if (!string.IsNullOrWhiteSpace(user.Country))
            dict["country"] = new[] { HashSha256(user.Country.Trim().ToLowerInvariant()) };

        if (TryNormalizePublicIp(user.ClientIpAddress, out var validIp))
            dict["client_ip_address"] = validIp;

        if (!string.IsNullOrWhiteSpace(user.ClientUserAgent))
            dict["client_user_agent"] = user.ClientUserAgent.Trim();

        if (!string.IsNullOrWhiteSpace(user.Fbp))
            dict["fbp"] = user.Fbp.Trim();

        if (MetaClickId.ValidateFbc(user.Fbc) is { } validFbc)
            dict["fbc"] = validFbc;

        if (!string.IsNullOrWhiteSpace(user.ExternalId))
            dict["external_id"] = new[] { HashSha256(user.ExternalId.Trim()) };

        return dict;
    }

    public static Dictionary<string, object?> FormatCustomDataInternal(MetaCustomData data)
    {
        var dict = new Dictionary<string, object?>
        {
            ["currency"] = data.Currency,
            ["value"] = data.Value
        };

        if (!string.IsNullOrWhiteSpace(data.ContentType))
            dict["content_type"] = data.ContentType;

        if (!string.IsNullOrWhiteSpace(data.ContentName))
            dict["content_name"] = data.ContentName;

        if (!string.IsNullOrWhiteSpace(data.ContentCategory))
            dict["content_category"] = data.ContentCategory;

        if (data.ContentIds is { Count: > 0 })
            dict["content_ids"] = data.ContentIds;

        if (data.NumItems.HasValue)
            dict["num_items"] = data.NumItems.Value;

        if (!string.IsNullOrWhiteSpace(data.OrderId))
            dict["order_id"] = data.OrderId;

        if (data.Contents is { Count: > 0 })
        {
            dict["contents"] = data.Contents.Select(c => new Dictionary<string, object?>
            {
                ["id"] = c.Id,
                ["quantity"] = c.Quantity,
                ["item_price"] = c.ItemPrice,
                ["title"] = c.Title
            }).ToList();
        }

        return dict;
    }

    public static string HashSha256(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var hashBytes = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(hashBytes);
    }

    public static string NormalizeEmail(string email)
    {
        return email.Trim().ToLowerInvariant();
    }

    public static string NormalizePhone(string phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return "";
        var digits = NonDigitsRegex().Replace(phone, "");
        while (digits.StartsWith("00"))
        {
            digits = digits[2..];
        }
        if (digits.StartsWith("880") && digits.Length >= 13)
        {
            return digits;
        }
        if (digits.StartsWith("01") && digits.Length == 11)
        {
            return "88" + digits;
        }
        if (digits.StartsWith("1") && digits.Length == 10)
        {
            return "880" + digits;
        }
        return digits;
    }

    public static (string FirstName, string LastName) SplitName(string fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return ("", "");
        var parts = fullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1) return (parts[0], "");
        return (parts[0], string.Join(' ', parts.Skip(1)));
    }

    public static string? ResolveClientIp(HttpContext context)
    {
        // Only trust forwarding headers when the socket peer is an internal proxy/loopback address;
        // direct public peers must keep their actual socket IP so callers cannot spoof X-Forwarded-For.
        var remoteIp = context.Connection.RemoteIpAddress;
        if (remoteIp is not null)
        {
            if (TryNormalizePublicIp(remoteIp, out var directPublicIp))
            {
                return directPublicIp;
            }
        }

        if (TryNormalizePublicIp(context.Request.Headers["CF-Connecting-IP"].FirstOrDefault(), out var cfIp))
            return cfIp;

        if (TryNormalizePublicIp(context.Request.Headers["True-Client-IP"].FirstOrDefault(), out var trueClientIp))
            return trueClientIp;

        var xff = context.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(xff))
        {
            foreach (var part in xff.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (TryNormalizePublicIp(part, out var forwardedIp))
                {
                    return forwardedIp;
                }
            }
        }

        if (TryNormalizePublicIp(context.Request.Headers["X-Real-IP"].FirstOrDefault(), out var realIp))
            return realIp;

        return null;
    }

    private static bool TryNormalizePublicIp(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var candidate = raw.Trim();
        if (candidate.StartsWith('['))
        {
            var closeIdx = candidate.IndexOf(']');
            if (closeIdx > 1) candidate = candidate[1..closeIdx];
        }
        else if (candidate.Contains('.') && candidate.Count(c => c == ':') == 1)
        {
            candidate = candidate[..candidate.IndexOf(':')];
        }

        return IPAddress.TryParse(candidate, out var ip) && TryNormalizePublicIp(ip, out normalized);
    }

    private static bool TryNormalizePublicIp(IPAddress ip, out string normalized)
    {
        normalized = string.Empty;
        var resolved = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
        if (IsNonRoutableOrPrivateIp(resolved))
        {
            return false;
        }

        normalized = resolved.ToString();
        return true;
    }

    private static bool IsNonRoutableOrPrivateIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)
            || ip.Equals(IPAddress.Any)
            || ip.Equals(IPAddress.IPv6Any)
            || ip.Equals(IPAddress.None)
            || ip.Equals(IPAddress.IPv6None)
            || ip.Equals(IPAddress.IPv6Loopback))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> bytes = stackalloc byte[4];
            if (!ip.TryWriteBytes(bytes, out _)) return true;

            return bytes[0] == 0
                || bytes[0] == 10
                || bytes[0] == 127
                || (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127)
                || (bytes[0] == 169 && bytes[1] == 254)
                || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                || (bytes[0] == 192 && bytes[1] == 168);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast;
        }

        return false;
    }

    [GeneratedRegex(@"\D")]
    private static partial Regex NonDigitsRegex();
}
