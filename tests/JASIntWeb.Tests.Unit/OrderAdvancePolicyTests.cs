using JASIntWeb.Client.Dtos;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;

namespace JASIntWeb.Tests.Unit;

public class OrderAdvancePolicyTests
{
    private static DeliverySettings LocationRates() => new()
    {
        HubCityFee = 80m, OutsideFee = 130m,
        DeliveryRateRules = [new() { District = "Khulna", Thana = "Khulna Sadar", Fee = 0m }, new() { District = "Barishal", Fee = 100m }]
    };

    [Test]
    [Arguments("Khulna", "Khulna Sadar", 0)]
    [Arguments(" khulna ", " KHULNA SADAR ", 0)]
    [Arguments("Khulna", "Dighalia", 130)]
    [Arguments("Khulna", null, 130)]
    [Arguments("Barishal", "Bakerganj", 100)]
    [Arguments("Barishal", null, 100)]
    [Arguments("Patuakhali", "Patuakhali Sadar", 130)]
    [Arguments("Dhaka", "Gulshan", 130)]
    [Arguments(null, null, 130)]
    public async Task LocationRules_MatchThanaOrDistrictWithNationwideFallback(string? district, string? thana, int expected)
        => await OrderAdvancePolicy.DeliveryCharge(LocationRates(), district, thana, 1000m).Should().BeEqualTo(expected);

    [Test]
    public async Task ThanaRate_TakesPriorityRegardlessOfRuleOrder()
    {
        var settings = LocationRates();
        settings.DeliveryRateRules.Insert(0, new() { District = "Khulna", Fee = 90m });
        await OrderAdvancePolicy.DeliveryCharge(settings, "Khulna", "Khulna Sadar", 1000m).Should().BeEqualTo(0m);
        await OrderAdvancePolicy.DeliveryCharge(settings, "Khulna", "Dighalia", 1000m).Should().BeEqualTo(90m);
        settings.DeliveryRateRules.Reverse();
        await OrderAdvancePolicy.DeliveryCharge(settings, "Khulna", "Khulna Sadar", 1000m).Should().BeEqualTo(0m);
    }

    [Test]
    public async Task FreeThreshold_StillOverridesLocationRates()
    {
        var settings = LocationRates(); settings.FreeDeliveryThreshold = 5000m;
        await OrderAdvancePolicy.DeliveryCharge(settings, "Barishal", "Bakerganj", 4999m).Should().BeEqualTo(100m);
        await OrderAdvancePolicy.DeliveryCharge(settings, "Barishal", "Bakerganj", 5000m).Should().BeEqualTo(0m);
    }

    [Test]
    public async Task LocationRules_ValidateDistrictThanaFeeAndDuplicates()
    {
        await DeliveryRateRules.Validate(LocationRates().DeliveryRateRules).Should().BeNull();
        await DeliveryRateRules.Validate([new() { District = "Khulna", Thana = "Gulshan" }]).Should().NotBeNull();
        await DeliveryRateRules.Validate([new() { District = "Invalid" }]).Should().NotBeNull();
        await DeliveryRateRules.Validate([new() { District = "Khulna", Fee = -1m }]).Should().NotBeNull();
        await DeliveryRateRules.Validate([new() { District = "Khulna", Fee = 1.001m }]).Should().NotBeNull();
        await DeliveryRateRules.Validate([new() { District = "Khulna" }, new() { District = " khulna " }]).Should().NotBeNull();
    }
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
