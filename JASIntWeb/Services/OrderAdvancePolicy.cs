using JASIntWeb.Client.Dtos;

namespace JASIntWeb.Services;

public static class OrderAdvancePolicy
{
    public static bool IsHubRate(DeliverySettings settings, string? district, string? city) =>
        SameArea(district, settings.HubDistrict)
        && (!settings.LimitHubRateToCity || SameArea(city, settings.HubCity));

    public static DeliveryRateRule? MatchingRule(DeliverySettings settings, string? district, string? thana) =>
        settings.DeliveryRateRules
            .Where(r => SameArea(r.District, district) && (string.IsNullOrWhiteSpace(r.Thana) || SameArea(r.Thana, thana)))
            .OrderByDescending(r => !string.IsNullOrWhiteSpace(r.Thana)).FirstOrDefault();

    public static decimal DeliveryCharge(DeliverySettings settings, string? district, string? city, decimal subtotal)
    {
        if (settings.FreeDeliveryThreshold is > 0m && subtotal >= settings.FreeDeliveryThreshold.Value) return 0m;
        if (settings.DeliveryRateRules.Count > 0) return MatchingRule(settings, district, city)?.Fee ?? settings.OutsideFee;
        return IsHubRate(settings, district, city) ? settings.HubCityFee : settings.OutsideFee;
    }

    public static string ZoneLabel(DeliverySettings settings, string? district, string? thana) =>
        MatchingRule(settings, district, thana) is { } rule ? AreaLabel(rule)
        : settings.DeliveryRateRules.Count == 0 && IsHubRate(settings, district, thana) ? HubLabel(settings) : "Nationwide";

    public static string AreaLabel(DeliveryRateRule rule) => string.IsNullOrWhiteSpace(rule.Thana)
        ? $"{rule.District} district" : $"{rule.Thana}, {rule.District}";

    public static string HubLabel(DeliverySettings settings) => settings.LimitHubRateToCity
        ? $"{settings.HubCity}, {settings.HubDistrict}" : $"{settings.HubDistrict} district";

    public static IReadOnlyList<DeliveryRateRule> DisplayRates(DeliverySettings settings) => settings.DeliveryRateRules.Count > 0
        ? settings.DeliveryRateRules : [new() { District = settings.HubDistrict, Thana = settings.LimitHubRateToCity ? settings.HubCity : null, Fee = settings.HubCityFee }];

    public static string RateDescription(DeliverySettings settings) => string.Join("; ",
        DisplayRates(settings).Select(r => $"{AreaLabel(r)}: ৳{r.Fee:N0}").Append($"all other areas: ৳{settings.OutsideFee:N0}"));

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
