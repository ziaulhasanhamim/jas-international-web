namespace JASIntWeb.Services.Analytics;

public sealed class VisitorTrackingRetentionService(
    IDbContextFactory<AppDbContext> factory, IConfiguration configuration,
    ILogger<VisitorTrackingRetentionService> logger) : BackgroundService
{
    public static int RetentionDays(IConfiguration configuration) => Math.Clamp(configuration.GetValue("Analytics:RetentionDays", 90), 7, 365);

    public async Task<int> CleanupAsync(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var cutoff = DateTimeOffset.UtcNow.AddDays(-RetentionDays(configuration));
        var total = 0;
        // Bound each run and statement so housekeeping cannot monopolize the database.
        for (var batch = 0; batch < 10; batch++)
        {
            var ids = await db.VisitorLogs.Where(x => x.Timestamp < cutoff).OrderBy(x => x.Timestamp)
                .Select(x => x.Id).Take(1000).ToListAsync(ct);
            if (ids.Count == 0) break;
            total += await db.VisitorLogs.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync(ct);
        }
        return total;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await CleanupAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "Visitor tracking retention cleanup failed."); }
            try { await Task.Delay(TimeSpan.FromHours(6), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
