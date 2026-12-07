using JASIntWeb.Client.Dtos;
using JASIntWeb.Helpers;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Services.Analytics;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace JASIntWeb.Tests.Integration;

public class OrderTrackingDurabilityTests : JasIntegrationTestBase
{
    private static ShoppingService WithoutAnalyticsQueue(IServiceProvider services, HttpContext? context = null) => new(
        services.GetRequiredService<AppDbContext>(), services.GetRequiredService<DeliverySettingsService>(),
        services.GetRequiredService<CouponService>(), services.GetRequiredService<AccountMailService>(),
        httpContextAccessor: new HttpContextAccessor { HttpContext = context });

    private static CheckoutRequest Request() => new() {
        RequestId = Guid.NewGuid(), CustomerName = "Journey test", PhoneNumber = "01712345678",
        Address = "Test address", District = "Khulna", City = "Khulna", PaymentMethod = "COD", Items = [new(1, 1)]
    };

    [Test]
    public async Task GuestOrder_OpensHistoryWithoutQueuedCompletion_AndKeepsAccountsSeparate()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cart = new Cart { Items = [new CartItem { ProductVariantId = 1, Quantity = 1 }] };
        db.Carts.Add(cart);
        db.VisitorLogs.AddRange(
            new() { VisitorId = "guest-device", SessionId = "checkout-session", Path = "/product/chosen", EventName = "page_view" },
            new() { VisitorId = "guest-device", SessionId = "checkout-session", UserId = 2, Path = "/other-account-secret" },
            new() { VisitorId = "different-device", SessionId = "checkout-session", Path = "/different-person" });
        await db.SaveChangesAsync();
        var request = Request(); request.CartToken = cart.Token;
        request.TrackingAllowed = true; request.TrackingVisitorId = "guest-device"; request.TrackingSessionId = "checkout-session";
        var result = (await WithoutAnalyticsQueue(scope.ServiceProvider).CheckoutAsync(null, request)).Unwrap();
        var order = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == result.OrderId);
        await order.TrackingVisitorId.Should().BeEqualTo("guest-device");
        await order.TrackingSessionId.Should().BeEqualTo("checkout-session");
        await order.TrackingCartId.Should().BeEqualTo(cart.Id);
        await (await db.VisitorLogs.CountAsync(x => x.ConvertedOrderId == order.Id)).Should().BeEqualTo(0);
        var journey = await scope.ServiceProvider.GetRequiredService<VisitorJourneyService>().LoadAsync(orderId: order.Id);
        await journey.Events.Any(x => x.Path == "/product/chosen").Should().BeTrue();
        await journey.Events.Any(x => x.ConvertedOrderId == order.Id && x.EventName == "order_placed").Should().BeTrue();
        await journey.Events.Any(x => x.Path is "/other-account-secret" or "/different-person").Should().BeFalse();
        await journey.CurrentCart!.Id.Should().BeEqualTo(cart.Id);
        using var admin = AdminClient;
        var html = await admin.GetStringAsync($"/admin/visitors/order/{order.Id}");
        await html.Should().Contain("/product/chosen");
        await html.Should().NotContain("No linked tracking history was found");
    }

    [Test]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task DeclinedTracking_SavesNoBrowserKeys_AndDoesNotFallBackToAccountHistory(bool cookieDeclines, bool requestDeclines)
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.VisitorLogs.Add(new() { UserId = 2, VisitorId = "account-browser", SessionId = "visit", Path = "/prior-account-history" });
        await db.SaveChangesAsync();
        var context = new DefaultHttpContext();
        context.Request.Headers.Cookie = $"jas_cookie_consent={(cookieDeclines ? "essential" : "all")}; jas_vid=cookie-visitor; jas_sid=cookie-session";
        var request = Request(); request.TrackingAllowed = !requestDeclines;
        request.TrackingVisitorId = "client-visitor"; request.TrackingSessionId = "client-session";
        var result = (await WithoutAnalyticsQueue(scope.ServiceProvider, context).CheckoutAsync(2, request)).Unwrap();
        var order = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == result.OrderId);
        await order.TrackingAllowed.Should().BeEqualTo(false);
        await order.TrackingVisitorId.Should().BeNull(); await order.TrackingSessionId.Should().BeNull(); await order.TrackingCartId.Should().BeNull();
        var journey = await scope.ServiceProvider.GetRequiredService<VisitorJourneyService>().LoadAsync(orderId: order.Id);
        await journey.Events.Count.Should().BeEqualTo(0);
        await journey.Notice!.Should().Contain("declined");
    }

    [Test]
    public async Task MissingClientIdentity_UsesCookieFallback_AndDoesNotInventMissingPageVisits()
    {
        await using var scope = CreateScope();
        var context = new DefaultHttpContext();
        context.Request.Headers.Cookie = "jas_vid=known-browser; jas_sid=known-session; jas_cookie_consent=all";
        var result = (await WithoutAnalyticsQueue(scope.ServiceProvider, context).CheckoutAsync(null, Request())).Unwrap();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var order = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == result.OrderId);
        await order.TrackingVisitorId.Should().BeEqualTo("known-browser");
        var journey = await scope.ServiceProvider.GetRequiredService<VisitorJourneyService>().LoadAsync(orderId: order.Id);
        await journey.Events.Count.Should().BeEqualTo(1);
        await journey.Events[0].EventName.Should().BeEqualTo("order_placed");
        await journey.Notice!.Should().Contain("no page visits are retained");
    }

    [Test]
    public async Task Retention_ExpiresOrderBrowserLinks_WithoutDeletingTheOrder()
    {
        await using var scope = CreateScope();
        var request = Request(); request.TrackingAllowed = true; request.TrackingVisitorId = "expired-browser"; request.TrackingSessionId = "expired-session";
        var result = (await WithoutAnalyticsQueue(scope.ServiceProvider).CheckoutAsync(null, request)).Unwrap();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Orders.Where(x => x.Id == result.OrderId).ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, DateTimeOffset.UtcNow.AddDays(-91)));
        var worker = new VisitorTrackingRetentionService(scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            new ConfigurationBuilder().Build(), NullLogger<VisitorTrackingRetentionService>.Instance);
        await worker.CleanupAsync();
        var order = await db.Orders.AsNoTracking().SingleAsync(x => x.Id == result.OrderId);
        await order.TrackingVisitorId.Should().BeNull(); await order.TrackingSessionId.Should().BeNull();
        await order.Total.Should().BeGreaterThan(0m);
        var journey = await scope.ServiceProvider.GetRequiredService<VisitorJourneyService>().LoadAsync(orderId: order.Id);
        await journey.Events.Count.Should().BeEqualTo(0);
        await journey.Notice!.Should().Contain("retention period");
    }
    [Test]
    public async Task LegacyGuestOrder_UsesExactConversionLink_EvenWhenEventNameIsOlder()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var result = (await WithoutAnalyticsQueue(scope.ServiceProvider).CheckoutAsync(null, Request())).Unwrap();
        await db.Orders.Where(x => x.Id == result.OrderId).ExecuteUpdateAsync(s => s.SetProperty(x => x.TrackingAllowed, (bool?)null));
        db.VisitorLogs.AddRange(
            new() { VisitorId = "legacy-guest", SessionId = "legacy-session", Path = "/legacy-product", EventName = "page_view" },
            new() { VisitorId = "legacy-guest", SessionId = "legacy-session", Path = "/checkout", EventName = "page_view", ConvertedOrderId = result.OrderId });
        await db.SaveChangesAsync();
        var journey = await scope.ServiceProvider.GetRequiredService<VisitorJourneyService>().LoadAsync(orderId: result.OrderId);
        await journey.Events.Any(x => x.Path == "/legacy-product").Should().BeTrue();
        await journey.Events.Any(x => x.ConvertedOrderId == result.OrderId).Should().BeTrue();
        await journey.LinkBasis.Should().BeEqualTo("Recorded order event");
    }

    [Test]
    public async Task MissingBrowserIdentity_RecoversHistoryFromExactSavedCheckoutCart()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cart = new Cart { Items = [new CartItem { ProductVariantId = 1, Quantity = 1 }] };
        db.Carts.Add(cart); await db.SaveChangesAsync();
        db.VisitorLogs.Add(new() { VisitorId = "cart-browser", SessionId = "cart-session", CartId = cart.Id,
            Path = "/cart-origin-product", Timestamp = DateTimeOffset.UtcNow.AddMinutes(-1) });
        await db.SaveChangesAsync();
        var request = Request(); request.CartToken = cart.Token;
        var result = (await WithoutAnalyticsQueue(scope.ServiceProvider).CheckoutAsync(null, request)).Unwrap();
        var journey = await scope.ServiceProvider.GetRequiredService<VisitorJourneyService>().LoadAsync(orderId: result.OrderId);
        await journey.LinkBasis.Should().BeEqualTo("Checkout cart link saved with order");
        await journey.Events.Any(x => x.Path == "/cart-origin-product").Should().BeTrue();
        await journey.Events.Any(x => x.ConvertedOrderId == result.OrderId).Should().BeTrue();
    }

}
