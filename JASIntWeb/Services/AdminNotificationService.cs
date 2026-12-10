using System.Security.Cryptography;
using System.Text;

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
    int BackInStockWaitlist);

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

        var items = new List<AdminNotificationItem>(24);
        var now = DateTimeOffset.UtcNow;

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
            BackInStockWaitlist: waitlistCount);

        var criticalCount = pendingOrdersCount + unconfirmedPaymentsCount + outOfStockCount;
        var totalCount = criticalCount + lowStockCount + pendingReviewsCount;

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
            string.Join(",", itemIds));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signatureInput)))[..16].ToLowerInvariant();
    }

    private static string FormatBdtShort(DateTimeOffset utc) =>
        BangladeshTime.ToBdt(utc).ToString("dd MMM, hh:mm tt");
}
