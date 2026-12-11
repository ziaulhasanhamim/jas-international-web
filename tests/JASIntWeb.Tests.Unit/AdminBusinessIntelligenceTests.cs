using JASIntWeb.Persistence;
using JASIntWeb.Services;
using Microsoft.EntityFrameworkCore;

namespace JASIntWeb.Tests.Unit;

public class AdminBusinessIntelligenceTests
{
    private sealed class StubDbContextFactory : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => throw new NotSupportedException();
    }
    [Test]
    public async Task ClassifyQuadrant_MapsVolumeAndMarginAgainstMedians()
    {
        await AdminBusinessIntelligenceService.ClassifyQuadrant(10, 25m, 10, 20m).Should().BeEqualTo("Star");
        await AdminBusinessIntelligenceService.ClassifyQuadrant(15, 12m, 10, 20m).Should().BeEqualTo("Cash Cow");
        await AdminBusinessIntelligenceService.ClassifyQuadrant(4, 30m, 10, 20m).Should().BeEqualTo("Opportunity");
        await AdminBusinessIntelligenceService.ClassifyQuadrant(4, 12m, 10, 20m).Should().BeEqualTo("Review");
    }

    [Test]
    public async Task ResolveRange_ComputesBangladeshTimezoneBoundariesCorrectly()
    {
        // 2026-12-10 20:00 UTC == 2026-12-11 02:00 BDT
        var utcNow = new DateTimeOffset(2026, 12, 10, 20, 0, 0, TimeSpan.Zero);

        var sevenDays = AdminBusinessIntelligenceService.ResolveRange("7d", null, null, utcNow);
        await sevenDays.End.Should().BeEqualTo(new DateOnly(2026, 12, 11));
        await sevenDays.Start.Should().BeEqualTo(new DateOnly(2026, 12, 5));

        var thisMonth = AdminBusinessIntelligenceService.ResolveRange("this-month", null, null, utcNow);
        await thisMonth.Start.Should().BeEqualTo(new DateOnly(2026, 12, 1));
        await thisMonth.End.Should().BeEqualTo(new DateOnly(2026, 12, 11));

        var lastMonth = AdminBusinessIntelligenceService.ResolveRange("last-month", null, null, utcNow);
        await lastMonth.Start.Should().BeEqualTo(new DateOnly(2026, 11, 1));
        await lastMonth.End.Should().BeEqualTo(new DateOnly(2026, 11, 30));
    }

    [Test]
    public async Task NotificationSignature_ChangesWhenOrderOrStockCountChanges()
    {
        var baseCounts = new AdminNotificationCounts(1, 0, 2, 3, 0, 0);
        var sig1 = AdminNotificationService.ComputeSignature(100, baseCounts, ["order-pending-100"]);
        var sig2 = AdminNotificationService.ComputeSignature(101, baseCounts, ["order-pending-101"]);
        var sig3 = AdminNotificationService.ComputeSignature(100, baseCounts with { OutOfStock = 3 }, ["order-pending-100"]);

        await sig1.Should().NotBeEqualTo(sig2);
        await sig1.Should().NotBeEqualTo(sig3);
        await sig1.Length.Should().BeEqualTo(16);
    }

    [Test]
    public async Task NotificationSubscription_ReceivesCoalescedSignals_AndStopsAfterDispose()
    {
        var service = new AdminNotificationService(new StubDbContextFactory());

        using (var sub = service.Subscribe())
        {
            // Rapid bursts coalesce into the bounded capacity=1 channel without blocking.
            service.NotifyChanged();
            service.NotifyChanged();
            service.NotifyChanged();

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            var hasData = await sub.Reader.WaitToReadAsync(cts.Token);
            await hasData.Should().BeTrue();

            var readCount = 0;
            while (sub.Reader.TryRead(out _))
            {
                readCount++;
            }
            await readCount.Should().BeEqualTo(1);
        }

        // Disposing removes subscriber and completes the channel safely.
        service.NotifyChanged();
    }
}
