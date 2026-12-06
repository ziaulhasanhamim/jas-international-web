using JASIntWeb.Client.Dtos;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Services.Analytics;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace JASIntWeb.Tests.Integration;

public class OrderCustomerToolsAndJourneyTests : JasIntegrationTestBase
{
    [Test]
    public async Task ConfirmedOrder_RecordsJourneyCompletionWithBrowserIdentity_WithoutClientOrderClaims()
    {
        await using var scope = CreateScope();
        var result = (await scope.ServiceProvider.GetRequiredService<ShoppingService>().CheckoutAsync(null, new CheckoutRequest {
            RequestId = Guid.NewGuid(), CustomerName = "Journey Customer", PhoneNumber = "01712345678", District = "Khulna", City = "Khulna",
            Address = "Test address", PaymentMethod = "COD", Items = [new(1, 1)], TrackingAllowed = true,
            TrackingVisitorId = "completed-browser", TrackingSessionId = "completed-visit" })).Unwrap();
        VisitorLog? completion = null;
        for (var attempt = 0; attempt < 50 && completion is null; attempt++)
        {
            await Task.Delay(100);
            await using var read = CreateScope();
            completion = await read.ServiceProvider.GetRequiredService<AppDbContext>().VisitorLogs.AsNoTracking()
                .SingleOrDefaultAsync(x => x.VisitorId == "completed-browser");
        }
        await (completion is not null).Should().BeTrue();
        await completion!.EventName.Should().BeEqualTo("order_placed");
        await completion.ConvertedOrderId!.Value.Should().BeEqualTo(result.OrderId);
        await completion.SessionId.Should().BeEqualTo("completed-visit");
    }

    [Test]
    public async Task EmailTemplate_SendsReviewedMessageToSavedRecipient_AndAuditsProviderAcceptance()
    {
        var placed = await PlaceAsync();
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var order = await db.Orders.Include(x => x.DeliveryAddress).SingleAsync(x => x.Id == placed.OrderId);
        order.DeliveryAddress!.Email = "customer@example.test";
        await db.SaveChangesAsync();
        var handler = new CaptureMail();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Mail:Provider"] = "Brevo", ["Mail:Brevo:ApiKey"] = "test-only", ["Mail:Brevo:UseApi"] = "true" }).Build();
        var mail = new AccountMailService(configuration, new MailClientFactory(handler), NullLogger<AccountMailService>.Instance,
            scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Hosting.IWebHostEnvironment>());
        var admin = new AdminService(db, scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>(),
            scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Caching.Hybrid.HybridCache>(), mail);
        var draft = OrderCustomerMessages.Create(order, "https://jasinternational.com.bd", "payment-reminder");
        draft.Message = "Reviewed message with receipt: " + OrderCustomerMessages.PublicUrl(order, "https://jasinternational.com.bd");
        await admin.SendCustomerOrderEmailAsync(order.Id, draft, 1);
        await (handler.Body?.Contains("customer@example.test") == true).Should().BeTrue();
        await (handler.Body?.Contains("Reviewed message") == true).Should().BeTrue();
        await (await db.OrderTimelineEvents.AnyAsync(x => x.OrderId == order.Id && x.Title == "Customer email sent")).Should().BeTrue();
        draft.ExpectedRecipient = "changed@example.test";
        var rejected = false;
        try { await admin.SendCustomerOrderEmailAsync(order.Id, draft, 1); }
        catch (InvalidOperationException) { rejected = true; }
        await rejected.Should().BeTrue();
        await handler.Calls.Should().BeEqualTo(1);
    }

    private sealed class MailClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
    private sealed class CaptureMail : HttpMessageHandler
    {
        public string? Body { get; private set; }
        public int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(System.Net.HttpStatusCode.Created) { Content = new StringContent("{}") };
        }
    }

    [Test]
    public async Task AddressForm_SubmitsThroughAdminSession_AndBlocksCustomerEdits()
    {
        var order = await PlaceAsync();
        var fields = new Dictionary<string, string> { ["_handler"] = "order-address",
            ["Address.CustomerName"] = "Changed through form", ["Address.PhoneNumber"] = "01812345678",
            ["Address.Division"] = "Khulna", ["Address.District"] = "Khulna", ["Address.Thana"] = "Khulna Sadar",
            ["Address.FullAddress"] = "Updated address from form", ["Address.Email"] = "customer@example.test" };
        using var customer = CustomerClient;
        await (await customer.PostAsync($"/admin/orders/{order.OrderId}", new FormUrlEncodedContent(fields))).IsSuccessStatusCode.Should().BeFalse();
        using var admin = AdminClient;
        var response = await admin.PostAsync($"/admin/orders/{order.OrderId}", new FormUrlEncodedContent(fields));
        await response.IsSuccessStatusCode.Should().BeTrue();
        await using var scope = CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Orders.Include(x => x.DeliveryAddress).SingleAsync(x => x.Id == order.OrderId);
        await saved.DeliveryAddress!.CustomerName.Should().BeEqualTo("Changed through form");
    }

    [Test]
    public async Task Collector_UsesServerCartId_RejectsFakeOrderCompletion_AndHonorsConsent()
    {
        var token = Guid.NewGuid();
        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Carts.Add(new Cart { Token = token, Items = [new CartItem { ProductVariantId = 1, Quantity = 3 }] });
            await db.SaveChangesAsync();
        }
        using var client = AnonymousClient;
        client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 Chrome/130.0 Safari/537.36");
        client.DefaultRequestHeaders.Add("Cookie", $"jas_cart_id={token}");
        await client.PostAsJsonAsync("/api/analytics/collect", new { vid = "collector-browser", sid = "collector-session", eventName = "checkout_submit", eventId = "submit-1",
            path = "/checkout?email=private@example.test", cartId = 999999, convertedOrderId = 999 });
        VisitorLog? hit = null;
        for (var attempt = 0; attempt < 50 && hit is null; attempt++)
        {
            await Task.Delay(100);
            await using var scope = CreateScope();
            hit = await scope.ServiceProvider.GetRequiredService<AppDbContext>().VisitorLogs.AsNoTracking()
                .SingleOrDefaultAsync(x => x.VisitorId == "collector-browser");
        }
        await (hit is not null).Should().BeTrue();
        await hit!.Path.Should().BeEqualTo("/checkout");
        await using (var cartScope = CreateScope())
        {
            var expected = await cartScope.ServiceProvider.GetRequiredService<AppDbContext>().Carts.SingleAsync(c => c.Token == token);
            await hit.CartId!.Value.Should().BeEqualTo(expected.Id);
        }
        await hit.ConvertedOrderId.HasValue.Should().BeFalse();
        await client.PostAsJsonAsync("/api/analytics/collect", new { vid = "forged", sid = "session", eventName = "order_placed", path = "/checkout" });
        client.DefaultRequestHeaders.Remove("Cookie");
        client.DefaultRequestHeaders.Add("Cookie", "jas_cookie_consent=essential");
        await client.PostAsJsonAsync("/api/analytics/collect", new { vid = "declined", sid = "session", path = "/" });
        await Task.Delay(200);
        await using var check = CreateScope();
        await (await check.ServiceProvider.GetRequiredService<AppDbContext>().VisitorLogs.AnyAsync(x => x.VisitorId == "forged" || x.VisitorId == "declined")).Should().BeFalse();
    }

    private async Task<CheckoutResult> PlaceAsync()
    {
        await using var scope = CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<ShoppingService>().CheckoutAsync(null, new CheckoutRequest {
            RequestId = Guid.NewGuid(), CustomerName = "Test Customer", PhoneNumber = "01712345678", District = "Khulna",
            City = "Khulna", Address = "Test address", PaymentMethod = "COD", Items = [new(1, 1)] })).Unwrap();
    }

    [Test]
    public async Task AddressCorrection_ClonesSharedAddressAndPreservesOrderCharges()
    {
        var placed = await PlaceAsync();
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var before = await db.Orders.Include(x => x.DeliveryAddress).SingleAsync(x => x.Id == placed.OrderId);
        var oldAddress = before.DeliveryAddressId;
        await scope.ServiceProvider.GetRequiredService<AdminService>().UpdateOrderAddressAsync(placed.OrderId,
            new() { CustomerName = "Corrected name", PhoneNumber = "01812345678", Email = "customer@example.test",
                Division = "Khulna", District = "Khulna", Thana = "Khulna Sadar", FullAddress = "New street address" }, 1);
        db.ChangeTracker.Clear();
        var after = await db.Orders.Include(x => x.DeliveryAddress).SingleAsync(x => x.Id == placed.OrderId);
        await (after.DeliveryAddressId != oldAddress).Should().BeTrue();
        await after.DeliveryAddress!.CustomerName.Should().BeEqualTo("Corrected name");
        await after.Total.Should().BeEqualTo(placed.Total);
        await after.DeliveryCharge.Should().BeEqualTo(placed.DeliveryCharge);
        await (await db.DeliveryAddresses.FindAsync(oldAddress))!.CustomerName.Should().BeEqualTo("Test Customer");
        await (await db.OrderTimelineEvents.CountAsync(x => x.OrderId == after.Id && x.Title == "Delivery address updated")).Should().BeEqualTo(1);
    }

    [Test]
    public async Task CustomerTools_RenderPublicReceiptAndRejectUnconfiguredMail()
    {
        var placed = await PlaceAsync();
        using var admin = AdminClient;
        var html = await admin.GetStringAsync($"/admin/orders/{placed.OrderId}");
        await html.Contains($"/order/{placed.PublicToken}").Should().BeTrue();
        await html.Contains("order-address").Should().BeTrue();
        using var guest = AnonymousClient;
        await (await guest.GetAsync($"/order/{placed.PublicToken}")).IsSuccessStatusCode.Should().BeTrue();
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var order = await db.Orders.Include(x => x.DeliveryAddress).SingleAsync(x => x.Id == placed.OrderId);
        order.DeliveryAddress!.Email = "customer@example.test";
        await db.SaveChangesAsync();
        var draft = OrderCustomerMessages.Create(order, "https://jasinternational.com.bd");
        var loaded = await admin.PostAsync($"/admin/orders/{order.Id}", new FormUrlEncodedContent(new Dictionary<string, string> {
            ["_handler"] = "order-customer-email", ["MailAction"] = "template", ["Email.Template"] = "payment-reminder",
            ["Email.ExpectedRecipient"] = "customer@example.test", ["Email.Subject"] = "Old subject", ["Email.Message"] = "Old message" }));
        var templateHtml = await loaded.Content.ReadAsStringAsync();
        await templateHtml.Contains("Do not pay again.").Should().BeTrue();
        await System.Text.RegularExpressions.Regex.IsMatch(templateHtml, "<option[^>]*value=\"payment-reminder\"[^>]*selected").Should().BeTrue();
        var rejected = false;
        try { await scope.ServiceProvider.GetRequiredService<AdminService>().SendCustomerOrderEmailAsync(order.Id, draft, 1); }
        catch (InvalidOperationException) { rejected = true; }
        await rejected.Should().BeTrue();
        await (await db.OrderTimelineEvents.AnyAsync(x => x.OrderId == order.Id && x.Title == "Customer email sent")).Should().BeFalse();
    }

    [Test]
    public async Task Heartbeats_UpdateDurationWithoutInflatingViews_AndJourneySeparatesVisitors()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var page = new VisitorLog { VisitorId = "browser-a", SessionId = "visit", EventId = "page-1", Path = "/cart" };
        await VisitorJourneyIngestion.PersistAsync(db, [page,
            new() { VisitorId = "browser-a", SessionId = "visit", EventId = "page-1", EventName = "heartbeat", DurationSeconds = 42 },
            new() { VisitorId = "browser-a", SessionId = "visit", EventId = "action", EventName = "checkout_error", Path = "/checkout", Detail = "advance_required" },
            new() { VisitorId = "browser-b", SessionId = "other", Path = "/private-other-visitor", IpAddress = page.IpAddress }]);
        await (await db.VisitorLogs.CountAsync(x => x.VisitorId == "browser-a")).Should().BeEqualTo(2);
        await page.DurationSeconds.Should().BeEqualTo(42);
        using var admin = AdminClient;
        var html = await admin.GetStringAsync($"/admin/visitors/{page.Id}");
        await html.Contains("Required advance payment was missing").Should().BeTrue();
        await html.Contains("/private-other-visitor").Should().BeFalse();
        using var customer = CustomerClient;
        await (await customer.GetAsync($"/admin/visitors/{page.Id}")).IsSuccessStatusCode.Should().BeFalse();
    }

    [Test]
    public async Task Retention_DeletesOnlyExpiredAnalytics_PreservesOrdersAndRecentActivity()
    {
        var order = await PlaceAsync();
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.VisitorLogs.AddRange(new VisitorLog { VisitorId = "old", Timestamp = DateTimeOffset.UtcNow.AddDays(-91) },
            new VisitorLog { VisitorId = "recent", Timestamp = DateTimeOffset.UtcNow.AddDays(-89) });
        await db.SaveChangesAsync();
        var worker = new VisitorTrackingRetentionService(scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            new ConfigurationBuilder().Build(), NullLogger<VisitorTrackingRetentionService>.Instance);
        await (await worker.CleanupAsync()).Should().BeEqualTo(1);
        await (await db.VisitorLogs.CountAsync()).Should().BeEqualTo(1);
        await (await db.Orders.AnyAsync(x => x.Id == order.OrderId)).Should().BeTrue();
    }
}
