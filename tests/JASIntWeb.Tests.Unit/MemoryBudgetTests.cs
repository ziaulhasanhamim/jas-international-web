using JASIntWeb.Services.Diagnostics;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace JASIntWeb.Tests.Unit;

public class MemoryBudgetTests
{
    [Test]
    [Arguments(512, 25.6)]
    [Arguments(2048, 102.4)]
    [Arguments(8192, 256.0)]
    public async Task DefaultCacheScalesUntilCeiling(int memoryMiB, double expected)
    {
        var budget = MemoryBudget.Create(new ConfigurationBuilder().Build(), memoryMiB * MemoryBudget.MiB);
        await budget.CacheBytes.Should().BeEqualTo((long)(expected * MemoryBudget.MiB));
    }

    [Test]
    public async Task SettingsOverrideBudgetAndPressureThreshold()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["HybridCache:MemoryPercent"] = "10",
            ["HybridCache:MaxMiB"] = "40",
            ["MemoryMonitor:WarningPercent"] = "75"
        }).Build();
        await MemoryBudget.Create(config, 200 * MemoryBudget.MiB).CacheBytes.Should().BeEqualTo(20 * MemoryBudget.MiB);
        var budget = MemoryBudget.Create(config, 512 * MemoryBudget.MiB);
        await budget.CacheBytes.Should().BeEqualTo(40 * MemoryBudget.MiB);
        await budget.WarningPercent.Should().BeEqualTo(75);
    }

    [Test]
    public async Task HybridCacheEnforcesAggregateLimitAndPreservesTagInvalidation()
    {
        var budget = new MemoryBudget(512 * MemoryBudget.MiB, 8192, 10, 60, 80, null);
        using var store = new StoreHybridCache(budget, NullLoggerFactory.Instance);
        var cache = store.Cache;
        var calls = 0;
        ValueTask<List<string>> Load(CancellationToken ct) => ValueTask.FromResult(new List<string> { (++calls).ToString() });
        await cache.GetOrCreateAsync("catalog", Load, tags: ["products"]);
        await cache.GetOrCreateAsync("catalog", Load, tags: ["products"]);
        await calls.Should().BeEqualTo(1);
        await cache.RemoveByTagAsync("products");
        await cache.GetOrCreateAsync("catalog", Load, tags: ["products"]);
        await calls.Should().BeEqualTo(2);
        await cache.SetAsync("code", "123456");
        await (await cache.GetOrCreateAsync("code", _ => ValueTask.FromResult("miss"))).Should().BeEqualTo("123456");
        await cache.SetAsync("too-big", new string('x', 9000));
        await (await cache.GetOrCreateAsync("too-big", _ => ValueTask.FromResult("miss"))).Should().BeEqualTo("miss");
        for (var i = 0; i < 100; i++)
        {
            await cache.SetAsync($"product:{i}", new string('x', 1024));
            await (store.Statistics.CurrentEstimatedSize <= budget.CacheBytes).Should().BeTrue();
        }
        await (store.Statistics.CurrentEntryCount < 10).Should().BeTrue();
        await (store.Statistics.TotalHits >= 2).Should().BeTrue();
    }
}
