namespace JASIntWeb.Services.Analytics;

public sealed record VisitorJourneyData(List<VisitorLog> Events, VisitorCart? CurrentCart, int? UserId, int? OrderId,
    string? LinkBasis = null, string? Notice = null);

public sealed class VisitorJourneyService(IDbContextFactory<AppDbContext> factory, IConfiguration configuration)
{
    public static IQueryable<VisitorLog> ForIdentity(IQueryable<VisitorLog> query, string visitorId, int? userId) =>
        userId.HasValue ? query.Where(x => x.UserId == userId) : query.Where(x => x.UserId == null && x.VisitorId == visitorId);

    public async Task<VisitorJourneyData> LoadAsync(long activityId = 0, int? userId = null, int? orderId = null)
    {
        await using var db = await factory.CreateDbContextAsync();
        var query = db.VisitorLogs.AsNoTracking();
        VisitorLog? anchor = null;
        Order? order = null;
        string? linkBasis = userId.HasValue ? "Customer account" : null;
        if (orderId.HasValue)
        {
            order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(x => x.Id == orderId);
            if (order is null) return new([], null, null, orderId, Notice: "This order was not found.");
            if (order.TrackingAllowed == false)
                return new([], null, order.UserId, orderId, Notice: "Tracking was declined for this checkout. No browsing history is linked to this order.");
            anchor = await query.Where(x => x.ConvertedOrderId == orderId && (x.UserId == null || x.UserId == order.UserId))
                .OrderByDescending(x => x.EventName == "order_placed").ThenByDescending(x => x.Timestamp).ThenByDescending(x => x.Id).FirstOrDefaultAsync();
            var matchedSavedCart = false;
            if (anchor is null && string.IsNullOrWhiteSpace(order.TrackingVisitorId) && order.TrackingCartId is int savedCartId)
            {
                anchor = await query.Where(x => x.CartId == savedCartId && x.Timestamp <= order.CreatedAt
                    && (x.UserId == null || x.UserId == order.UserId))
                    .OrderByDescending(x => x.Timestamp).ThenByDescending(x => x.Id).FirstOrDefaultAsync();
                matchedSavedCart = anchor is not null;
            }
            userId = order.UserId;
            linkBasis = !string.IsNullOrWhiteSpace(order.TrackingVisitorId) ? "Browser link saved with order"
                : userId.HasValue ? "Customer account" : matchedSavedCart ? "Checkout cart link saved with order" : anchor is not null ? "Recorded order event" : null;
        }
        else if (!userId.HasValue)
        {
            anchor = await query.SingleOrDefaultAsync(x => x.Id == activityId);
            userId = anchor?.UserId;
            linkBasis = userId.HasValue ? "Customer account" : anchor is not null ? "Recorded browser visit" : null;
        }
        var visitorId = order?.TrackingVisitorId ?? anchor?.VisitorId;
        if (!userId.HasValue && string.IsNullOrWhiteSpace(visitorId))
        {
            var notice = order is null ? null
                : order.CreatedAt < DateTimeOffset.UtcNow.AddDays(-VisitorTrackingRetentionService.RetentionDays(configuration))
                    ? "This order is older than the tracking retention period. Its browsing history may have been removed."
                : order.TrackingAllowed is null
                    ? "This older order has no saved browser link or matching placement event. Existing visits cannot be safely assigned to it from an IP address or phone number."
                    : "The browser identity was unavailable at checkout. Browsing history could not be linked to this order.";
            return new([], null, null, orderId, linkBasis, notice);
        }
        var scoped = ForIdentity(query, visitorId ?? "", userId);
        // A legacy placement event proves its own order link, never ownership of other accounts on that browser.
        if (orderId.HasValue && userId.HasValue && anchor is { UserId: null } && anchor.ConvertedOrderId == orderId)
        {
            var accountId = userId.Value;
            var placementId = anchor.Id;
            scoped = query.Where(x => x.UserId == accountId || x.Id == placementId);
        }
        var cartId = await scoped.Where(x => x.CartId != null).OrderByDescending(x => x.Timestamp)
            .ThenByDescending(x => x.Id).Select(x => x.CartId).FirstOrDefaultAsync() ?? order?.TrackingCartId;
        var identity = new VisitorCartIdentity(userId, cartId);
        var carts = await CurrentVisitorCarts.LoadAsync(db, [identity]);
        var events = await scoped.OrderByDescending(x => x.Timestamp).ThenByDescending(x => x.Id).Take(1000).ToListAsync();
        string? historyNotice = null;
        if (order is not null && !string.IsNullOrWhiteSpace(visitorId)
            && (!string.IsNullOrWhiteSpace(order.TrackingVisitorId) || order.TrackingCartId.HasValue))
        {
            if (!events.Any(x => x.EventName == "page_view"))
                historyNotice = "The order is linked to its checkout browser, but no page visits are retained. Recording may have been blocked, not received, or expired. This confirmation comes from the saved order.";
            // Rendering the saved order keeps completion visible even when the optional analytics queue lost its event.
            if (!events.Any(x => x.ConvertedOrderId == order.Id))
            {
                var (device, browser, os) = UserAgentParser.Parse(order.ClientUserAgent ?? "");
                events.Add(new VisitorLog { VisitorId = visitorId, SessionId = order.TrackingSessionId ?? anchor?.SessionId ?? "checkout",
                    UserId = order.UserId, CartId = order.TrackingCartId, EventName = "order_placed", EventId = $"order_{order.Id}",
                    ConvertedOrderId = order.Id, Path = "/checkout", Timestamp = order.CreatedAt, LastSeenAt = order.CreatedAt,
                    DeviceType = device, Browser = browser, OperatingSystem = os, IpAddress = UserAgentParser.AnonymizeIp(order.ClientIpAddress ?? "") });
                events = events.OrderByDescending(x => x.Timestamp).ThenByDescending(x => x.Id).ToList();
            }
        }
        return new(events, carts[identity], userId, orderId, linkBasis, historyNotice);
    }
}
