using JASIntWeb.Client.Dtos;

namespace JASIntWeb.Services;

public static class OrderAdvancePolicy
{
    public static bool IsHubRate(DeliverySettings settings, string? district, string? city) =>
        SameArea(district, settings.HubDistrict)
        && (!settings.LimitHubRateToCity || SameArea(city, settings.HubCity));

    public static decimal DeliveryCharge(DeliverySettings settings, string? district, string? city, decimal subtotal) =>
        settings.FreeDeliveryThreshold is > 0m && subtotal >= settings.FreeDeliveryThreshold.Value
            ? 0m : IsHubRate(settings, district, city) ? settings.HubCityFee : settings.OutsideFee;

    public static decimal Required(DeliverySettings settings, IEnumerable<CartItemDto> items,
        string? district, string? city, decimal chargeAfterDiscount, decimal total)
    {
        var defaultAmount = settings.AdvanceBasis == AdvanceBasis.DeliveryCharge
            ? chargeAfterDiscount : settings.AdvanceAmount;
        var waived = settings.WaiveHubCityAdvance && SameArea(district, settings.HubDistrict) && SameArea(city, settings.HubCity);
        var storeMinimum = settings.RequireAdvanceForCOD && !waived ? defaultAmount : 0m;
        var productAdvances = items.Where(item => item.RequireAdvanceForCOD)
            .Select(item => (Amount: item.CodAdvanceAmount ?? defaultAmount, item.Quantity));
        var productMinimum = settings.ProductAdvanceStrategy == ProductAdvanceStrategy.Sum
            ? productAdvances.Sum(item => item.Amount * item.Quantity)
            : productAdvances.Select(item => item.Amount).DefaultIfEmpty().Max();
        return decimal.Round(Math.Clamp(Math.Max(storeMinimum, productMinimum), 0m, Math.Max(0m, total)), 2);
    }

    public static decimal ForExistingOrder(DeliverySettings settings, Order order) =>
        order.RequiredAdvanceAmount ?? (settings.RequireAdvanceForCOD || order.RequiresProductAdvanceForCOD
            ? Math.Clamp(settings.AdvanceAmount, 0m, Math.Max(0m, order.Total)) : 0m);

    private static bool SameArea(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) && !string.IsNullOrWhiteSpace(second)
        && string.Equals(first.Trim(), second.Trim(), StringComparison.OrdinalIgnoreCase);
}
