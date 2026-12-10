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

public sealed record AdminCustomerInquiryRow(
    int InquiryId,
    int CustomerContactId,
    string CustomerKey,
    string CustomerName,
    string PhoneNumber,
    string NormalizedPhone,
    string WhatsAppDigits,
    string? MessengerHandle,
    bool IsVip,
    int? ProductId,
    int? ProductVariantId,
    string RequestedProductName,
    int DesiredQuantity,
    decimal? TargetPrice,
    string Channel,
    string ChannelLabel,
    CustomerInquiryType Type,
    CustomerInquiryStatus Status,
    string? Notes,
    DateOnly? FollowUpDate,
    DateTimeOffset CreatedAt,
    DateTimeOffset? NotifiedAt,
    int? ConvertedOrderId,
    int? CurrentAvailableStock,
    bool IsBackInStockNow);

public sealed record AdminInquiriesKpis(
    int ReadyToNotifyCount,
    int WaitingForStockCount,
    int DueFollowUpsCount,
    int ContactedCount,
    int ConvertedCount);

public sealed record AdminInquiriesBoardResult(
    AdminInquiriesKpis Kpis,
    IReadOnlyList<AdminCustomerInquiryRow> Items);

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
    int DistinctProductCount)
{
    public int? ContactId { get; init; }
    public bool IsVip { get; init; }
    public string? CompanyOrShopName { get; init; }
    public string? SourceChannel { get; init; }
    public string? AlternatePhone { get; init; }
    public string? MessengerHandle { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Notes { get; init; }
    public int OpenInquiryCount { get; init; }
    public int ReadyToNotifyInquiryCount { get; init; }
}

public sealed record AdminCustomerDirectoryKpis(
    int TotalCustomers,
    int RepeatCustomers,
    int TotalOrders,
    decimal TotalOrderedRevenue)
{
    public int VipCustomers { get; init; }
    public int SavedContacts { get; init; }
    public int CustomersWaitingForStock { get; init; }
}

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
    IReadOnlyList<AdminCustomerOrderRow> Orders)
{
    public int? ContactId { get; init; }
    public bool IsVip { get; init; }
    public string? CompanyOrShopName { get; init; }
    public string? SourceChannel { get; init; }
    public string? AlternatePhone { get; init; }
    public string? WhatsAppNumber { get; init; }
    public string? MessengerHandle { get; init; }
    public string? TagsText { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Notes { get; init; }
    public DateTimeOffset? LastContactedAt { get; init; }
    public IReadOnlyList<AdminCustomerInquiryRow> Inquiries { get; init; } = [];
}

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

    private sealed record ContactProjection(
        int Id,
        string FullName,
        string PhoneNumber,
        string NormalizedPhone,
        string? AlternatePhone,
        string? WhatsAppNumber,
        string? MessengerHandle,
        string? Email,
        string? CompanyOrShopName,
        string SourceChannel,
        bool IsVip,
        string? Tags,
        string? Division,
        string? District,
        string? Thana,
        string? FullAddress,
        string? Notes,
        DateTimeOffset? LastContactedAt,
        int? UserId,
        DateTimeOffset CreatedAt,
        DateTimeOffset? UpdatedAt);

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

    public static string ChannelLabel(string? slug) => (slug ?? "").Trim().ToLowerInvariant() switch
    {
        "whatsapp" => "WhatsApp",
        "phone" => "Phone Call",
        "messenger" => "Messenger",
        "showroom" => "Showroom",
        "website" => "Website",
        "referral" => "Referral",
        _ => "Manual"
    };

    public static string InquiryTypeLabel(CustomerInquiryType type) => type switch
    {
        CustomerInquiryType.OutOfStockRequest => "Out-of-Stock Request",
        CustomerInquiryType.ProductInquiry => "Product Inquiry",
        CustomerInquiryType.PreOrder => "Pre-Order",
        CustomerInquiryType.FollowUp => "Follow-Up",
        CustomerInquiryType.WarrantyOrSupport => "Warranty / Support",
        _ => type.ToString()
    };

    public static string InquiryStatusLabel(CustomerInquiryStatus status) => status switch
    {
        CustomerInquiryStatus.WaitingForStock => "Waiting for Stock",
        CustomerInquiryStatus.ReadyToNotify => "Ready to Notify",
        CustomerInquiryStatus.Contacted => "Contacted",
        CustomerInquiryStatus.ConvertedToOrder => "Converted to Order",
        CustomerInquiryStatus.Closed => "Closed",
        _ => status.ToString()
    };

    public static string BuildBackInStockWhatsAppUrl(
        string? phoneOrWhatsApp,
        string? customerName,
        string requestedProductName,
        bool isBackInStock,
        int? availableStock = null,
        string storeName = "JAS International")
    {
        var waDigits = ToWhatsAppDigits(phoneOrWhatsApp);
        if (string.IsNullOrWhiteSpace(waDigits)) return "#";
        var greeting = string.IsNullOrWhiteSpace(customerName) ? "Assalamu Alaikum" : $"Assalamu Alaikum {customerName.Trim()}";
        var body = isBackInStock
            ? $"{greeting}, good news from {storeName}! \"{requestedProductName}\" is now back in stock{(availableStock > 0 ? $" ({availableStock} available)" : "")}. Let us know if you would like to confirm your order."
            : $"{greeting}, following up from {storeName} regarding your request for \"{requestedProductName}\". How can we help you today?";
        return $"https://wa.me/{waDigits}?text={Uri.EscapeDataString(body)}";
    }

    public static IReadOnlyList<string> ParseTags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();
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
        var contacts = await LoadContactsAsync(db, ct);
        var inquiries = await LoadEnrichedInquiriesAsync(db, ct);

        var ordersByKey = orders.GroupBy(ResolveKey).ToDictionary(g => g.Key, g => g.ToList());
        var contactsByKey = contacts
            .GroupBy(c => $"p-{c.NormalizedPhone}")
            .ToDictionary(g => g.Key, g => g.First());
        var inquiriesByKey = inquiries
            .GroupBy(i => i.CustomerKey)
            .ToDictionary(g => g.Key, g => g.ToList());

        var allKeys = ordersByKey.Keys
            .Union(contactsByKey.Keys, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var groups = allKeys
            .Select(key => BuildUnifiedTuple(
                key,
                ordersByKey.GetValueOrDefault(key) ?? [],
                contactsByKey.GetValueOrDefault(key),
                inquiriesByKey.GetValueOrDefault(key) ?? [],
                usersByPhone,
                usersByEmail))
            .ToList();

        var kpis = new AdminCustomerDirectoryKpis(
            TotalCustomers: groups.Count,
            RepeatCustomers: groups.Count(x => x.Summary.OrderCount >= 2),
            TotalOrders: orders.Count,
            TotalOrderedRevenue: groups.Sum(x => x.Summary.TotalSpent))
        {
            VipCustomers = groups.Count(x => x.Summary.IsVip),
            SavedContacts = contacts.Count,
            CustomersWaitingForStock = groups.Count(x => x.Summary.OpenInquiryCount > 0)
        };

        IEnumerable<(AdminCustomerSummary Summary, List<string> SearchTerms)> filtered = groups;

        filtered = (filter ?? "").Trim().ToLowerInvariant() switch
        {
            "vip" => filtered.Where(x => x.Summary.IsVip),
            "saved" => filtered.Where(x => x.Summary.ContactId.HasValue),
            "waiting" => filtered.Where(x => x.Summary.OpenInquiryCount > 0),
            "repeat" => filtered.Where(x => x.Summary.OrderCount >= 2),
            "manual" => filtered.Where(x => x.Summary.HasManualOrder),
            "registered" => filtered.Where(x => x.Summary.UserId.HasValue),
            "guest" => filtered.Where(x => !x.Summary.UserId.HasValue && x.Summary.OrderCount > 0),
            _ => filtered
        };

        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            var qNormalizedPhone = NormalizePhone(q);
            filtered = filtered.Where(x =>
                x.Summary.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || x.Summary.PhoneNumber.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (x.Summary.AlternatePhone?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                || (qNormalizedPhone.Length >= 4 && (x.Summary.NormalizedPhone.Contains(qNormalizedPhone, StringComparison.Ordinal)
                    || NormalizePhone(x.Summary.AlternatePhone).Contains(qNormalizedPhone, StringComparison.Ordinal)))
                || (x.Summary.Email?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                || (x.Summary.CompanyOrShopName?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                || (x.Summary.MessengerHandle?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                || (x.Summary.Notes?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                || x.Summary.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase))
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
        var contacts = await LoadContactsAsync(db, ct);
        var inquiries = await LoadEnrichedInquiriesAsync(db, ct);

        var matchingOrders = orders
            .Where(o => string.Equals(ResolveKey(o), cleanKey, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .ToList();

        var contact = contacts.FirstOrDefault(c =>
            string.Equals($"p-{c.NormalizedPhone}", cleanKey, StringComparison.OrdinalIgnoreCase));

        var matchingInquiries = inquiries
            .Where(i => string.Equals(i.CustomerKey, cleanKey, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(i => i.IsBackInStockNow)
            .ThenByDescending(i => i.CreatedAt)
            .ToList();

        if (matchingOrders.Count == 0 && contact is null) return null;

        var phone = FirstNonEmpty(
            contact?.PhoneNumber,
            matchingOrders.Select(o => o.PhoneNumber).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p))) ?? "";
        var normalizedPhone = contact?.NormalizedPhone ?? NormalizePhone(phone);
        var waSource = FirstNonEmpty(contact?.WhatsAppNumber, phone);
        var email = FirstNonEmpty(
            contact?.Email,
            matchingOrders.Select(o => FirstNonEmpty(o.AddressEmail, o.UserEmail)).FirstOrDefault(e => e is not null));
        var displayName = FirstNonEmpty(
            contact?.FullName,
            matchingOrders.Select(o => FirstNonEmpty(o.CustomerName, o.UserFullName)).FirstOrDefault(n => n is not null)) ?? "Customer";
        var userId = contact?.UserId
            ?? matchingOrders.Select(o => o.UserId).FirstOrDefault(id => id.HasValue)
            ?? (normalizedPhone.Length >= 6 && usersByPhone.TryGetValue(normalizedPhone, out var uidFromPhone) ? (int?)uidFromPhone : null)
            ?? (email is not null && usersByEmail.TryGetValue(email.ToLowerInvariant(), out var uidFromEmail) ? (int?)uidFromEmail : null);

        var nonCancelled = matchingOrders.Where(o => o.Status != OrderStatus.Cancelled).ToList();
        var deliveredCount = matchingOrders.Count(o => o.Status == OrderStatus.Delivered);
        var cancelledCount = matchingOrders.Count(o => o.Status == OrderStatus.Cancelled);
        var totalUnits = nonCancelled.Sum(o => o.Items.Sum(i => i.Quantity));
        var totalSpent = nonCancelled.Sum(o => o.Total);
        var totalPaid = nonCancelled.Sum(ComputeTotalPaid);

        var addresses = matchingOrders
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

        if (contact is not null && !string.IsNullOrWhiteSpace(contact.FullAddress))
        {
            var contactAddr = new CustomerAddressSnapshot(
                contact.FullName,
                contact.PhoneNumber,
                contact.Email,
                contact.Division ?? "Khulna",
                contact.District ?? "Khulna",
                contact.Thana ?? "Khulna Sadar",
                contact.FullAddress,
                contact.UpdatedAt ?? contact.CreatedAt);
            if (!addresses.Any(a => string.Equals(a.FullAddress, contactAddr.FullAddress, StringComparison.OrdinalIgnoreCase)))
            {
                addresses.Insert(0, contactAddr);
            }
        }

        if (addresses.Count == 0)
        {
            addresses.Add(new CustomerAddressSnapshot(
                displayName,
                phone,
                email,
                contact?.Division ?? "Khulna",
                contact?.District ?? "Khulna",
                contact?.Thana ?? "Khulna Sadar",
                contact?.FullAddress ?? "No street address saved yet",
                contact?.CreatedAt ?? DateTimeOffset.UtcNow));
        }

        var productsOrdered = matchingOrders.Count > 0
            ? BuildProductRollups(nonCancelled.Count > 0 ? nonCancelled : matchingOrders)
            : [];

        var orderRows = matchingOrders.Select(o =>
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

        var firstAt = matchingOrders.Count > 0 ? matchingOrders[^1].CreatedAt : contact!.CreatedAt;
        var lastAt = matchingOrders.Count > 0 ? matchingOrders[0].CreatedAt : (contact!.UpdatedAt ?? contact.CreatedAt);

        return new AdminCustomerDetail(
            CustomerKey: cleanKey,
            DisplayName: displayName,
            PhoneNumber: phone,
            NormalizedPhone: normalizedPhone,
            WhatsAppDigits: ToWhatsAppDigits(waSource),
            Email: email,
            UserId: userId,
            OrderCount: matchingOrders.Count,
            DeliveredOrderCount: deliveredCount,
            CancelledOrderCount: cancelledCount,
            TotalUnitsOrdered: totalUnits,
            TotalSpent: totalSpent,
            TotalPaid: totalPaid,
            FirstOrderAt: firstAt,
            LastOrderAt: lastAt,
            PrimaryAddress: addresses[0],
            Addresses: addresses,
            ProductsOrdered: productsOrdered,
            Orders: orderRows)
        {
            ContactId = contact?.Id,
            IsVip = contact?.IsVip ?? false,
            CompanyOrShopName = contact?.CompanyOrShopName,
            SourceChannel = contact?.SourceChannel,
            AlternatePhone = contact?.AlternatePhone,
            WhatsAppNumber = contact?.WhatsAppNumber,
            MessengerHandle = contact?.MessengerHandle,
            TagsText = contact?.Tags,
            Tags = ParseTags(contact?.Tags),
            Notes = contact?.Notes,
            LastContactedAt = contact?.LastContactedAt,
            Inquiries = matchingInquiries
        };
    }

    public async Task<AdminInquiriesBoardResult> GetInquiriesAsync(
        string? filter = null,
        string? query = null,
        string? channel = null,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var all = await LoadEnrichedInquiriesAsync(db, ct);
        var todayBdt = DateOnly.FromDateTime(BangladeshTime.Now.DateTime);

        var kpis = new AdminInquiriesKpis(
            ReadyToNotifyCount: all.Count(i =>
                (i.Status == CustomerInquiryStatus.ReadyToNotify || (i.Status == CustomerInquiryStatus.WaitingForStock && i.IsBackInStockNow))),
            WaitingForStockCount: all.Count(i =>
                i.Status == CustomerInquiryStatus.WaitingForStock && !i.IsBackInStockNow),
            DueFollowUpsCount: all.Count(i =>
                i.Status is CustomerInquiryStatus.WaitingForStock or CustomerInquiryStatus.ReadyToNotify
                && i.FollowUpDate.HasValue && i.FollowUpDate.Value <= todayBdt),
            ContactedCount: all.Count(i => i.Status == CustomerInquiryStatus.Contacted),
            ConvertedCount: all.Count(i => i.Status == CustomerInquiryStatus.ConvertedToOrder));

        IEnumerable<AdminCustomerInquiryRow> filtered = all;

        filtered = (filter ?? "open").Trim().ToLowerInvariant() switch
        {
            "ready" => filtered.Where(i => i.Status == CustomerInquiryStatus.ReadyToNotify
                || (i.Status == CustomerInquiryStatus.WaitingForStock && i.IsBackInStockNow)),
            "waiting" => filtered.Where(i => i.Status == CustomerInquiryStatus.WaitingForStock && !i.IsBackInStockNow),
            "due" => filtered.Where(i =>
                i.Status is CustomerInquiryStatus.WaitingForStock or CustomerInquiryStatus.ReadyToNotify
                && i.FollowUpDate.HasValue && i.FollowUpDate.Value <= todayBdt),
            "contacted" => filtered.Where(i => i.Status == CustomerInquiryStatus.Contacted),
            "converted" => filtered.Where(i => i.Status == CustomerInquiryStatus.ConvertedToOrder),
            "closed" => filtered.Where(i => i.Status == CustomerInquiryStatus.Closed),
            "all" => filtered,
            _ => filtered.Where(i => i.Status is CustomerInquiryStatus.WaitingForStock or CustomerInquiryStatus.ReadyToNotify)
        };

        if (!string.IsNullOrWhiteSpace(channel))
        {
            var ch = channel.Trim().ToLowerInvariant();
            filtered = filtered.Where(i => string.Equals(i.Channel, ch, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            var qPhone = NormalizePhone(q);
            filtered = filtered.Where(i =>
                i.CustomerName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || i.PhoneNumber.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (qPhone.Length >= 3 && i.NormalizedPhone.Contains(qPhone, StringComparison.Ordinal))
                || (i.MessengerHandle?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                || i.RequestedProductName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (i.Notes?.Contains(q, StringComparison.OrdinalIgnoreCase) == true));
        }

        var items = filtered
            .OrderByDescending(i => i.IsBackInStockNow && i.Status is CustomerInquiryStatus.WaitingForStock or CustomerInquiryStatus.ReadyToNotify)
            .ThenByDescending(i => i.Status == CustomerInquiryStatus.ReadyToNotify)
            .ThenBy(i => i.FollowUpDate ?? DateOnly.MaxValue)
            .ThenByDescending(i => i.CreatedAt)
            .ToList();

        return new AdminInquiriesBoardResult(kpis, items);
    }

    public async Task<IReadOnlyList<CustomerOrderPreset>> SearchCustomerPresetsAsync(string? query, int limit = 8, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (orders, _, _) = await LoadProjectedOrdersAsync(db, ct);
        var contacts = await LoadContactsAsync(db, ct);

        var orderCountByKey = orders.GroupBy(ResolveKey).ToDictionary(g => g.Key, g => g.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id).ToList());
        var contactByKey = contacts.GroupBy(c => $"p-{c.NormalizedPhone}").ToDictionary(g => g.Key, g => g.First());

        var presets = new List<CustomerOrderPreset>();
        foreach (var key in orderCountByKey.Keys.Union(contactByKey.Keys, StringComparer.OrdinalIgnoreCase))
        {
            var keyOrders = orderCountByKey.GetValueOrDefault(key) ?? [];
            var latestOrder = keyOrders.FirstOrDefault();
            var contact = contactByKey.GetValueOrDefault(key);

            var name = FirstNonEmpty(contact?.FullName, latestOrder?.CustomerName, latestOrder?.UserFullName) ?? "";
            var phone = FirstNonEmpty(contact?.NormalizedPhone, NormalizePhone(latestOrder?.PhoneNumber), latestOrder?.PhoneNumber) ?? "";
            var normalized = NormalizePhone(phone);
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(normalized)) continue;

            presets.Add(new CustomerOrderPreset(
                CustomerKey: key,
                CustomerName: name,
                PhoneNumber: !string.IsNullOrWhiteSpace(normalized) ? normalized : phone,
                NormalizedPhone: normalized,
                Email: FirstNonEmpty(contact?.Email, latestOrder?.AddressEmail, latestOrder?.UserEmail),
                Division: FirstNonEmpty(contact?.Division, latestOrder?.Division) ?? "Khulna",
                District: FirstNonEmpty(contact?.District, latestOrder?.District) ?? "Khulna",
                Thana: FirstNonEmpty(contact?.Thana, latestOrder?.Thana) ?? "Khulna Sadar",
                StreetAddress: FirstNonEmpty(contact?.FullAddress, latestOrder?.FullAddress) ?? "",
                OrderCount: keyOrders.Count,
                LastOrderAt: latestOrder?.CreatedAt ?? contact?.UpdatedAt ?? contact?.CreatedAt ?? DateTimeOffset.UtcNow));
        }

        IEnumerable<CustomerOrderPreset> queryable = presets.OrderByDescending(p => p.LastOrderAt);
        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            var qPhone = NormalizePhone(q);
            queryable = queryable.Where(p =>
                p.CustomerName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || p.PhoneNumber.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (qPhone.Length >= 3 && p.NormalizedPhone.Contains(qPhone, StringComparison.Ordinal))
                || (p.Email?.Contains(q, StringComparison.OrdinalIgnoreCase) == true));
        }

        return queryable
            .Take(Math.Clamp(limit, 1, 20))
            .ToList();
    }

    public async Task<CustomerOrderPreset?> GetCustomerPresetByPhoneAsync(string? phone, CancellationToken ct = default)
    {
        var normalized = NormalizePhone(phone);
        if (normalized.Length < 6) return null;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (orders, _, _) = await LoadProjectedOrdersAsync(db, ct);
        var contact = await db.CustomerContacts.AsNoTracking()
            .FirstOrDefaultAsync(c => c.NormalizedPhone == normalized, ct);

        var matching = orders
            .Where(o => NormalizePhone(o.PhoneNumber) == normalized)
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .ToList();

        if (matching.Count > 0 || contact is not null)
        {
            var latest = matching.FirstOrDefault();
            return new CustomerOrderPreset(
                CustomerKey: $"p-{normalized}",
                CustomerName: FirstNonEmpty(contact?.FullName, latest?.CustomerName, latest?.UserFullName) ?? "",
                PhoneNumber: normalized,
                NormalizedPhone: normalized,
                Email: FirstNonEmpty(contact?.Email, matching.Select(o => FirstNonEmpty(o.AddressEmail, o.UserEmail)).FirstOrDefault(e => e is not null)),
                Division: FirstNonEmpty(contact?.Division, latest?.Division) ?? "Khulna",
                District: FirstNonEmpty(contact?.District, latest?.District) ?? "Khulna",
                Thana: FirstNonEmpty(contact?.Thana, latest?.Thana) ?? "Khulna Sadar",
                StreetAddress: FirstNonEmpty(contact?.FullAddress, latest?.FullAddress) ?? "",
                OrderCount: matching.Count,
                LastOrderAt: latest?.CreatedAt ?? contact?.UpdatedAt ?? contact?.CreatedAt ?? DateTimeOffset.UtcNow);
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

    private static async Task<List<ContactProjection>> LoadContactsAsync(AppDbContext db, CancellationToken ct) =>
        await db.CustomerContacts.AsNoTracking()
            .Select(c => new ContactProjection(
                c.Id, c.FullName, c.PhoneNumber, c.NormalizedPhone, c.AlternatePhone,
                c.WhatsAppNumber, c.MessengerHandle, c.Email, c.CompanyOrShopName,
                c.SourceChannel, c.IsVip, c.Tags, c.Division, c.District, c.Thana,
                c.FullAddress, c.Notes, c.LastContactedAt, c.UserId, c.CreatedAt, c.UpdatedAt))
            .ToListAsync(ct);

    private static async Task<List<AdminCustomerInquiryRow>> LoadEnrichedInquiriesAsync(AppDbContext db, CancellationToken ct)
    {
        var raw = await db.CustomerInquiries.AsNoTracking()
            .Where(i => i.CustomerContact != null)
            .Select(i => new
            {
                i.Id,
                i.CustomerContactId,
                CustomerName = i.CustomerContact!.FullName,
                PhoneNumber = i.CustomerContact.PhoneNumber,
                NormalizedPhone = i.CustomerContact.NormalizedPhone,
                WhatsAppNumber = i.CustomerContact.WhatsAppNumber,
                MessengerHandle = i.CustomerContact.MessengerHandle,
                IsVip = i.CustomerContact.IsVip,
                i.ProductId,
                i.ProductVariantId,
                i.RequestedProductName,
                i.DesiredQuantity,
                i.TargetPrice,
                i.Channel,
                i.Type,
                i.Status,
                i.Notes,
                i.FollowUpDate,
                i.CreatedAt,
                i.NotifiedAt,
                i.ConvertedOrderId,
                VariantStock = i.ProductVariantId.HasValue
                    ? db.InventoryItems
                        .Where(inv => inv.ProductVariantId == i.ProductVariantId.Value)
                        .Select(inv => (int?)(inv.QuantityOnHand - inv.QuantityReserved))
                        .FirstOrDefault()
                    : null,
                ProductStock = !i.ProductVariantId.HasValue && i.ProductId.HasValue
                    ? db.InventoryItems
                        .Where(inv => inv.ProductVariant != null
                            && inv.ProductVariant.ProductId == i.ProductId.Value
                            && inv.ProductVariant.IsActive && !inv.ProductVariant.IsDeleted)
                        .Sum(inv => (int?)(inv.QuantityOnHand - inv.QuantityReserved))
                    : null
            })
            .ToListAsync(ct);

        return raw.Select(r =>
        {
            var avail = r.ProductVariantId.HasValue ? r.VariantStock
                : (r.ProductId.HasValue ? r.ProductStock : null);
            var isBackInStock = avail is > 0;
            var waSource = FirstNonEmpty(r.WhatsAppNumber, r.PhoneNumber);
            var effectiveStatus = r.Status == CustomerInquiryStatus.WaitingForStock && isBackInStock
                ? CustomerInquiryStatus.ReadyToNotify
                : r.Status;

            return new AdminCustomerInquiryRow(
                InquiryId: r.Id,
                CustomerContactId: r.CustomerContactId,
                CustomerKey: $"p-{r.NormalizedPhone}",
                CustomerName: r.CustomerName,
                PhoneNumber: r.PhoneNumber,
                NormalizedPhone: r.NormalizedPhone,
                WhatsAppDigits: ToWhatsAppDigits(waSource),
                MessengerHandle: r.MessengerHandle,
                IsVip: r.IsVip,
                ProductId: r.ProductId,
                ProductVariantId: r.ProductVariantId,
                RequestedProductName: r.RequestedProductName,
                DesiredQuantity: r.DesiredQuantity,
                TargetPrice: r.TargetPrice,
                Channel: r.Channel,
                ChannelLabel: ChannelLabel(r.Channel),
                Type: r.Type,
                Status: effectiveStatus,
                Notes: r.Notes,
                FollowUpDate: r.FollowUpDate,
                CreatedAt: r.CreatedAt,
                NotifiedAt: r.NotifiedAt,
                ConvertedOrderId: r.ConvertedOrderId,
                CurrentAvailableStock: avail,
                IsBackInStockNow: isBackInStock);
        }).ToList();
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

    private static (AdminCustomerSummary Summary, List<string> SearchTerms) BuildUnifiedTuple(
        string key,
        List<OrderProjection> orders,
        ContactProjection? contact,
        List<AdminCustomerInquiryRow> inquiries,
        Dictionary<string, int> usersByPhone,
        Dictionary<string, int> usersByEmail)
    {
        var ordered = orders.OrderByDescending(o => o.CreatedAt).ThenByDescending(o => o.Id).ToList();
        var latest = ordered.FirstOrDefault();
        var earliest = ordered.LastOrDefault();

        var phone = FirstNonEmpty(contact?.PhoneNumber, ordered.Select(o => FirstNonEmpty(o.PhoneNumber, o.UserPhone)).FirstOrDefault(p => p is not null)) ?? "";
        var normalizedPhone = contact?.NormalizedPhone ?? NormalizePhone(phone);
        var waSource = FirstNonEmpty(contact?.WhatsAppNumber, phone);
        var email = FirstNonEmpty(contact?.Email, ordered.Select(o => FirstNonEmpty(o.AddressEmail, o.UserEmail)).FirstOrDefault(e => e is not null));
        var displayName = FirstNonEmpty(contact?.FullName, ordered.Select(o => FirstNonEmpty(o.CustomerName, o.UserFullName)).FirstOrDefault(n => n is not null)) ?? "Guest Customer";
        var userId = contact?.UserId
            ?? ordered.Select(o => o.UserId).FirstOrDefault(id => id.HasValue)
            ?? (normalizedPhone.Length >= 6 && usersByPhone.TryGetValue(normalizedPhone, out var uidFromPhone) ? (int?)uidFromPhone : null)
            ?? (email is not null && usersByEmail.TryGetValue(email.ToLowerInvariant(), out var uidFromEmail) ? (int?)uidFromEmail : null);

        var nonCancelled = ordered.Where(o => o.Status != OrderStatus.Cancelled).ToList();
        var cancelledCount = ordered.Count - nonCancelled.Count;
        var rollups = ordered.Count > 0 ? BuildProductRollups(nonCancelled.Count > 0 ? nonCancelled : ordered) : [];

        var channels = ordered
            .Select(o => OrderChannelHelper.GetDisplayLabel(ToLightOrder(o)))
            .ToList();
        if (contact is not null)
        {
            channels.Add(ChannelLabel(contact.SourceChannel));
        }
        channels = channels.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var hasManual = ordered.Any(o => OrderChannelHelper.GetManualChannel(ToLightOrder(o)) is not null)
            || (contact is not null && contact.SourceChannel is "whatsapp" or "phone" or "messenger" or "showroom");

        var searchTerms = ordered
            .SelectMany(o => o.Items.SelectMany(i => new[] { i.ProductName, i.VariantName }))
            .Concat(inquiries.Select(i => i.RequestedProductName))
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var openInquiries = inquiries.Count(i => i.Status is CustomerInquiryStatus.WaitingForStock or CustomerInquiryStatus.ReadyToNotify);
        var readyInquiries = inquiries.Count(i => i.Status == CustomerInquiryStatus.ReadyToNotify
            || (i.Status == CustomerInquiryStatus.WaitingForStock && i.IsBackInStockNow));

        var lastActivity = latest?.CreatedAt ?? contact?.UpdatedAt ?? contact?.CreatedAt ?? DateTimeOffset.UtcNow;
        if (inquiries.Count > 0)
        {
            var maxInq = inquiries.Max(i => i.CreatedAt);
            if (maxInq > lastActivity) lastActivity = maxInq;
        }

        var summary = new AdminCustomerSummary(
            CustomerKey: key,
            DisplayName: displayName,
            PhoneNumber: phone,
            NormalizedPhone: normalizedPhone,
            WhatsAppDigits: ToWhatsAppDigits(waSource),
            Email: email,
            UserId: userId,
            LatestDivision: FirstNonEmpty(contact?.Division, latest?.Division) ?? "Khulna",
            LatestDistrict: FirstNonEmpty(contact?.District, latest?.District) ?? "Khulna",
            LatestThana: FirstNonEmpty(contact?.Thana, latest?.Thana) ?? "Khulna Sadar",
            LatestFullAddress: FirstNonEmpty(contact?.FullAddress, latest?.FullAddress) ?? "",
            OrderCount: ordered.Count,
            NonCancelledOrderCount: nonCancelled.Count,
            CancelledOrderCount: cancelledCount,
            TotalUnitsOrdered: nonCancelled.Sum(o => o.Items.Sum(i => i.Quantity)),
            TotalSpent: nonCancelled.Sum(o => o.Total),
            TotalPaid: nonCancelled.Sum(ComputeTotalPaid),
            FirstOrderAt: earliest?.CreatedAt ?? contact?.CreatedAt ?? lastActivity,
            LastOrderAt: lastActivity,
            LastOrderId: latest?.Id ?? 0,
            HasManualOrder: hasManual,
            Channels: channels,
            TopOrderedItems: rollups.Take(3).ToList(),
            DistinctProductCount: rollups.Count)
        {
            ContactId = contact?.Id,
            IsVip = contact?.IsVip ?? false,
            CompanyOrShopName = contact?.CompanyOrShopName,
            SourceChannel = contact?.SourceChannel,
            AlternatePhone = contact?.AlternatePhone,
            MessengerHandle = contact?.MessengerHandle,
            Tags = ParseTags(contact?.Tags),
            Notes = contact?.Notes,
            OpenInquiryCount = openInquiries,
            ReadyToNotifyInquiryCount = readyInquiries
        };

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
