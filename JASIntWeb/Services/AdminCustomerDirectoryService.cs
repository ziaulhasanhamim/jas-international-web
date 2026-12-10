using System.Security.Cryptography;
using System.Text;

namespace JASIntWeb.Services;

public sealed record CustomerProductRollup(
    int ProductVariantId,
    string ProductName,
    string VariantName,
    int TotalQuantity,
    decimal TotalSpend,
    int OrderCount,
    DateTimeOffset LastOrderedAt);

public sealed record CustomerAddressSnapshot(
    string CustomerName,
    string PhoneNumber,
    string? Email,
    string Division,
    string District,
    string Thana,
    string FullAddress,
    DateTimeOffset LastUsedAt);

public sealed record AdminCustomerSummary(
    string CustomerKey,
    string DisplayName,
    string PhoneNumber,
    string NormalizedPhone,
    string WhatsAppDigits,
    string? Email,
    int? UserId,
    string LatestDivision,
    string LatestDistrict,
    string LatestThana,
    string LatestFullAddress,
    int OrderCount,
    int NonCancelledOrderCount,
    int CancelledOrderCount,
    int TotalUnitsOrdered,
    decimal TotalSpent,
    decimal TotalPaid,
    DateTimeOffset FirstOrderAt,
    DateTimeOffset LastOrderAt,
    int LastOrderId,
    bool HasManualOrder,
    IReadOnlyList<string> Channels,
    IReadOnlyList<CustomerProductRollup> TopOrderedItems,
    int DistinctProductCount);

public sealed record AdminCustomerDirectoryKpis(
    int TotalCustomers,
    int RepeatCustomers,
    int TotalOrders,
    decimal TotalOrderedRevenue);

public sealed record AdminCustomerDirectoryResult(
    AdminCustomerDirectoryKpis Kpis,
    IReadOnlyList<AdminCustomerSummary> Items,
    int TotalFiltered,
    int Page,
    int PageSize);

public sealed record AdminCustomerOrderRow(
    int OrderId,
    DateTimeOffset CreatedAt,
    OrderStatus Status,
    OrderChannelInfo? ManualChannel,
    string ChannelLabel,
    string PaymentLabel,
    decimal Total,
    decimal PaidAmount,
    decimal RemainingDue,
    string RecipientName,
    string PhoneNumber,
    string District,
    string Thana,
    IReadOnlyList<(string ProductName, string VariantName, int Quantity, decimal LineTotal)> Items);

public sealed record AdminCustomerDetail(
    string CustomerKey,
    string DisplayName,
    string PhoneNumber,
    string NormalizedPhone,
    string WhatsAppDigits,
    string? Email,
    int? UserId,
    int OrderCount,
    int DeliveredOrderCount,
    int CancelledOrderCount,
    int TotalUnitsOrdered,
    decimal TotalSpent,
    decimal TotalPaid,
    DateTimeOffset FirstOrderAt,
    DateTimeOffset LastOrderAt,
    CustomerAddressSnapshot PrimaryAddress,
    IReadOnlyList<CustomerAddressSnapshot> Addresses,
    IReadOnlyList<CustomerProductRollup> ProductsOrdered,
    IReadOnlyList<AdminCustomerOrderRow> Orders);

public sealed record CustomerOrderPreset(
    string CustomerKey,
    string CustomerName,
    string PhoneNumber,
    string NormalizedPhone,
    string? Email,
    string Division,
    string District,
    string Thana,
    string StreetAddress,
    int OrderCount,
    DateTimeOffset LastOrderAt);

public sealed class AdminCustomerDirectoryService(IDbContextFactory<AppDbContext> dbFactory)
{
    private sealed record OrderProjection(
        int Id,
        DateTimeOffset CreatedAt,
        OrderStatus Status,
        decimal Total,
        decimal PaidAmount,
        int? UserId,
        string? UtmSource,
        string? UtmMedium,
        string CustomerName,
        string PhoneNumber,
        string? AddressEmail,
        string? UserEmail,
        string? UserPhone,
        string? UserFullName,
        string Division,
        string District,
        string Thana,
        string FullAddress,
        List<OrderItemProjection> Items,
        List<PaymentProjection> Payments);

    private sealed record OrderItemProjection(
        int ProductVariantId,
        string ProductName,
        string VariantName,
        int Quantity,
        decimal LineTotal);

    private sealed record PaymentProjection(
        PaymentMethod Method,
        PaymentStatus Status,
        decimal Amount);

    public static string NormalizePhone(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.Length == 13 && digits.StartsWith("8801", StringComparison.Ordinal))
        {
            return digits[2..];
        }
        if (digits.Length == 10 && digits.StartsWith('1'))
        {
            return "0" + digits;
        }
        return digits;
    }

    public static string ToWhatsAppDigits(string? raw)
    {
        var normalized = NormalizePhone(raw);
        if (normalized.Length == 11 && normalized.StartsWith("01", StringComparison.Ordinal))
        {
            return "88" + normalized;
        }
        return normalized;
    }

    public static string BuildCustomerKey(string? phone, string? email, int? userId, int fallbackOrderId)
    {
        var normalizedPhone = NormalizePhone(phone);
        if (normalizedPhone.Length >= 6)
        {
            return $"p-{normalizedPhone}";
        }

        if (!string.IsNullOrWhiteSpace(email))
        {
            var normalizedEmail = email.Trim().ToLowerInvariant();
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedEmail));
            return $"e-{Convert.ToHexString(hash)[..12].ToLowerInvariant()}";
        }

        if (userId.HasValue)
        {
            return $"u-{userId.Value}";
        }

        return $"o-{fallbackOrderId}";
    }

    public async Task<AdminCustomerDirectoryResult> GetDirectoryAsync(
        string? query = null,
        string? filter = null,
        string? sort = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var (orders, usersByPhone, usersByEmail) = await LoadProjectedOrdersAsync(db, ct);

        var groups = orders
            .GroupBy(o => ResolveKey(o))
            .Select(g => BuildGroupTuple(g, usersByPhone, usersByEmail))
            .ToList();

        var kpis = new AdminCustomerDirectoryKpis(
            TotalCustomers: groups.Count,
            RepeatCustomers: groups.Count(x => x.Summary.OrderCount >= 2),
            TotalOrders: orders.Count,
            TotalOrderedRevenue: groups.Sum(x => x.Summary.TotalSpent));

        IEnumerable<(AdminCustomerSummary Summary, List<string> SearchTerms)> filtered = groups;

        filtered = (filter ?? "").Trim().ToLowerInvariant() switch
        {
            "repeat" => filtered.Where(x => x.Summary.OrderCount >= 2),
            "manual" => filtered.Where(x => x.Summary.HasManualOrder),
            "registered" => filtered.Where(x => x.Summary.UserId.HasValue),
            "guest" => filtered.Where(x => !x.Summary.UserId.HasValue),
            _ => filtered
        };

        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            var qNormalizedPhone = NormalizePhone(q);
            filtered = filtered.Where(x =>
                x.Summary.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || x.Summary.PhoneNumber.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (qNormalizedPhone.Length >= 4 && x.Summary.NormalizedPhone.Contains(qNormalizedPhone, StringComparison.Ordinal))
                || (x.Summary.Email?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                || x.Summary.LatestDistrict.Contains(q, StringComparison.OrdinalIgnoreCase)
                || x.Summary.LatestThana.Contains(q, StringComparison.OrdinalIgnoreCase)
                || x.Summary.LatestFullAddress.Contains(q, StringComparison.OrdinalIgnoreCase)
                || x.SearchTerms.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        IEnumerable<AdminCustomerSummary> sorted = (sort ?? "").Trim().ToLowerInvariant() switch
        {
            "orders" => filtered.Select(x => x.Summary)
                .OrderByDescending(c => c.OrderCount)
                .ThenByDescending(c => c.TotalSpent)
                .ThenByDescending(c => c.LastOrderAt),
            "spent" => filtered.Select(x => x.Summary)
                .OrderByDescending(c => c.TotalSpent)
                .ThenByDescending(c => c.OrderCount)
                .ThenByDescending(c => c.LastOrderAt),
            "name" => filtered.Select(x => x.Summary)
                .OrderBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(c => c.LastOrderAt),
            _ => filtered.Select(x => x.Summary)
                .OrderByDescending(c => c.LastOrderAt)
                .ThenByDescending(c => c.LastOrderId)
        };

        var materialized = sorted.ToList();
        var normalizedPageSize = Math.Clamp(pageSize, 1, 100);
        var normalizedPage = Math.Max(1, page);
        var paged = materialized
            .Skip((normalizedPage - 1) * normalizedPageSize)
            .Take(normalizedPageSize)
            .ToList();

        return new AdminCustomerDirectoryResult(
            Kpis: kpis,
            Items: paged,
            TotalFiltered: materialized.Count,
            Page: normalizedPage,
            PageSize: normalizedPageSize);
    }

    public async Task<AdminCustomerDetail?> GetCustomerDetailAsync(string customerKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(customerKey)) return null;
        var cleanKey = customerKey.Trim();

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (orders, usersByPhone, usersByEmail) = await LoadProjectedOrdersAsync(db, ct);

        var matching = orders
            .Where(o => string.Equals(ResolveKey(o), cleanKey, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .ToList();

        if (matching.Count == 0) return null;

        var latest = matching[0];
        var earliest = matching[^1];
        var phone = matching.Select(o => o.PhoneNumber).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? "";
        var normalizedPhone = NormalizePhone(phone);
        var email = matching.Select(o => FirstNonEmpty(o.AddressEmail, o.UserEmail)).FirstOrDefault(e => e is not null);
        var displayName = matching.Select(o => FirstNonEmpty(o.CustomerName, o.UserFullName)).FirstOrDefault(n => n is not null) ?? "Guest Customer";
        var userId = matching.Select(o => o.UserId).FirstOrDefault(id => id.HasValue)
            ?? (normalizedPhone.Length >= 6 && usersByPhone.TryGetValue(normalizedPhone, out var uidFromPhone) ? (int?)uidFromPhone : null)
            ?? (email is not null && usersByEmail.TryGetValue(email.ToLowerInvariant(), out var uidFromEmail) ? (int?)uidFromEmail : null);

        var nonCancelled = matching.Where(o => o.Status != OrderStatus.Cancelled).ToList();
        var deliveredCount = matching.Count(o => o.Status == OrderStatus.Delivered);
        var cancelledCount = matching.Count(o => o.Status == OrderStatus.Cancelled);
        var totalUnits = nonCancelled.Sum(o => o.Items.Sum(i => i.Quantity));
        var totalSpent = nonCancelled.Sum(o => o.Total);
        var totalPaid = nonCancelled.Sum(ComputeTotalPaid);

        var addresses = matching
            .Select(o => new CustomerAddressSnapshot(
                o.CustomerName,
                o.PhoneNumber,
                FirstNonEmpty(o.AddressEmail, o.UserEmail),
                o.Division,
                o.District,
                o.Thana,
                o.FullAddress,
                o.CreatedAt))
            .GroupBy(a => $"{a.FullAddress.Trim().ToLowerInvariant()}|{a.Thana.Trim().ToLowerInvariant()}|{a.District.Trim().ToLowerInvariant()}|{NormalizePhone(a.PhoneNumber)}")
            .Select(g => g.OrderByDescending(a => a.LastUsedAt).First())
            .ToList();

        var productsOrdered = BuildProductRollups(nonCancelled.Count > 0 ? nonCancelled : matching);

        var orderRows = matching.Select(o =>
        {
            var dummyOrder = ToLightOrder(o);
            var manualChannel = OrderChannelHelper.GetManualChannel(dummyOrder);
            var paid = ComputeTotalPaid(o);
            var remainingDue = o.Status == OrderStatus.Cancelled ? 0m : Math.Max(0m, o.Total - paid);

            return new AdminCustomerOrderRow(
                OrderId: o.Id,
                CreatedAt: o.CreatedAt,
                Status: o.Status,
                ManualChannel: manualChannel,
                ChannelLabel: manualChannel?.Label ?? "Website",
                PaymentLabel: OrderPaymentState.Label(dummyOrder),
                Total: o.Total,
                PaidAmount: paid,
                RemainingDue: remainingDue,
                RecipientName: o.CustomerName,
                PhoneNumber: o.PhoneNumber,
                District: o.District,
                Thana: o.Thana,
                Items: o.Items.Select(i => (i.ProductName, i.VariantName, i.Quantity, i.LineTotal)).ToList());
        }).ToList();

        return new AdminCustomerDetail(
            CustomerKey: cleanKey,
            DisplayName: displayName,
            PhoneNumber: phone,
            NormalizedPhone: normalizedPhone,
            WhatsAppDigits: ToWhatsAppDigits(phone),
            Email: email,
            UserId: userId,
            OrderCount: matching.Count,
            DeliveredOrderCount: deliveredCount,
            CancelledOrderCount: cancelledCount,
            TotalUnitsOrdered: totalUnits,
            TotalSpent: totalSpent,
            TotalPaid: totalPaid,
            FirstOrderAt: earliest.CreatedAt,
            LastOrderAt: latest.CreatedAt,
            PrimaryAddress: addresses[0],
            Addresses: addresses,
            ProductsOrdered: productsOrdered,
            Orders: orderRows);
    }

    public async Task<IReadOnlyList<CustomerOrderPreset>> SearchCustomerPresetsAsync(string? query, int limit = 8, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (orders, _, _) = await LoadProjectedOrdersAsync(db, ct);

        var presets = orders
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .GroupBy(o => ResolveKey(o))
            .Select(g =>
            {
                var latest = g.First();
                var normalized = NormalizePhone(latest.PhoneNumber);
                return new CustomerOrderPreset(
                    CustomerKey: g.Key,
                    CustomerName: FirstNonEmpty(latest.CustomerName, latest.UserFullName) ?? "",
                    PhoneNumber: !string.IsNullOrWhiteSpace(normalized) ? normalized : latest.PhoneNumber,
                    NormalizedPhone: normalized,
                    Email: g.Select(o => FirstNonEmpty(o.AddressEmail, o.UserEmail)).FirstOrDefault(e => e is not null),
                    Division: latest.Division,
                    District: latest.District,
                    Thana: latest.Thana,
                    StreetAddress: latest.FullAddress,
                    OrderCount: g.Count(),
                    LastOrderAt: latest.CreatedAt);
            });

        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            var qPhone = NormalizePhone(q);
            presets = presets.Where(p =>
                p.CustomerName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || p.PhoneNumber.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (qPhone.Length >= 3 && p.NormalizedPhone.Contains(qPhone, StringComparison.Ordinal))
                || (p.Email?.Contains(q, StringComparison.OrdinalIgnoreCase) == true));
        }

        return presets
            .Take(Math.Clamp(limit, 1, 20))
            .ToList();
    }

    public async Task<CustomerOrderPreset?> GetCustomerPresetByPhoneAsync(string? phone, CancellationToken ct = default)
    {
        var normalized = NormalizePhone(phone);
        if (normalized.Length < 6) return null;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (orders, _, _) = await LoadProjectedOrdersAsync(db, ct);

        var matching = orders
            .Where(o => NormalizePhone(o.PhoneNumber) == normalized)
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .ToList();

        if (matching.Count > 0)
        {
            var latest = matching[0];
            return new CustomerOrderPreset(
                CustomerKey: $"p-{normalized}",
                CustomerName: FirstNonEmpty(latest.CustomerName, latest.UserFullName) ?? "",
                PhoneNumber: normalized,
                NormalizedPhone: normalized,
                Email: matching.Select(o => FirstNonEmpty(o.AddressEmail, o.UserEmail)).FirstOrDefault(e => e is not null),
                Division: latest.Division,
                District: latest.District,
                Thana: latest.Thana,
                StreetAddress: latest.FullAddress,
                OrderCount: matching.Count,
                LastOrderAt: latest.CreatedAt);
        }

        var users = await db.Users.AsNoTracking()
            .Where(u => u.PhoneNumber != null)
            .Select(u => new
            {
                u.Id,
                u.PhoneNumber,
                u.Email,
                Name = db.UserClaims
                    .Where(c => c.UserId == u.Id && c.ClaimType == "name")
                    .Select(c => c.ClaimValue)
                    .FirstOrDefault(),
                Address = db.DeliveryAddresses
                    .Where(a => a.CustomerId == u.Id)
                    .OrderByDescending(a => a.Id)
                    .Select(a => new { a.Division, a.District, a.Thana, a.City, a.FullAddress })
                    .FirstOrDefault()
            })
            .ToListAsync(ct);

        var matchedUser = users.FirstOrDefault(u => NormalizePhone(u.PhoneNumber) == normalized);
        if (matchedUser is null) return null;

        return new CustomerOrderPreset(
            CustomerKey: $"p-{normalized}",
            CustomerName: matchedUser.Name ?? "",
            PhoneNumber: normalized,
            NormalizedPhone: normalized,
            Email: matchedUser.Email,
            Division: string.IsNullOrWhiteSpace(matchedUser.Address?.Division) ? "Khulna" : matchedUser.Address.Division,
            District: string.IsNullOrWhiteSpace(matchedUser.Address?.District) ? "Khulna" : matchedUser.Address.District,
            Thana: string.IsNullOrWhiteSpace(matchedUser.Address?.Thana) ? (matchedUser.Address?.City ?? "Khulna Sadar") : matchedUser.Address.Thana,
            StreetAddress: matchedUser.Address?.FullAddress ?? "",
            OrderCount: 0,
            LastOrderAt: DateTimeOffset.UtcNow);
    }

    private static async Task<(
        List<OrderProjection> Orders,
        Dictionary<string, int> UsersByPhone,
        Dictionary<string, int> UsersByEmail)> LoadProjectedOrdersAsync(AppDbContext db, CancellationToken ct)
    {
        var orders = await db.Orders.AsNoTracking()
            .Select(o => new OrderProjection(
                o.Id,
                o.CreatedAt,
                o.Status,
                o.Total,
                o.PaidAmount,
                o.UserId,
                o.UtmSource,
                o.UtmMedium,
                o.DeliveryAddress != null ? o.DeliveryAddress.CustomerName : "Guest Customer",
                o.DeliveryAddress != null ? o.DeliveryAddress.PhoneNumber : "",
                o.DeliveryAddress != null ? o.DeliveryAddress.Email : null,
                o.User != null ? o.User.Email : null,
                o.User != null ? o.User.PhoneNumber : null,
                o.UserId.HasValue
                    ? db.UserClaims.Where(c => c.UserId == o.UserId.Value && c.ClaimType == "name").Select(c => c.ClaimValue).FirstOrDefault()
                    : null,
                o.DeliveryAddress != null && o.DeliveryAddress.Division != null ? o.DeliveryAddress.Division : "Khulna",
                o.DeliveryAddress != null ? o.DeliveryAddress.District : "Khulna",
                o.DeliveryAddress != null && o.DeliveryAddress.Thana != null
                    ? o.DeliveryAddress.Thana
                    : (o.DeliveryAddress != null ? o.DeliveryAddress.City : "Khulna Sadar"),
                o.DeliveryAddress != null ? o.DeliveryAddress.FullAddress : "",
                o.Items.Select(i => new OrderItemProjection(
                    i.ProductVariantId,
                    i.ProductName,
                    i.VariantName,
                    i.Quantity,
                    i.LineTotal)).ToList(),
                o.Payments.Select(p => new PaymentProjection(p.Method, p.Status, p.Amount)).ToList()))
            .ToListAsync(ct);

        var users = await db.Users.AsNoTracking()
            .Select(u => new { u.Id, u.PhoneNumber, u.Email })
            .ToListAsync(ct);

        var usersByPhone = new Dictionary<string, int>(StringComparer.Ordinal);
        var usersByEmail = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var u in users)
        {
            var np = NormalizePhone(u.PhoneNumber);
            if (np.Length >= 6 && !usersByPhone.ContainsKey(np))
            {
                usersByPhone[np] = u.Id;
            }
            if (!string.IsNullOrWhiteSpace(u.Email))
            {
                var ne = u.Email.Trim().ToLowerInvariant();
                if (!usersByEmail.ContainsKey(ne))
                {
                    usersByEmail[ne] = u.Id;
                }
            }
        }

        return (orders, usersByPhone, usersByEmail);
    }

    private static string ResolveKey(OrderProjection o) =>
        BuildCustomerKey(
            FirstNonEmpty(o.PhoneNumber, o.UserPhone),
            FirstNonEmpty(o.AddressEmail, o.UserEmail),
            o.UserId,
            o.Id);

    private static (AdminCustomerSummary Summary, List<string> SearchTerms) BuildGroupTuple(
        IGrouping<string, OrderProjection> group,
        Dictionary<string, int> usersByPhone,
        Dictionary<string, int> usersByEmail)
    {
        var ordered = group.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id).ToList();
        var latest = ordered[0];
        var earliest = ordered[^1];

        var phone = ordered.Select(o => FirstNonEmpty(o.PhoneNumber, o.UserPhone)).FirstOrDefault(p => p is not null) ?? "";
        var normalizedPhone = NormalizePhone(phone);
        var email = ordered.Select(o => FirstNonEmpty(o.AddressEmail, o.UserEmail)).FirstOrDefault(e => e is not null);
        var displayName = ordered.Select(o => FirstNonEmpty(o.CustomerName, o.UserFullName)).FirstOrDefault(n => n is not null) ?? "Guest Customer";
        var userId = ordered.Select(o => o.UserId).FirstOrDefault(id => id.HasValue)
            ?? (normalizedPhone.Length >= 6 && usersByPhone.TryGetValue(normalizedPhone, out var uidFromPhone) ? (int?)uidFromPhone : null)
            ?? (email is not null && usersByEmail.TryGetValue(email.ToLowerInvariant(), out var uidFromEmail) ? (int?)uidFromEmail : null);

        var nonCancelled = ordered.Where(o => o.Status != OrderStatus.Cancelled).ToList();
        var cancelledCount = ordered.Count - nonCancelled.Count;
        var rollups = BuildProductRollups(nonCancelled.Count > 0 ? nonCancelled : ordered);

        var channels = ordered
            .Select(o => OrderChannelHelper.GetDisplayLabel(ToLightOrder(o)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var hasManual = ordered.Any(o => OrderChannelHelper.GetManualChannel(ToLightOrder(o)) is not null);

        var searchTerms = ordered
            .SelectMany(o => o.Items.SelectMany(i => new[] { i.ProductName, i.VariantName }))
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var summary = new AdminCustomerSummary(
            CustomerKey: group.Key,
            DisplayName: displayName,
            PhoneNumber: phone,
            NormalizedPhone: normalizedPhone,
            WhatsAppDigits: ToWhatsAppDigits(phone),
            Email: email,
            UserId: userId,
            LatestDivision: latest.Division,
            LatestDistrict: latest.District,
            LatestThana: latest.Thana,
            LatestFullAddress: latest.FullAddress,
            OrderCount: ordered.Count,
            NonCancelledOrderCount: nonCancelled.Count,
            CancelledOrderCount: cancelledCount,
            TotalUnitsOrdered: nonCancelled.Sum(o => o.Items.Sum(i => i.Quantity)),
            TotalSpent: nonCancelled.Sum(o => o.Total),
            TotalPaid: nonCancelled.Sum(ComputeTotalPaid),
            FirstOrderAt: earliest.CreatedAt,
            LastOrderAt: latest.CreatedAt,
            LastOrderId: latest.Id,
            HasManualOrder: hasManual,
            Channels: channels,
            TopOrderedItems: rollups.Take(3).ToList(),
            DistinctProductCount: rollups.Count);

        return (summary, searchTerms);
    }

    private static List<CustomerProductRollup> BuildProductRollups(IEnumerable<OrderProjection> orders) =>
        orders
            .SelectMany(o => o.Items.Select(i => (Order: o, Item: i)))
            .GroupBy(x => (x.Item.ProductVariantId, x.Item.ProductName, x.Item.VariantName))
            .Select(g => new CustomerProductRollup(
                ProductVariantId: g.Key.ProductVariantId,
                ProductName: g.Key.ProductName,
                VariantName: g.Key.VariantName,
                TotalQuantity: g.Sum(x => x.Item.Quantity),
                TotalSpend: g.Sum(x => x.Item.LineTotal),
                OrderCount: g.Select(x => x.Order.Id).Distinct().Count(),
                LastOrderedAt: g.Max(x => x.Order.CreatedAt)))
            .OrderByDescending(p => p.TotalQuantity)
            .ThenByDescending(p => p.LastOrderedAt)
            .ToList();

    private static decimal ComputeTotalPaid(OrderProjection o)
    {
        var advance = o.Payments
            .Where(p => p.Status == PaymentStatus.Completed && OrderPaymentState.IsAdvanceMethod(p.Method))
            .Sum(p => p.Amount > 0m ? p.Amount : (p.Method == PaymentMethod.Bkash && o.PaidAmount > 0m ? o.PaidAmount : 0m));

        var cod = o.Payments
            .Where(p => p.Method == PaymentMethod.CashOnDelivery && p.Status == PaymentStatus.Completed)
            .Sum(p => p.Amount);

        return advance + cod;
    }

    private static Order ToLightOrder(OrderProjection o) => new()
    {
        Id = o.Id,
        CreatedAt = o.CreatedAt,
        Status = o.Status,
        DeliveryAddressId = 0,
        Subtotal = o.Total,
        DeliveryCharge = 0m,
        Total = o.Total,
        PaidAmount = o.PaidAmount,
        UtmSource = o.UtmSource,
        UtmMedium = o.UtmMedium,
        Payments = o.Payments.Select(p => new Payment
        {
            OrderId = o.Id,
            Method = p.Method,
            Status = p.Status,
            Amount = p.Amount
        }).ToList()
    };

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var value in candidates)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }
        return null;
    }
}
