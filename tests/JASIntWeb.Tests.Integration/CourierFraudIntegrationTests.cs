using System.Net;
using System.Text;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace JASIntWeb.Tests.Integration;

public class CourierFraudIntegrationTests : JasIntegrationTestBase
{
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
}
