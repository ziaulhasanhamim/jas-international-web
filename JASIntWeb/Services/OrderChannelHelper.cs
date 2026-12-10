namespace JASIntWeb.Services;

public sealed record OrderChannelInfo(string Slug, string Label, string BadgeClass);

public static class OrderChannelHelper
{
    public static readonly IReadOnlyList<OrderChannelInfo> ManualChannels =
    [
        new("whatsapp", "WhatsApp", "badge-emerald"),
        new("phone", "Phone Call", "badge-blue"),
        new("messenger", "Messenger", "badge-purple"),
        new("showroom", "Showroom", "badge-amber"),
        new("admin_manual", "Manual Order", "badge-slate")
    ];

    private static readonly Dictionary<string, OrderChannelInfo> ChannelsBySlug =
        ManualChannels.ToDictionary(c => c.Slug, StringComparer.OrdinalIgnoreCase);

    public static string NormalizeSlug(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "whatsapp";
        var trimmed = raw.Trim().ToLowerInvariant();
        return ChannelsBySlug.ContainsKey(trimmed) ? ChannelsBySlug[trimmed].Slug : "admin_manual";
    }

    public static OrderChannelInfo? GetManualChannel(Order order)
    {
        if (!string.IsNullOrWhiteSpace(order.UtmSource)
            && ChannelsBySlug.TryGetValue(order.UtmSource.Trim(), out var info))
        {
            return info;
        }

        if (string.Equals(order.UtmMedium, "admin_order", StringComparison.OrdinalIgnoreCase))
        {
            return ChannelsBySlug["admin_manual"];
        }

        return null;
    }

    public static string GetDisplayLabel(Order order) =>
        GetManualChannel(order)?.Label ?? "Website";
}
