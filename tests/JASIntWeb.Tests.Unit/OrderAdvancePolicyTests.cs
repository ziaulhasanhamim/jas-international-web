using JASIntWeb.Client.Dtos;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;

namespace JASIntWeb.Tests.Unit;

public class OrderAdvancePolicyTests
{
    [Test]
    public async Task FixedAdvance_WaivesOnlyHubCity_AndKeepsProductMinimum()
    {
        var settings = new DeliverySettings
        {
            AdvanceAmount = 130m, HubDistrict = "Khulna", HubCity = "Khulna Sadar",
            WaiveHubCityAdvance = true, LimitHubRateToCity = true, HubCityFee = 0m, OutsideFee = 130m
        };
        await OrderAdvancePolicy.Required(settings, [], "Khulna", "Khulna Sadar", 0m, 1000m).Should().BeEqualTo(0m);
        await OrderAdvancePolicy.Required(settings, [], "Khulna", "Dighalia", 130m, 1000m).Should().BeEqualTo(130m);
        await OrderAdvancePolicy.Required(settings, [Item(1, 240m)], "Khulna", "Khulna Sadar", 0m, 1000m)
            .Should().BeEqualTo(240m);
        await OrderAdvancePolicy.DeliveryCharge(settings, "Khulna", "Dighalia", 1000m).Should().BeEqualTo(130m);
    }

    [Test]
    public async Task DeliveryChargeBasis_UsesDiscountedCharge_AndSumAccountsForQuantity()
    {
        var settings = new DeliverySettings { AdvanceBasis = AdvanceBasis.DeliveryCharge };
        var cart = new[] { Item(2, 170m), Item(1, 280m) };
        await OrderAdvancePolicy.Required(settings, [], "Dhaka", "Gulshan", 0m, 1000m).Should().BeEqualTo(0m);
        await OrderAdvancePolicy.Required(settings, cart, "Dhaka", "Gulshan", 130m, 1000m).Should().BeEqualTo(280m);

        settings.ProductAdvanceStrategy = ProductAdvanceStrategy.Sum;
        await OrderAdvancePolicy.Required(settings, cart, "Dhaka", "Gulshan", 130m, 1000m).Should().BeEqualTo(620m);
        await OrderAdvancePolicy.Required(settings, cart, "Dhaka", "Gulshan", 130m, 500m).Should().BeEqualTo(500m);
    }

    private static CartItemDto Item(int quantity, decimal minimum) =>
        new(1, "Test product", "", "", "", 1000m, quantity, 10, true)
        {
            RequireAdvanceForCOD = true, CodAdvanceAmount = minimum
        };
}
