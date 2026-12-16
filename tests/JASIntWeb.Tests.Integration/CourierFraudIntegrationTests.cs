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
        await settingsHtml.Contains("BD Courier Bearer API Key").Should().BeTrue();
    }

    [Test]
    public async Task SavingAppCustomization_PreservesSavedCourierFraudCredentials()
    {
        await using var scope = CreateScope();
        var adminService = scope.ServiceProvider.GetRequiredService<AdminService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await adminService.SaveCourierFraudSettingsAsync(new CourierFraudSettingsInput
        {
            BdCourierApiUrl = "https://api.bdcourier.com/courier-check",
            BdCourierApiKey = "secret-bd-key",
            SteadfastApiKey = "sf-key",
            SteadfastSecretKey = "sf-secret"
        });

        await adminService.SaveAppCustomizationAsync(
            new AppCustomization { StoreName = "JAS Custom" },
            googleSiteVerification: null,
            facebookDomainVerification: null);

        db.ChangeTracker.Clear();
        var saved = (await db.DeliverySettings.AsNoTracking().FirstAsync()).Customization;
        await saved.StoreName.Should().BeEqualTo("JAS Custom");
        await saved.BdCourierApiKey.Should().BeEqualTo("secret-bd-key");
        await saved.SteadfastApiKey.Should().BeEqualTo("sf-key");
        await saved.SteadfastSecretKey.Should().BeEqualTo("sf-secret");
    }

    [Test]
    public async Task CheckPhoneAsync_CombinesMockedCourierApisWithStoreOrderHistory()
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
            BdCourierApiKey = "bd-test-token",
            SteadfastApiKey = "sf-api",
            SteadfastSecretKey = "sf-secret"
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
        await report.Couriers.Any(c => c.ProviderKey == "pathao" && c.SourceLabel == "BD Courier").Should().BeTrue();
        await report.TotalParcels.Should().BeEqualTo(20);
        await report.TotalDelivered.Should().BeEqualTo(18);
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
            else if (url.Contains("bdcourier.com", StringComparison.OrdinalIgnoreCase))
            {
                payload = """{"status":"success","data":{"pathao":{"name":"Pathao","total_parcel":10,"success_parcel":9,"cancelled_parcel":1,"success_ratio":90.0},"steadfast":{"name":"Steadfast","total_parcel":10,"success_parcel":9,"cancelled_parcel":1,"success_ratio":90.0}}}""";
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
