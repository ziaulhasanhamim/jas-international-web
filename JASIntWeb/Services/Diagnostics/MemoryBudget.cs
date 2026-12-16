namespace JASIntWeb.Services.Diagnostics;

public sealed record MemoryBudget(long LimitBytes, long CacheBytes, int SampleSeconds, int LogSeconds,
    int WarningPercent, string? UsageFile)
{
    public const long MiB = 1024 * 1024;

    public static MemoryBudget Detect(IConfiguration config)
    {
        // A Linux container can see the host's RAM. Prefer the cgroup hard limit.
        if (OperatingSystem.IsLinux())
        {
            foreach (var (limit, usage) in new[]
            {
                ("/sys/fs/cgroup/memory.max", "/sys/fs/cgroup/memory.current"),
                ("/sys/fs/cgroup/memory/memory.limit_in_bytes", "/sys/fs/cgroup/memory/memory.usage_in_bytes")
            })
            {
                // cgroup v1 uses a value near long.MaxValue for unlimited memory.
                if (ReadBytes(limit) is > 0 and < (1L << 60) and var bytes)
                    return Create(config, bytes, usage);
            }
        }

        return Create(config, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
    }

    internal static long? ReadBytes(string file)
    {
        try { return long.TryParse(File.ReadAllText(file).Trim(), out var bytes) ? bytes : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static MemoryBudget Create(IConfiguration config, long availableBytes, string? usageFile = null)
    {
        int Setting(string key, int fallback, int max)
        {
            var value = config.GetValue(key, fallback);
            if (value < 1 || value > max)
                throw new InvalidOperationException($"{key} must be between 1 and {max}.");
            return value;
        }

        var limit = availableBytes > 0 ? availableBytes : 512 * MiB;
        var percent = Setting("HybridCache:MemoryPercent", 5, 50);
        var cap = Setting("HybridCache:MaxMiB", 256, int.MaxValue) * MiB;
        var cache = Math.Min(cap, (long)(limit * (decimal)percent / 100));
        return new(limit, cache, Setting("MemoryMonitor:SampleSeconds", 10, 3600),
            Setting("MemoryMonitor:LogSeconds", 60, 86400), Setting("MemoryMonitor:WarningPercent", 80, 100), usageFile);
    }
}
