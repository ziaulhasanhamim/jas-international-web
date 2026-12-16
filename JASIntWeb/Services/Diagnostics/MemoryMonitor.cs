using System.Diagnostics;

namespace JASIntWeb.Services.Diagnostics;

internal sealed class MemoryMonitor(MemoryBudget budget, StoreHybridCache cache,
    ILogger<MemoryMonitor> logger) : BackgroundService
{
    private static long activeProducts;
    private static long productRequests;

    public static async Task TrackProducts(HttpContext context, RequestDelegate next)
    {
        if (!context.Request.Path.StartsWithSegments("/product"))
        {
            await next(context);
            return;
        }

        Interlocked.Increment(ref productRequests);
        Interlocked.Increment(ref activeProducts);
        try { await next(context); }
        finally { Interlocked.Decrement(ref activeProducts); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(budget.SampleSeconds));
        var elapsed = Stopwatch.StartNew();
        var nextLog = TimeSpan.Zero;
        var wasHigh = false;
        do
        {
            var rss = Environment.WorkingSet;
            var container = budget.UsageFile is null ? null : MemoryBudget.ReadBytes(budget.UsageFile);
            var percent = 100d * (container ?? rss) / budget.LimitBytes;
            var high = percent >= budget.WarningPercent;
            if (!high && !wasHigh && elapsed.Elapsed < nextLog) continue;

            var stats = cache.Statistics;
            var gc = GC.GetGCMemoryInfo();
            logger.Log(high ? LogLevel.Warning : LogLevel.Information,
                "Memory {State} used={UsedPercent:F1}% source={Source} limitMiB={LimitMiB:F1} containerMiB={ContainerMiB:F1} " +
                "rssMiB={RssMiB:F1} managedMiB={ManagedMiB:F1} committedMiB={CommittedMiB:F1} gen2={Gen2} " +
                "cacheMiB={CacheMiB:F2} cacheLimitMiB={CacheLimitMiB:F2} entries={Entries} hits={Hits} misses={Misses} " +
                "activeProducts={ActiveProducts} productRequests={ProductRequests} threadQueue={ThreadQueue}",
                high ? "pressure" : wasHigh ? "recovered" : "sample", percent, container.HasValue ? "cgroup" : "process",
                MiB(budget.LimitBytes), container / (double)MemoryBudget.MiB, MiB(rss), MiB(GC.GetTotalMemory(false)),
                MiB(gc.TotalCommittedBytes), GC.CollectionCount(2), MiB(stats.CurrentEstimatedSize ?? 0),
                MiB(budget.CacheBytes), stats.CurrentEntryCount, stats.TotalHits, stats.TotalMisses,
                Interlocked.Read(ref activeProducts), Interlocked.Read(ref productRequests), ThreadPool.PendingWorkItemCount);
            wasHigh = high;
            nextLog = elapsed.Elapsed + TimeSpan.FromSeconds(budget.LogSeconds);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private static double MiB(long bytes) => bytes / (double)MemoryBudget.MiB;
}
