using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Client.Dtos;
using JASIntWeb.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace JASIntWeb.Tests.Integration.Services;

public class DeliverySettingsServiceIntegrationTests : JasIntegrationTestBase
{
    [Test]
    public async Task LocationRules_PersistAndApplyToActualCheckoutAndPublicRates()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var settings = await db.DeliverySettings.SingleAsync();
        settings.OutsideFee = 130m;
        settings.RequireAdvanceForCOD = false;
        settings.FreeDeliveryThreshold = null;
        settings.DeliveryRateRules = [new() { District = "Khulna", Thana = "Khulna Sadar", Fee = 0m }, new() { District = "Barishal", Fee = 100m }];
        await db.SaveChangesAsync();
        await DeliverySettingsService.InvalidateCacheAsync(scope.ServiceProvider.GetRequiredService<HybridCache>());
        var service = scope.ServiceProvider.GetRequiredService<DeliverySettingsService>();
        await (await service.GetSettingsAsync()).DeliveryRateRules.Count.Should().BeEqualTo(2);
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        foreach (var (district, thana, expected) in new[] { ("Khulna", "Khulna Sadar", 0m), ("Khulna", "Dighalia", 130m), ("Barishal", "Bakerganj", 100m) })
        {
            var placed = (await shop.CheckoutAsync(null, new CheckoutRequest
            {
                RequestId = Guid.NewGuid(), Items = [new(1, 1)], CustomerName = "Delivery Rule Test", PhoneNumber = "01712345678",
                Address = "Test address", District = district, Thana = thana, City = thana, PaymentMethod = "COD"
            })).Unwrap();
            await placed.DeliveryCharge.Should().BeEqualTo(expected);
            var stored = await db.Orders.AsNoTracking().SingleAsync(o => o.Id == placed.OrderId);
            await stored.DeliveryCharge.Should().BeEqualTo(expected);
        }
        using var client = AnonymousClient;
        var rates = await client.GetFromJsonAsync<DeliveryRatesDto>("/api/cart/delivery-rates");
        await rates!.OutsideKhulna.Should().BeEqualTo(130m);
        await rates.LocationRules!.Count.Should().BeEqualTo(2);
    }

    [Test]
    public async Task RuleCollection_InPlaceEditsArePersisted()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var settings = await db.DeliverySettings.SingleAsync();
        settings.DeliveryRateRules.Add(new() { District = "Barishal", Fee = 100m });
        await db.SaveChangesAsync();
        settings.DeliveryRateRules[0].Fee = 90m;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await (await db.DeliverySettings.SingleAsync()).DeliveryRateRules[0].Fee.Should().BeEqualTo(90m);
    }

    [Test]
    public async Task AdminRules_SsrAddsRowsSavesAndRejectsDuplicateScopes()
    {
        using var factory = new DeliveryFormFactory();
        using var client = factory.CreateAdminClient();
        var fields = new Dictionary<string, string>
        {
            ["settings.HubDistrict"] = "Khulna", ["settings.HubCity"] = "Khulna Sadar",
            ["settings.HubCityFee"] = "0", ["settings.OutsideFee"] = "130", ["settings.LimitHubRateToCity"] = "true",
            ["settings.BkashNumber"] = "01712345678", ["settings.NagadNumber"] = "01712345678"
        };
        var added = await Submit("add");
        await added.Should().Contain("settings.DeliveryRateRules[0].District");
        fields["settings.DeliveryRateRules[0].District"] = "Khulna";
        fields["settings.DeliveryRateRules[0].Thana"] = "Khulna Sadar";
        fields["settings.DeliveryRateRules[0].Fee"] = "0";
        await (await Submit("add")).Should().Contain("settings.DeliveryRateRules[1].District");
        fields["settings.DeliveryRateRules[1].District"] = "Barishal";
        fields["settings.DeliveryRateRules[1].Fee"] = "100";
        await (await Submit(null)).Should().Contain("Settings Updated!");
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var settings = await db.DeliverySettings.AsNoTracking().SingleAsync();
        await settings.DeliveryRateRules.Count.Should().BeEqualTo(2);
        fields["settings.DeliveryRateRules[1].District"] = "Khulna";
        fields["settings.DeliveryRateRules[1].Thana"] = "Khulna Sadar";
        await (await Submit(null)).Should().Contain("already have a delivery rule");
        await (await db.DeliverySettings.AsNoTracking().SingleAsync()).DeliveryRateRules[1].District.Should().BeEqualTo("Barishal");

        async Task<string> Submit(string? action)
        {
            var html = await client.GetStringAsync("/admin/settings/delivery");
            var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(token);
            fields["_handler"] = "delivery-settings";
            if (action is null) fields.Remove("RuleAction"); else fields["RuleAction"] = action;
            var response = await client.PostAsync("/admin/settings/delivery", new FormUrlEncodedContent(fields));
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync();
        }
    }

    private sealed class DeliveryFormFactory : JasWebApplicationFactory
    {
        protected override bool UseRealAntiforgery => true;
    }
    [Test]
    public async Task GetSettingsAsync_ReturnsDatabaseDeliverySettings()
    {
        await using var scope = CreateScope();
        var deliveryService = scope.ServiceProvider.GetRequiredService<DeliverySettingsService>();

        var settings = await deliveryService.GetSettingsAsync();

        await settings.Should().NotBeNull();
        await settings.HubDistrict.Should().BeEqualTo("Khulna");
    }

    [Test]
    public async Task CalculateDeliveryChargeAsync_InsideKhulna_AppliesHubFee()
    {
        await using var scope = CreateScope();
        var deliveryService = scope.ServiceProvider.GetRequiredService<DeliverySettingsService>();

        var charge = await deliveryService.CalculateDeliveryChargeAsync("Khulna", 1000m);
        var settings = await deliveryService.GetSettingsAsync();

        await charge.Should().BeEqualTo(settings.HubCityFee);
    }

    [Test]
    public async Task CalculateDeliveryChargeAsync_OutsideKhulna_AppliesOutsideFee()
    {
        await using var scope = CreateScope();
        var deliveryService = scope.ServiceProvider.GetRequiredService<DeliverySettingsService>();

        var charge = await deliveryService.CalculateDeliveryChargeAsync("Dhaka", 1000m);
        var settings = await deliveryService.GetSettingsAsync();

        await charge.Should().BeEqualTo(settings.OutsideFee);
    }
}
