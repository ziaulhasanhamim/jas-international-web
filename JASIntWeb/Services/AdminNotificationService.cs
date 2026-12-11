using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace JASIntWeb.Services;

public sealed record AdminNotificationItem(
    string Id,
    string Category,
    string Severity,
    string Title,
    string Subtitle,
    string Href,
    DateTimeOffset Timestamp,
    string TimeLabel);

public sealed record AdminNotificationCounts(
    int PendingOrders,
    int UnconfirmedPayments,
    int OutOfStock,
    int LowStock,
    int PendingReviews,
    int BackInStockWaitlist,
    int BackInStockInquiries = 0,
    int DueFollowUps = 0);

public sealed record AdminNotificationSnapshot(
    string Signature,
    DateTimeOffset GeneratedAt,
    int LatestOrderId,
    int CriticalCount,
    int TotalCount,
    AdminNotificationCounts Counts,
    IReadOnlyList<AdminNotificationItem> Items);

public sealed class AdminNotificationService(IDbContextFactory<AppDbContext> dbFactory)
{
    private readonly ConcurrentDictionary<Guid, Channel<byte>> _subscribers = new();

    public void NotifyChanged()
    {
        foreach (var channel in _subscribers.Values)
        {
            channel.Writer.TryWrite(1);
        }
    }

    public NotificationSubscription Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        _subscribers[id] = channel;
        return new NotificationSubscription(id, channel, _subscribers);
    }

    public sealed class NotificationSubscription(
        Guid id,
        Channel<byte> channel,
        ConcurrentDictionary<Guid, Channel<byte>> subscribers) : IDisposable
    {
        public ChannelReader<byte> Reader => channel.Reader;

        public void Dispose()
        {
            subscribers.TryRemove(id, out _);
            channel.Writer.TryComplete();
        }
    }

    public async Task<AdminNotificationSnapshot> GetSnapshotAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var latestOrderId = await db.Orders.AsNoTracking()
            .OrderByDescending(o => o.Id)
            .Select(o => o.Id)
            .FirstOrDefaultAsync(ct);

        var pendingOrdersQuery = db.Orders.AsNoTracking()
            .Where(o => o.Status == OrderStatus.Pending);
        var pendingOrdersCount = await pendingOrdersQuery.CountAsync(ct);

        var recentPendingOrders = await pendingOrdersQuery
            .OrderByDescending(o => o.Id)
            .Take(6)
            .Select(o => new
            {
                o.Id,
                o.Total,
                o.CreatedAt,
                o.UtmSource,
                o.UtmMedium,
                CustomerName = o.DeliveryAddress != null ? o.DeliveryAddress.CustomerName : "Guest",
                City = o.DeliveryAddress != null ? (o.DeliveryAddress.Thana ?? o.DeliveryAddress.City) : "",
                AwaitingPayment = o.PaidAmount == 0m && o.Payments.Any(p =>
                    p.Method == PaymentMethod.Bkash && p.Status == PaymentStatus.Pending
                    && (p.Amount > 0m || !string.IsNullOrWhiteSpace(o.TransactionId) || !string.IsNullOrWhiteSpace(o.SenderPhoneNumber)))
            })
            .ToListAsync(ct);

        var unconfirmedPaymentQuery = db.Orders.AsNoTracking()
            .Where(o => o.Status != OrderStatus.Cancelled && o.Status != OrderStatus.Delivered
                && o.PaidAmount == 0m && o.Payments.Any(p => p.Method == PaymentMethod.Bkash && p.Status == PaymentStatus.Pending
                    && (p.Amount > 0m || !string.IsNullOrWhiteSpace(o.TransactionId) || !string.IsNullOrWhiteSpace(o.SenderPhoneNumber))));
        var unconfirmedPaymentsCount = await unconfirmedPaymentQuery.CountAsync(ct);

        var recentUnconfirmedPayments = await unconfirmedPaymentQuery
            .OrderByDescending(o => o.Id)
            .Take(5)
            .Select(o => new
            {
                o.Id,
                o.Total,
                o.TransactionId,
                o.CreatedAt,
                CustomerName = o.DeliveryAddress != null ? o.DeliveryAddress.CustomerName : "Guest"
            })
            .ToListAsync(ct);

        var activeStockQuery = db.InventoryItems.AsNoTracking()
            .Where(i => i.ProductVariant != null && i.ProductVariant.IsActive && !i.ProductVariant.IsDeleted
                && i.ProductVariant.Product != null && !i.ProductVariant.Product.IsDeleted);

        var outOfStockCount = await activeStockQuery
            .CountAsync(i => (i.QuantityOnHand - i.QuantityReserved) <= 0, ct);
        var lowStockCount = await activeStockQuery
            .CountAsync(i => (i.QuantityOnHand - i.QuantityReserved) > 0 && (i.QuantityOnHand - i.QuantityReserved) <= 5, ct);

        var outOfStockItems = await activeStockQuery
            .Where(i => (i.QuantityOnHand - i.QuantityReserved) <= 0)
            .OrderBy(i => i.ProductVariantId)
            .Take(6)
            .Select(i => new
            {
                i.ProductVariantId,
                ProductName = i.ProductVariant!.Product!.Name,
                Sku = i.ProductVariant.SKU,
                UpdatedAt = i.ProductVariant.UpdatedAt ?? i.ProductVariant.CreatedAt
            })
            .ToListAsync(ct);

        var lowStockItems = await activeStockQuery
            .Where(i => (i.QuantityOnHand - i.QuantityReserved) > 0 && (i.QuantityOnHand - i.QuantityReserved) <= 5)
            .OrderBy(i => i.QuantityOnHand - i.QuantityReserved)
            .ThenBy(i => i.ProductVariantId)
            .Take(4)
            .Select(i => new
            {
                i.ProductVariantId,
                ProductName = i.ProductVariant!.Product!.Name,
                Sku = i.ProductVariant.SKU,
                Available = i.QuantityOnHand - i.QuantityReserved,
                UpdatedAt = i.ProductVariant.UpdatedAt ?? i.ProductVariant.CreatedAt
            })
            .ToListAsync(ct);

        var pendingReviewsCount = await db.ProductReviews.AsNoTracking()
            .CountAsync(r => !r.IsApproved, ct);
        var recentPendingReviews = await db.ProductReviews.AsNoTracking()
            .Where(r => !r.IsApproved)
            .OrderByDescending(r => r.Id)
            .Take(3)
            .Select(r => new
            {
                r.Id,
                r.CustomerName,
                r.Rating,
                ProductName = r.Product != null ? r.Product.Name : "Product",
                r.CreatedAt
            })
            .ToListAsync(ct);

        var waitlistCount = await db.StockNotifications.AsNoTracking()
            .CountAsync(n => n.Status == StockNotificationStatus.Active || n.Status == StockNotificationStatus.Pending, ct);

        var openInquiries = await db.CustomerInquiries.AsNoTracking()
            .Where(i => i.CustomerContact != null
                && (i.Status == CustomerInquiryStatus.WaitingForStock || i.Status == CustomerInquiryStatus.ReadyToNotify))
            .Select(i => new
            {
                i.Id,
                i.RequestedProductName,
                i.Channel,
                i.FollowUpDate,
                i.CreatedAt,
                CustomerName = i.CustomerContact!.FullName,
                PhoneNumber = i.CustomerContact.PhoneNumber,
                NormalizedPhone = i.CustomerContact.NormalizedPhone,
                AvailableStock = i.ProductVariantId.HasValue
                    ? db.InventoryItems
                        .Where(inv => inv.ProductVariantId == i.ProductVariantId.Value)
                        .Select(inv => (int?)(inv.QuantityOnHand - inv.QuantityReserved))
                        .FirstOrDefault()
                    : (i.ProductId.HasValue
                        ? db.InventoryItems
                            .Where(inv => inv.ProductVariant != null && inv.ProductVariant.ProductId == i.ProductId.Value
                                && inv.ProductVariant.IsActive && !inv.ProductVariant.IsDeleted)
                            .Sum(inv => (int?)(inv.QuantityOnHand - inv.QuantityReserved))
                        : null)
            })
            .ToListAsync(ct);

        var todayBdt = DateOnly.FromDateTime(BangladeshTime.Now.DateTime);
        var restockedInquiries = openInquiries.Where(i => i.AvailableStock is > 0).ToList();
        var dueFollowUps = openInquiries.Where(i => i.FollowUpDate.HasValue && i.FollowUpDate.Value <= todayBdt).ToList();

        var items = new List<AdminNotificationItem>(32);
        var now = DateTimeOffset.UtcNow;

        foreach (var inq in restockedInquiries.OrderByDescending(x => x.Id).Take(6))
        {
            var ch = AdminCustomerDirectoryService.ChannelLabel(inq.Channel);
            items.Add(new AdminNotificationItem(
                Id: $"inquiry-restocked-{inq.Id}",
                Category: "inquiry_restocked",
                Severity: "critical",
                Title: $"Back in Stock · Notify {inq.CustomerName}",
                Subtitle: $"{inq.RequestedProductName} ({inq.AvailableStock} avail) · {inq.PhoneNumber} ({ch})",
                Href: "/admin/inquiries?filter=ready",
                Timestamp: inq.CreatedAt,
                TimeLabel: "Call / WhatsApp"));
        }

        foreach (var inq in dueFollowUps.OrderBy(x => x.FollowUpDate).Take(4))
        {
            if (items.Any(x => x.Id == $"inquiry-restocked-{inq.Id}")) continue;
            items.Add(new AdminNotificationItem(
                Id: $"follow-up-due-{inq.Id}",
                Category: "follow_up_due",
                Severity: "warning",
                Title: $"Follow-up Due · {inq.CustomerName}",
                Subtitle: $"{inq.RequestedProductName} · {inq.PhoneNumber}",
                Href: "/admin/inquiries?filter=due",
                Timestamp: inq.CreatedAt,
                TimeLabel: $"Due {inq.FollowUpDate:dd MMM}"));
        }

        foreach (var p in recentUnconfirmedPayments)
        {
            var trxLabel = string.IsNullOrWhiteSpace(p.TransactionId) ? "Receipt submitted" : $"TrxID {p.TransactionId}";
            items.Add(new AdminNotificationItem(
                Id: $"payment-review-{p.Id}",
                Category: "payment_review",
                Severity: "critical",
                Title: $"Verify bKash Payment · Order #{p.Id}",
                Subtitle: $"{p.CustomerName} · ৳{p.Total:N0} · {trxLabel}",
                Href: $"/admin/orders/{p.Id}",
                Timestamp: p.CreatedAt,
                TimeLabel: FormatBdtShort(p.CreatedAt)));
        }

        foreach (var o in recentPendingOrders)
        {
            if (o.AwaitingPayment && items.Any(x => x.Id == $"payment-review-{o.Id}"))
            {
                continue;
            }
            var channel = OrderChannelHelper.GetDisplayLabel(new Order
            {
                Status = OrderStatus.Pending,
                DeliveryAddressId = 0,
                Subtotal = o.Total,
                DeliveryCharge = 0m,
                Total = o.Total,
                UtmSource = o.UtmSource,
                UtmMedium = o.UtmMedium
            });
            items.Add(new AdminNotificationItem(
                Id: $"order-pending-{o.Id}",
                Category: "new_order",
                Severity: "critical",
                Title: $"New Order #{o.Id} ({channel})",
                Subtitle: $"{o.CustomerName}{(string.IsNullOrWhiteSpace(o.City) ? "" : $", {o.City}")} · ৳{o.Total:N0}",
                Href: $"/admin/orders/{o.Id}",
                Timestamp: o.CreatedAt,
                TimeLabel: FormatBdtShort(o.CreatedAt)));
        }

        foreach (var s in outOfStockItems)
        {
            items.Add(new AdminNotificationItem(
                Id: $"stock-out-{s.ProductVariantId}",
                Category: "stock_out",
                Severity: "critical",
                Title: $"Out of Stock: {s.ProductName}",
                Subtitle: $"SKU {s.Sku} · 0 available to sell",
                Href: $"/admin/inventory/{s.ProductVariantId}/edit",
                Timestamp: s.UpdatedAt,
                TimeLabel: "Restock needed"));
        }

        foreach (var s in lowStockItems)
        {
            items.Add(new AdminNotificationItem(
                Id: $"stock-low-{s.ProductVariantId}-{s.Available}",
                Category: "stock_low",
                Severity: "warning",
                Title: $"Low Stock ({s.Available} left): {s.ProductName}",
                Subtitle: $"SKU {s.Sku} · Running low",
                Href: $"/admin/inventory/{s.ProductVariantId}/edit",
                Timestamp: s.UpdatedAt,
                TimeLabel: $"{s.Available} remaining"));
        }

        foreach (var r in recentPendingReviews)
        {
            items.Add(new AdminNotificationItem(
                Id: $"review-pending-{r.Id}",
                Category: "review",
                Severity: "info",
                Title: $"Review Pending Approval ({r.Rating}★)",
                Subtitle: $"{r.CustomerName} on {r.ProductName}",
                Href: "/admin/reviews",
                Timestamp: r.CreatedAt,
                TimeLabel: FormatBdtShort(r.CreatedAt)));
        }

        if (waitlistCount > 0)
        {
            items.Add(new AdminNotificationItem(
                Id: $"waitlist-count-{waitlistCount}",
                Category: "waitlist",
                Severity: "info",
                Title: $"{waitlistCount} Back-in-Stock Alert Request{(waitlistCount == 1 ? "" : "s")}",
                Subtitle: "Customers waiting for out-of-stock products to restock",
                Href: "/admin/stock-notifications",
                Timestamp: now,
                TimeLabel: "Demand signal"));
        }

        var counts = new AdminNotificationCounts(
            PendingOrders: pendingOrdersCount,
            UnconfirmedPayments: unconfirmedPaymentsCount,
            OutOfStock: outOfStockCount,
            LowStock: lowStockCount,
            PendingReviews: pendingReviewsCount,
            BackInStockWaitlist: waitlistCount,
            BackInStockInquiries: restockedInquiries.Count,
            DueFollowUps: dueFollowUps.Count);

        var criticalCount = pendingOrdersCount + unconfirmedPaymentsCount + outOfStockCount + restockedInquiries.Count;
        var totalCount = criticalCount + lowStockCount + pendingReviewsCount + dueFollowUps.Count;

        var signature = ComputeSignature(latestOrderId, counts, items.Select(i => i.Id));

        return new AdminNotificationSnapshot(
            Signature: signature,
            GeneratedAt: now,
            LatestOrderId: latestOrderId,
            CriticalCount: criticalCount,
            TotalCount: totalCount,
            Counts: counts,
            Items: items);
    }

    public static string ComputeSignature(int latestOrderId, AdminNotificationCounts counts, IEnumerable<string> itemIds)
    {
        var signatureInput = string.Join("|",
            latestOrderId,
            counts.PendingOrders,
            counts.UnconfirmedPayments,
            counts.OutOfStock,
            counts.LowStock,
            counts.PendingReviews,
            counts.BackInStockWaitlist,
            counts.BackInStockInquiries,
            counts.DueFollowUps,
            string.Join(",", itemIds));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signatureInput)))[..16].ToLowerInvariant();
    }

    private static string FormatBdtShort(DateTimeOffset utc) =>
        BangladeshTime.ToBdt(utc).ToString("dd MMM, hh:mm tt");
}
