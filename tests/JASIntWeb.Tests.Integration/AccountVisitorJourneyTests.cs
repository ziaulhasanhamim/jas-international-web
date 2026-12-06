using JASIntWeb.Client.Dtos;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Services.Analytics;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration;

public class AccountVisitorJourneyTests : JasIntegrationTestBase
{
    [Test]
    public async Task GuestOrder_RequiresExactPlacementLink_AndSharedEventIdsCannotMergeAccounts()
    {
        await using var scope = CreateScope();
        var placed = (await scope.ServiceProvider.GetRequiredService<ShoppingService>().CheckoutAsync(null, new CheckoutRequest {
            RequestId = Guid.NewGuid(), CustomerName = "Guest Customer", PhoneNumber = "01712345678", District = "Khulna", City = "Khulna",
            Address = "Test address", PaymentMethod = "COD", Items = [new(1, 1)] })).Unwrap();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<VisitorJourneyService>();
        await (await service.LoadAsync(orderId: placed.OrderId)).Events.Count.Should().BeEqualTo(0);
        await VisitorJourneyIngestion.PersistAsync(db, [
            new() { VisitorId = "guest-browser", SessionId = "guest-session", Path = "/guest-product" },
            new() { VisitorId = "guest-browser", SessionId = "guest-session", EventName = "order_placed", ConvertedOrderId = placed.OrderId },
            new() { VisitorId = "guest-browser", SessionId = "guest-session", EventId = "shared-event", UserId = 1, Path = "/account-one" },
            new() { VisitorId = "guest-browser", SessionId = "guest-session", EventId = "shared-event", UserId = 2, Path = "/account-two" }]);
        var journey = await service.LoadAsync(orderId: placed.OrderId);
        await journey.Events.Count.Should().BeEqualTo(2);
        await journey.Events.Any(x => x.Path == "/guest-product").Should().BeTrue();
        await (await db.VisitorLogs.CountAsync(x => x.EventId == "shared-event")).Should().BeEqualTo(2);
    }

    [Test]
    public async Task AccountJourney_CombinesAuthenticatedDevices_SeparatesSharedBrowserAndAnonymousHistory()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ownCart = new Cart { UserId = 2, Items = [new CartItem { ProductVariantId = 1, Quantity = 2 }] };
        var otherCart = new Cart { UserId = 1, Items = [new CartItem { ProductVariantId = 1, Quantity = 9 }] };
        db.Carts.AddRange(ownCart, otherCart);
        await db.SaveChangesAsync();
        var account = new VisitorLog { VisitorId = "shared-browser", SessionId = "same-session", UserId = 2, Path = "/account-customer-product" };
        var guest = new VisitorLog { VisitorId = "shared-browser", SessionId = "same-session", Path = "/anonymous-product" };
        db.VisitorLogs.AddRange(account, guest,
            new VisitorLog { VisitorId = "phone", SessionId = "same-session", UserId = 2, Path = "/customer-phone-cart", CartId = ownCart.Id },
            new VisitorLog { VisitorId = "shared-browser", SessionId = "same-session", UserId = 1, Path = "/other-account-private", CartId = otherCart.Id });
        await db.SaveChangesAsync();
        var service = scope.ServiceProvider.GetRequiredService<VisitorJourneyService>();
        var journey = await service.LoadAsync(account.Id);
        await journey.Events.Count.Should().BeEqualTo(2);
        await journey.Events.Any(x => x.Path == "/customer-phone-cart").Should().BeTrue();
        await journey.CurrentCart!.Items.Single().Quantity.Should().BeEqualTo(2);
        var anonymous = await service.LoadAsync(guest.Id);
        await anonymous.Events.Count.Should().BeEqualTo(1);
        await anonymous.Events.Single().Path.Should().BeEqualTo("/anonymous-product");
        var page = await scope.ServiceProvider.GetRequiredService<IVisitorAnalyticsService>().GetActivityPageAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        await page.Items.Single(x => x.Id == account.Id).Cart!.Items.Single().Quantity.Should().BeEqualTo(2);
        await (page.Items.Single(x => x.Id == guest.Id).Cart is null).Should().BeTrue();
        using var admin = AdminClient;
        var html = await admin.GetStringAsync("/admin/visitors/user/2");
        await html.Contains("User #2").Should().BeTrue();
        await html.Contains("/customer-phone-cart").Should().BeTrue();
        await html.Contains("/other-account-private").Should().BeFalse();
        using var customer = CustomerClient;
        await (await customer.GetAsync("/admin/visitors/user/2")).IsSuccessStatusCode.Should().BeFalse();
    }

    [Test]
    public async Task OrderJourney_LinksExactPlacement_AndPersistsAuthenticatedAccount()
    {
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var placed = (await shop.CheckoutAsync(2, new CheckoutRequest {
            RequestId = Guid.NewGuid(), CustomerName = "Test Customer", PhoneNumber = "01712345678", District = "Khulna", City = "Khulna",
            Address = "Test address", PaymentMethod = "COD", Items = [new(1, 1)], TrackingAllowed = true,
            TrackingVisitorId = "order-browser", TrackingSessionId = "order-session" })).Unwrap();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        VisitorLog? completion = null;
        for (var i = 0; i < 50 && completion is null; i++)
        {
            await Task.Delay(100);
            completion = await db.VisitorLogs.AsNoTracking().SingleOrDefaultAsync(x => x.ConvertedOrderId == placed.OrderId);
        }
        await (completion?.UserId == 2).Should().BeTrue();
        db.VisitorLogs.Add(new() { VisitorId = "order-browser", SessionId = "order-session", UserId = 2, Path = "/product/order-origin" });
        await db.SaveChangesAsync();
        var journey = await scope.ServiceProvider.GetRequiredService<VisitorJourneyService>().LoadAsync(orderId: placed.OrderId);
        await journey.Events.Any(x => x.Path == "/product/order-origin").Should().BeTrue();
        using var admin = AdminClient;
        var orderHtml = await admin.GetStringAsync($"/admin/orders/{placed.OrderId}");
        await orderHtml.Contains($"/admin/visitors/order/{placed.OrderId}").Should().BeTrue();
        var tracking = await admin.GetStringAsync($"/admin/visitors/order/{placed.OrderId}");
        await tracking.Contains("/product/order-origin").Should().BeTrue();
        // Exact links also support earlier placement events that did not save UserId.
        await db.VisitorLogs.Where(x => x.Id == completion!.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.UserId, (int?)null));
        var legacy = await scope.ServiceProvider.GetRequiredService<VisitorJourneyService>().LoadAsync(orderId: placed.OrderId);
        await legacy.Events.Any(x => x.ConvertedOrderId == placed.OrderId).Should().BeTrue();
    }

    [Test]
    public async Task Collector_UsesAuthenticatedUserId_IgnoresClientSuppliedUserId()
    {
        using var customer = CustomerClient;
        customer.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 Chrome/130.0 Safari/537.36");
        await customer.PostAsJsonAsync("/api/analytics/collect", new { vid = "signed-browser", sid = "signed-session", path = "/product/test", eventId = "signed-page", userId = 1 });
        VisitorLog? hit = null;
        for (var i = 0; i < 50 && hit is null; i++)
        {
            await Task.Delay(100);
            await using var scope = CreateScope();
            hit = await scope.ServiceProvider.GetRequiredService<AppDbContext>().VisitorLogs.AsNoTracking().SingleOrDefaultAsync(x => x.VisitorId == "signed-browser");
        }
        await (hit?.UserId == 2).Should().BeTrue();
    }
}
