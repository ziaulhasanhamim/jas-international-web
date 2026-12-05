using JASIntWeb.Client.Services;

namespace JASIntWeb.Services;

public static class DeliveryRateRules
{
    public static string? Validate(IReadOnlyList<DeliveryRateRule> rules)
    {
        if (rules.Count > 50) return "Use no more than 50 delivery rules.";
        var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            var district = rule.District?.Trim() ?? "";
            var thana = rule.Thana?.Trim() ?? "";
            if (!BangladeshLocationService.ThanasByDistrict.TryGetValue(district, out var thanas))
                return $"Rule {i + 1}: choose a district available at checkout.";
            if (thana.Length > 0 && !thanas.Contains(thana, StringComparer.OrdinalIgnoreCase))
                return $"Rule {i + 1}: choose a thana in {district}, or leave it blank for the whole district.";
            if (rule.Fee is < 0m or > 1000000m || decimal.Round(rule.Fee, 2) != rule.Fee)
                return $"Rule {i + 1}: enter a delivery fee of ৳0 or more, with up to two decimal places.";
            if (!scopes.Add($"{district}|{thana}")) return $"Rule {i + 1}: this district and thana already have a delivery rule.";
        }
        return null;
    }
}
