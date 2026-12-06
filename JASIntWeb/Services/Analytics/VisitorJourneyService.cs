namespace JASIntWeb.Services.Analytics;

public sealed record VisitorJourneyData(List<VisitorLog> Events, VisitorCart? CurrentCart, int? UserId, int? OrderId);

public sealed class VisitorJourneyService(IDbContextFactory<AppDbContext> factory)
{
    public static IQueryable<VisitorLog> ForIdentity(IQueryable<VisitorLog> query, string visitorId, int? userId) =>
        userId.HasValue ? query.Where(x => x.UserId == userId) : query.Where(x => x.UserId == null && x.VisitorId == visitorId);

    public async Task<VisitorJourneyData> LoadAsync(long activityId = 0, int? userId = null, int? orderId = null)
    {
        await using var db = await factory.CreateDbContextAsync();
        var query = db.VisitorLogs.AsNoTracking();
        VisitorLog? anchor = null;
        if (orderId.HasValue)
        {
            var order = await db.Orders.AsNoTracking().Where(x => x.Id == orderId).Select(x => new { x.UserId }).FirstOrDefaultAsync();
            if (order is null) return new([], null, null, orderId);
            anchor = await query.Where(x => x.ConvertedOrderId == orderId && x.EventName == "order_placed")
                .OrderByDescending(x => x.Timestamp).ThenByDescending(x => x.Id).FirstOrDefaultAsync();
            // The order's saved account is authoritative. Guest links require an exact placement event.
            userId = order.UserId;
        }
        else if (!userId.HasValue)
        {
            anchor = await query.SingleOrDefaultAsync(x => x.Id == activityId);
            userId = anchor?.UserId;
        }
        if (!userId.HasValue && anchor is null) return new([], null, null, orderId);
        var scoped = ForIdentity(query, anchor?.VisitorId ?? "", userId);
        // Older placement events omitted UserId. An exact order link still proves ownership of that event.
        if (orderId.HasValue && userId.HasValue && anchor is { UserId: null })
        {
            var accountId = userId.Value;
            var placementId = anchor.Id;
            scoped = query.Where(x => x.UserId == accountId || x.Id == placementId);
        }
        var cartId = await scoped.Where(x => x.CartId != null).OrderByDescending(x => x.Timestamp)
            .ThenByDescending(x => x.Id).Select(x => x.CartId).FirstOrDefaultAsync();
        var identity = new VisitorCartIdentity(userId, cartId);
        var carts = await CurrentVisitorCarts.LoadAsync(db, [identity]);
        var events = await scoped.OrderByDescending(x => x.Timestamp).ThenByDescending(x => x.Id).Take(1000).ToListAsync();
        return new(events, carts[identity], userId, orderId);
    }
}
