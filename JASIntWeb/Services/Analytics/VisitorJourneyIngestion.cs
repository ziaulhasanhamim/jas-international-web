namespace JASIntWeb.Services.Analytics;

public static class VisitorJourneyIngestion
{
    public static async Task PersistAsync(AppDbContext db, IEnumerable<VisitorLog> items, CancellationToken ct = default)
    {
        foreach (var item in items)
        {
            var existing = string.IsNullOrEmpty(item.EventId) ? null :
                db.VisitorLogs.Local.FirstOrDefault(x => x.VisitorId == item.VisitorId && x.SessionId == item.SessionId && x.EventId == item.EventId && x.UserId == item.UserId)
                ?? await db.VisitorLogs.FirstOrDefaultAsync(x => x.VisitorId == item.VisitorId && x.SessionId == item.SessionId && x.EventId == item.EventId && x.UserId == item.UserId, ct);
            if (existing is not null)
            {
                existing.DurationSeconds = Math.Max(existing.DurationSeconds, item.DurationSeconds);
                existing.LastSeenAt = item.Timestamp > (existing.LastSeenAt ?? existing.Timestamp) ? item.Timestamp : existing.LastSeenAt;
            }
            else if (item.EventName != "heartbeat")
            {
                item.LastSeenAt = item.Timestamp;
                db.VisitorLogs.Add(item);
            }
        }
        await db.SaveChangesAsync(ct);
    }
}
