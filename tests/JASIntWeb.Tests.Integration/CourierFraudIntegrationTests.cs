using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using JASIntWeb.Client.Dtos;
using JASIntWeb.Endpoints;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Identity;

namespace JASIntWeb.Tests.Integration;

public class CourierFraudIntegrationTests : JasIntegrationTestBase
{
    [Test]
    public async Task ChangeOrderAsync_SelectingSteadfastAndProcessing_AutoCreatesConsignmentAndFillsTracking()
    {
        var phone = "01755443322";
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cache = scope.ServiceProvider.GetRequiredService<HybridCache>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var mailService = scope.ServiceProvider.GetRequiredService<AccountMailService>();
        var adminSettingsSvc = scope.ServiceProvider.GetRequiredService<AdminService>();

        var user = await db.Users.FirstAsync();
        var addr = new DeliveryAddress
        {
            CustomerName = "Steadfast Auto Buyer",
            PhoneNumber = "+88" + phone,
            Division = "Khulna",
            District = "Khulna",
            Thana = "Sonadanga",
            City = "Sonadanga",
            FullAddress = "House 14, Sonadanga Residential"
        };
        db.DeliveryAddresses.Add(addr);
        await db.SaveChangesAsync();

        var order = new Order
        {
            UserId = user.Id,
            PublicToken = Guid.NewGuid(),
            Status = OrderStatus.Pending,
            Subtotal = 1500m,
            DeliveryCharge = 60m,
            Total = 1560m,
            PaidAmount = 150m,
            DeliveryAddressId = addr.Id,
            Items =
            [
                new OrderItem
                {
                    ProductVariantId = 1,
                    ProductName = "Test Smartwatch",
                    VariantName = "Black",
                    UnitPrice = 1500m,
                    Quantity = 1,
                    LineTotal = 1500m
                }
            ],
            Payments =
            [
                new Payment
                {
                    OrderId = 0,
                    Method = PaymentMethod.Bkash,
                    Status = PaymentStatus.Completed,
                    Amount = 150m
                }
            ]
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        var captureHandler = new FakeSteadfastCreateHandler();
        var steadfastSvc = new SteadfastCourierService(
            new HttpClient(captureHandler),
            new CourierLogisticsService(),
            NullLogger<SteadfastCourierService>.Instance);

        var testAdminService = new AdminService(
            db,
            userManager,
            cache,
            mailService,
            steadfast: steadfastSvc);

        try
        {
            await adminSettingsSvc.SaveCourierFraudSettingsAsync(new CourierFraudSettingsInput
            {
                SteadfastApiKey = "sf-key",
                SteadfastSecretKey = "sf-secret",
                SteadfastAutoCreateOnProcessing = true
            });

            await testAdminService.ChangeOrderAsync(new JASIntWeb.Client.Dtos.OrderEditForm
            {
                Id = order.Id,
                Status = OrderStatus.Processing.ToString(),
                CourierName = "Steadfast Courier"
            });

            db.ChangeTracker.Clear();
            var updated = await db.Orders.Include(o => o.TimelineEvents).SingleAsync(o => o.Id == order.Id);
            await updated.Status.Should().BeEqualTo(OrderStatus.Processing);
            await updated.CourierName.Should().BeEqualTo("Steadfast Courier");
            await updated.ConsignmentId.Should().BeEqualTo("99887766");
            await updated.CourierTrackingId.Should().BeEqualTo("SF998877");
            await updated.CourierTrackingUrl.Should().BeEqualTo("https://steadfast.com.bd/t/SF998877");
            await (captureHandler.LastBody?.Contains("\"recipient_phone\":\"01755443322\"") == true).Should().BeTrue();
            await (captureHandler.LastBody?.Contains("\"cod_amount\":1410.00") == true || captureHandler.LastBody?.Contains("\"cod_amount\":1410") == true).Should().BeTrue();
            await (captureHandler.LastBody?.Contains("House 14, Sonadanga Residential, Sonadanga, Khulna") == true).Should().BeTrue();
            await updated.TimelineEvents.Any(e => e.Title == "Steadfast Parcel Created").Should().BeTrue();
        }
        finally
        {
            await adminSettingsSvc.SaveCourierFraudSettingsAsync(new CourierFraudSettingsInput
            {
                ClearSteadfastKeys = true,
                ClearPathao = true,
                ClearRedx = true
            });
        }
    }

    private sealed class FakeSteadfastCreateHandler : HttpMessageHandler
    {
        public string? LastBody { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            var json = """
                {
                  "status": 200,
                  "message": "Consignment has been created successfully.",
                  "consignment": {
                    "consignment_id": 99887766,
                    "invoice": "JAS-1",
                    "tracking_code": "SF998877",
                    "status": "in_review"
                  }
                }
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }

    [Test]
    public async Task FraudCheckAndSettingsPages_RequireAdminAndRenderCleanly()
    {
        using var guest = AnonymousClient;
        using var customer = CustomerClient;
        using var admin = AdminClient;

        var guestRes = await guest.GetAsync("/admin/fraud-check");
        await (guestRes.RequestMessage?.RequestUri?.AbsolutePath.Contains("/account/login", StringComparison.OrdinalIgnoreCase) == true).Should().BeTrue();
        await (await customer.GetAsync("/admin/fraud-check")).IsSuccessStatusCode.Should().BeFalse();
        await (await customer.GetAsync("/admin/settings/courier-fraud")).IsSuccessStatusCode.Should().BeFalse();

        var fraudHtml = await admin.GetStringAsync("/admin/fraud-check?phone=01711465078");
        var settingsHtml = await admin.GetStringAsync("/admin/settings/courier-fraud");

        await fraudHtml.Contains("Courier Fraud").Should().BeTrue();
        await fraudHtml.Contains("Check Customer Phone Number").Should().BeTrue();
        await settingsHtml.Contains("Steadfast Api-Key").Should().BeTrue();
        await settingsHtml.Contains("Pathao Merchant").Should().BeTrue();
        await settingsHtml.Contains("RedX Logistics").Should().BeTrue();
        await settingsHtml.Contains("name=\"form.SteadfastApiKey\"").Should().BeTrue();

        var postResponse = await admin.PostAsync("/admin/settings/courier-fraud", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "courier-fraud-settings",
            ["form.SteadfastApiKey"] = "posted-sf-key",
            ["form.SteadfastSecretKey"] = "posted-sf-secret",
            ["form.SteadfastWebhookToken"] = "posted-sf-webhook-token",
            ["form.PathaoEmail"] = "merchant@jasinternational.com.bd",
            ["form.PathaoAccessToken"] = "posted-pathao-token",
            ["form.RedxAccessToken"] = "posted-redx-token"
        }));
        var postHtml = await postResponse.Content.ReadAsStringAsync();
        await postResponse.IsSuccessStatusCode.Should().BeTrue();
        await postHtml.Contains("Courier API settings saved!").Should().BeTrue();
        await postHtml.Contains("3 direct courier(s)").Should().BeTrue();

        await using var verifyScope = CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var persisted = (await verifyDb.DeliverySettings.AsNoTracking().FirstAsync()).Customization;
        await persisted.SteadfastApiKey.Should().BeEqualTo("posted-sf-key");
        await persisted.SteadfastSecretKey.Should().BeEqualTo("posted-sf-secret");
        await persisted.SteadfastWebhookToken.Should().BeEqualTo("posted-sf-webhook-token");
        await persisted.PathaoEmail.Should().BeEqualTo("merchant@jasinternational.com.bd");
        await persisted.PathaoAccessToken.Should().BeEqualTo("posted-pathao-token");
        await persisted.RedxAccessToken.Should().BeEqualTo("posted-redx-token");
    }

    [Test]
    public async Task SavingAppCustomization_PreservesSavedCourierFraudCredentials()
    {
        await using var scope = CreateScope();
        var adminService = scope.ServiceProvider.GetRequiredService<AdminService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await adminService.SaveCourierFraudSettingsAsync(new CourierFraudSettingsInput
        {
            SteadfastApiKey = "sf-key",
            SteadfastSecretKey = "sf-secret",
            SteadfastWebhookToken = "sf-webhook-secret",
            RedxAccessToken = "redx-token"
        });

        await adminService.SaveAppCustomizationAsync(
            new AppCustomization { StoreName = "JAS Custom" },
            googleSiteVerification: null,
            facebookDomainVerification: null);

        db.ChangeTracker.Clear();
        var saved = (await db.DeliverySettings.AsNoTracking().FirstAsync()).Customization;
        await saved.StoreName.Should().BeEqualTo("JAS Custom");
        await saved.SteadfastApiKey.Should().BeEqualTo("sf-key");
        await saved.SteadfastSecretKey.Should().BeEqualTo("sf-secret");
        await saved.SteadfastWebhookToken.Should().BeEqualTo("sf-webhook-secret");
        await saved.RedxAccessToken.Should().BeEqualTo("redx-token");
    }

    [Test]
    public async Task CheckPhoneAsync_CombinesMockedDirectCourierApisWithStoreOrderHistory()
    {
        var phone = "01799887766";
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var cache = scope.ServiceProvider.GetRequiredService<HybridCache>();
        var adminService = scope.ServiceProvider.GetRequiredService<AdminService>();

        var user = await db.Users.FirstAsync();
        var addr = new DeliveryAddress
        {
            CustomerName = "Fraud Test Buyer",
            PhoneNumber = "+88" + phone,
            Division = "Khulna",
            District = "Khulna",
            Thana = "Khulna Sadar",
            City = "Khulna",
            FullAddress = "Test Road 1"
        };
        db.DeliveryAddresses.Add(addr);
        await db.SaveChangesAsync();

        db.Orders.Add(new Order
        {
            UserId = user.Id,
            PublicToken = Guid.NewGuid(),
            Status = OrderStatus.Delivered,
            Subtotal = 2000m,
            DeliveryCharge = 100m,
            Total = 2100m,
            DeliveryAddressId = addr.Id
        });
        await db.SaveChangesAsync();

        await adminService.SaveCourierFraudSettingsAsync(new CourierFraudSettingsInput
        {
            SteadfastApiKey = "sf-api",
            SteadfastSecretKey = "sf-secret",
            PathaoAccessToken = "pathao-token",
            RedxAccessToken = "redx-token"
        });

        var handler = new FakeCourierHandler();
        var client = new HttpClient(handler);
        var config = new ConfigurationBuilder().Build();
        var svc = new CourierFraudCheckService(client, dbFactory, cache, config, NullLogger<CourierFraudCheckService>.Instance);

        var report = await svc.CheckPhoneAsync(phone, forceRefresh: true);

        await report.NormalizedPhone.Should().BeEqualTo(phone);
        await report.StoreHistory.OrderCount.Should().BeEqualTo(1);
        await report.StoreHistory.DeliveredCount.Should().BeEqualTo(1);
        await report.Couriers.Any(c => c.ProviderKey == "steadfast" && c.SourceLabel == "Direct API").Should().BeTrue();
        await report.Couriers.Any(c => c.ProviderKey == "pathao" && c.SourceLabel == "Direct API").Should().BeTrue();
        await report.Couriers.Any(c => c.ProviderKey == "redx" && c.SourceLabel == "Direct API").Should().BeTrue();
        await report.TotalParcels.Should().BeEqualTo(30);
        await report.TotalDelivered.Should().BeEqualTo(27);
        await report.RiskLevel.Should().BeEqualTo("Low Risk");
    }

    private sealed class FakeCourierHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? "";
            string payload;
            if (url.Contains("packzy.com", StringComparison.OrdinalIgnoreCase))
            {
                payload = """{"status":200,"delivery_ratio":90,"cancellation_ratio":10,"delivered_count":9,"cancelled_count":1,"volume_band":"medium"}""";
            }
            else if (url.Contains("pathao.com", StringComparison.OrdinalIgnoreCase))
            {
                payload = """{"data":{"customer_rating":"good_customer","total":10,"success":9,"cancel":1}}""";
            }
            else if (url.Contains("redx.com.bd", StringComparison.OrdinalIgnoreCase))
            {
                payload = """{"data":{"deliveredParcels":9,"returnedParcels":1,"totalParcels":10,"deliveryPercentage":90}}""";
            }
            else
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        }
    }

    private static async Task<(Order Order, int VariantId, int OnHand, int Reserved)> CreateWebhookOrderAsync(
        AppDbContext db, ShoppingService shop)
    {
        var variantId = await db.ProductVariants.AsNoTracking()
            .Where(v => v.IsDefault && !v.IsDeleted)
            .OrderBy(v => v.Id)
            .Select(v => v.Id)
            .FirstAsync();
        var initialStock = await db.InventoryItems.AsNoTracking().SingleAsync(i => i.ProductVariantId == variantId);
        var initialOnHand = initialStock.QuantityOnHand;
        var initialReserved = initialStock.QuantityReserved;

        var placed = (await shop.CheckoutAsync(null, new CheckoutRequest
        {
            RequestId = Guid.NewGuid(),
            CustomerName = "Webhook COD Buyer",
            PhoneNumber = "01712345678",
            Address = "House 15, KDA Avenue",
            Division = "Khulna",
            District = "Khulna",
            Thana = "Khulna Sadar",
            City = "Khulna Sadar",
            PaymentMethod = "COD",
            Items = [new(variantId, 1)]
        })).Unwrap();

        var orderEntity = await db.Orders.SingleAsync(o => o.Id == placed.OrderId);
        orderEntity.ConsignmentId = "77889900";
        orderEntity.CourierName = "Steadfast Courier";
        await db.SaveChangesAsync();
        return (orderEntity, variantId, initialOnHand, initialReserved);
    }

    [Test]
    [Arguments("pending")]
    [Arguments("Pending / Unassigned")]
    [Arguments("unassigned")]
    public async Task SteadfastWebhookEndpoint_AuthenticatesUpdatesStatusInventoryAndIsReplaySafe(string dispatchStatus)
    {
        await using var setupScope = CreateScope();
        var adminService = setupScope.ServiceProvider.GetRequiredService<AdminService>();
        var db = setupScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var (order, variantId, initialOnHand, initialReserved) =
            await CreateWebhookOrderAsync(db, setupScope.ServiceProvider.GetRequiredService<ShoppingService>());

        using var webhookClient = AnonymousClient;

        // 1. Unconfigured webhook returns 503
        var unconfiguredRes = await webhookClient.PostAsJsonAsync("/api/webhooks/steadfast", new
        {
            notification_type = "delivery_status",
            consignment_id = 77889900,
            status = "in_transit"
        });
        await unconfiguredRes.StatusCode.Should().BeEqualTo(HttpStatusCode.ServiceUnavailable);

        await adminService.SaveCourierFraudSettingsAsync(new CourierFraudSettingsInput
        {
            SteadfastWebhookToken = "steadfast-live-token-123"
        });

        // 2. Wrong Bearer token or wrong X-Signature returns 401
        using var badAuthReq = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/steadfast")
        {
            Content = JsonContent.Create(new { notification_type = "delivery_status", consignment_id = 77889900, status = "in_transit" })
        };
        badAuthReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "wrong-token");
        await (await webhookClient.SendAsync(badAuthReq)).StatusCode.Should().BeEqualTo(HttpStatusCode.Unauthorized);

        // 2b. Valid X-Signature HMAC without Bearer is also accepted for Steadfast verification
        var signedPayload = $$"""{"notification_type":"payment_request","amount":1200}""";
        var sigHex = Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(
            Encoding.UTF8.GetBytes("steadfast-live-token-123"),
            Encoding.UTF8.GetBytes(signedPayload)));
        using var hmacReq = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/steadfast")
        {
            Content = new StringContent(signedPayload, Encoding.UTF8, "application/json")
        };
        hmacReq.Headers.Add("X-Signature", sigHex);
        var hmacRes = await webhookClient.SendAsync(hmacReq);
        await hmacRes.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);

        // 3. The courier moves the parcel from review to pending dispatch.
        async Task<HttpResponseMessage> PostSignedAsync(object payload)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/steadfast")
            {
                Content = JsonContent.Create(payload)
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "steadfast-live-token-123");
            return await webhookClient.SendAsync(req);
        }

        var review = new { notification_type = "delivery_status", consignment_id = 77889900, status = "in_review" };
        var reviewRes = await PostSignedAsync(review);
        var reviewBody = await reviewRes.Content.ReadFromJsonAsync<SteadfastWebhookResponse>();
        await reviewBody!.OrderStatus.Should().BeEqualTo("Processing");

        var conflict = await PostSignedAsync(new
        {
            notification_type = "delivery_status", consignment_id = 77889900, invoice = $"JAS-{order.Id + 1}", status = "delivered"
        });
        var conflictBody = await conflict.Content.ReadFromJsonAsync<SteadfastWebhookResponse>();
        await conflictBody!.Matched.Should().BeFalse();

        var transitRes = await PostSignedAsync(new
        {
            notification_type = "delivery_status",
            consignment_id = 77889900,
            invoice = $"JAS-{order.Id}",
            tracking_code = "SF998877",
            status = dispatchStatus,
            tracking_message = "Parcel picked up by Steadfast Rider.",
            updated_at = "2026-12-17 10:00:00"
        });
        await transitRes.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var transitBody = await transitRes.Content.ReadFromJsonAsync<SteadfastWebhookResponse>();
        await transitBody!.Matched.Should().BeTrue();
        await transitBody.Applied.Should().BeTrue();
        await transitBody.OrderStatus.Should().BeEqualTo("InTransit");
        using var admin = AdminClient;
        var adminPage = await admin.GetStringAsync($"/admin/orders/{order.Id}");
        await adminPage.Should().Contain("Dispatched / In Transit");
        var trackingPage = await webhookClient.GetStringAsync($"/track-order?id={order.Id}&phone=01712345678");
        await trackingPage.Should().Contain("Dispatched / In Transit");

        var lateReview = await PostSignedAsync(review);
        var lateBody = await lateReview.Content.ReadFromJsonAsync<SteadfastWebhookResponse>();
        await lateBody!.OrderStatus.Should().BeEqualTo("InTransit");
        var approval = await PostSignedAsync(new { consignment_id = 77889900, status = "delivered_approval_pending" });
        var approvalBody = await approval.Content.ReadFromJsonAsync<SteadfastWebhookResponse>();
        await approvalBody!.OrderStatus.Should().BeEqualTo("InTransit");
        var reserved = await db.InventoryItems.AsNoTracking().SingleAsync(i => i.ProductVariantId == variantId);
        await reserved.QuantityOnHand.Should().BeEqualTo(initialOnHand);
        await reserved.QuantityReserved.Should().BeEqualTo(initialReserved + 1);

        // 4. Delivered marks Delivered, deducts stock, completes COD payment
        var deliveredPayload = new
        {
            notification_type = "delivery_status",
            consignment_id = 77889900,
            invoice = $"JAS-{order.Id}",
            status = "delivered",
            cod_amount = order.Total,
            tracking_message = "Delivered to customer.",
            updated_at = "2026-12-17 14:30:00"
        };
        var deliveredRes = await PostSignedAsync(deliveredPayload);
        await deliveredRes.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var deliveredBody = await deliveredRes.Content.ReadFromJsonAsync<SteadfastWebhookResponse>();
        await deliveredBody!.OrderStatus.Should().BeEqualTo("Delivered");

        // 5. Duplicate delivery webhook is idempotent (no double stock deduction or error)
        var replayRes = await PostSignedAsync(deliveredPayload);
        await replayRes.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var replayBody = await replayRes.Content.ReadFromJsonAsync<SteadfastWebhookResponse>();
        await replayBody!.Duplicate.Should().BeTrue();
        await replayBody.Applied.Should().BeFalse();

        await using var verifyScope = CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var finalOrder = await verifyDb.Orders.AsNoTracking()
            .Include(o => o.Payments)
            .Include(o => o.TimelineEvents)
            .SingleAsync(o => o.Id == order.Id);
        await finalOrder.Status.Should().BeEqualTo(OrderStatus.Delivered);
        await finalOrder.CourierTrackingId.Should().BeEqualTo("SF998877");
        await finalOrder.CourierTrackingUrl.Should().BeEqualTo("https://steadfast.com.bd/t/SF998877");
        await OrderPaymentState.RecordedCodCollection(finalOrder).Should().BeEqualTo(order.Total);
        await finalOrder.DeliveredAt.HasValue.Should().BeTrue();
        await finalOrder.TimelineEvents.Count(e => e.Title == "Steadfast: Delivered").Should().BeEqualTo(1);

        var finalStock = await verifyDb.InventoryItems.AsNoTracking().SingleAsync(i => i.ProductVariantId == variantId);
        await finalStock.QuantityOnHand.Should().BeEqualTo(initialOnHand - 1);
        await finalStock.QuantityReserved.Should().BeEqualTo(initialReserved);
    }

    [Test]
    public async Task SteadfastWebhook_HoldsDispatchUntilAdvanceThenReleasesStockOnceOnReturn()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
        var (order, variantId, onHand, reserved) =
            await CreateWebhookOrderAsync(db, scope.ServiceProvider.GetRequiredService<ShoppingService>());
        order.Status = OrderStatus.Processing;
        order.RequiredAdvanceAmount = 100m;
        await db.SaveChangesAsync();
        await admin.SaveCourierFraudSettingsAsync(new() { SteadfastWebhookToken = "test-token" });
        using var client = AnonymousClient;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");

        async Task<SteadfastWebhookResponse> Send(string status, int cid = 77889900)
        {
            using var response = await client.PostAsJsonAsync("/api/webhooks/steadfast",
                new { notification_type = "delivery_status", consignment_id = cid, invoice = $"JAS-{order.Id}", status });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<SteadfastWebhookResponse>())!;
        }

        await (await Send("cancelled", 123)).Matched.Should().BeFalse();
        await (await Send("unknown")).OrderStatus.Should().BeEqualTo("Processing");
        var held = await Send("pending/unassigned");
        await held.OrderStatus.Should().BeEqualTo("Processing");
        await held.Message.Should().Contain("Payment hold");
        await (await Send("delivered")).OrderStatus.Should().BeEqualTo("Processing");

        await admin.RecordAdvancePaymentAsync(order.Id, PaymentMethod.BankTransfer, 100m, "verified");
        await (await Send("pending/unassigned")).OrderStatus.Should().BeEqualTo("InTransit");
        await (await Send("hold")).OrderStatus.Should().BeEqualTo("InTransit");
        await (await Send("cancelled_approval_pending")).OrderStatus.Should().BeEqualTo("InTransit");
        await (await Send("partial_delivered")).OrderStatus.Should().BeEqualTo("InTransit");
        await (await Send("returned")).OrderStatus.Should().BeEqualTo("Cancelled");
        await (await Send("returned")).Duplicate.Should().BeTrue();
        await (await Send("delivered")).OrderStatus.Should().BeEqualTo("Cancelled");

        var stock = await db.InventoryItems.AsNoTracking().SingleAsync(i => i.ProductVariantId == variantId);
        await stock.QuantityOnHand.Should().BeEqualTo(onHand);
        await stock.QuantityReserved.Should().BeEqualTo(reserved);
        var cancelled = await db.Orders.AsNoTracking().Include(o => o.Payments).SingleAsync(o => o.Id == order.Id);
        await cancelled.CodAmountToCollect.Should().BeEqualTo(0m);
        await OrderPaymentState.RecordedCodCollection(cancelled).Should().BeEqualTo(0m);
        await OrderPaymentState.TotalAdvancePaid(cancelled).Should().BeEqualTo(100m);
    }
}
