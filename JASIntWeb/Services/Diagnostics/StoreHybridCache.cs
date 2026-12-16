using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;

namespace JASIntWeb.Services.Diagnostics;

// HybridCache resolves the unkeyed IMemoryCache. Isolate it so the size requirement
// doesn't apply to ASP.NET or campaign pricing, which write unsized entries.
public sealed class StoreHybridCache : IDisposable
{
    private readonly ServiceProvider services;
    private readonly MemoryCache local;
    public HybridCache Cache { get; }
    public MemoryCacheStatistics Statistics => local.GetCurrentStatistics()!;

    public StoreHybridCache(MemoryBudget budget, ILoggerFactory loggerFactory)
    {
        var registrations = new ServiceCollection();
        registrations.AddSingleton(loggerFactory);
        registrations.AddSingleton<IMemoryCache>(_ => new SizedCache(budget.CacheBytes));
        registrations.AddHybridCache(options =>
        {
            options.DefaultEntryOptions = new HybridCacheEntryOptions
            {
                Expiration = TimeSpan.FromMinutes(30),
                LocalCacheExpiration = TimeSpan.FromMinutes(30)
            };
        });
        services = registrations.BuildServiceProvider();
        local = ((SizedCache)services.GetRequiredService<IMemoryCache>()).Storage;
        Cache = services.GetRequiredService<HybridCache>();
    }

    public void Dispose() => services.Dispose();

    private sealed class SizedCache(long limit) : IMemoryCache
    {
        public MemoryCache Storage { get; } = new(new MemoryCacheOptions { SizeLimit = limit, TrackStatistics = true });
        public bool TryGetValue(object key, out object? value) => Storage.TryGetValue(key, out value);
        public void Remove(object key) => Storage.Remove(key);
        public void Dispose() => Storage.Dispose();
        public ICacheEntry CreateEntry(object key) => new SizedEntry(Storage.CreateEntry(key));
    }

    // .NET 11 supplies the serialized size. Charge for keys and entry metadata too.
    // Oversized payloads can arrive as zero-length fallback values. Don't retain them.
    private sealed class SizedEntry(ICacheEntry entry) : ICacheEntry
    {
        public object Key => entry.Key;
        public object? Value { get => entry.Value; set => entry.Value = value; }
        public DateTimeOffset? AbsoluteExpiration { get => entry.AbsoluteExpiration; set => entry.AbsoluteExpiration = value; }
        public TimeSpan? AbsoluteExpirationRelativeToNow { get => entry.AbsoluteExpirationRelativeToNow; set => entry.AbsoluteExpirationRelativeToNow = value; }
        public TimeSpan? SlidingExpiration { get => entry.SlidingExpiration; set => entry.SlidingExpiration = value; }
        public IList<IChangeToken> ExpirationTokens => entry.ExpirationTokens;
        public IList<PostEvictionCallbackRegistration> PostEvictionCallbacks => entry.PostEvictionCallbacks;
        public CacheItemPriority Priority { get => entry.Priority; set => entry.Priority = value; }
        public long? Size { get; set; }

        public void Dispose()
        {
            var overhead = 512L + ((Key as string)?.Length ?? 0) * 2L;
            if (Size is > 0 and var bytes && bytes <= long.MaxValue - overhead)
                entry.Size = bytes + overhead;
            else
            {
                entry.Size = 0;
                entry.AbsoluteExpiration = DateTimeOffset.MinValue;
            }
            entry.Dispose();
        }
    }
}
