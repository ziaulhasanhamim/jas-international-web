using JASIntWeb.Client.Helpers;
using JASIntWeb.Services;

namespace JASIntWeb.Tests.Unit;

public class BangladeshTimeTests
{
    [Test]
    public async Task ToBdt_ConvertsUtcToPlusSixHours()
    {
        var utc = new DateTimeOffset(2026, 12, 9, 18, 15, 0, TimeSpan.Zero);

        var bdt = BangladeshTime.ToBdt(utc);

        await bdt.Offset.Should().BeEqualTo(TimeSpan.FromHours(6));
        await bdt.Year.Should().BeEqualTo(2026);
        await bdt.Month.Should().BeEqualTo(12);
        await bdt.Day.Should().BeEqualTo(10);
        await bdt.Hour.Should().BeEqualTo(0);
        await bdt.Minute.Should().BeEqualTo(15);
    }

    [Test]
    public async Task FromBdtLocalToUtc_ConvertsWallClockToZeroOffsetUtc()
    {
        var wallClock = new DateTime(2026, 12, 10, 0, 30, 0, DateTimeKind.Unspecified);

        var utc = BangladeshTime.FromBdtLocalToUtc(wallClock);

        await utc.Offset.Should().BeEqualTo(TimeSpan.Zero);
        await utc.Year.Should().BeEqualTo(2026);
        await utc.Month.Should().BeEqualTo(12);
        await utc.Day.Should().BeEqualTo(9);
        await utc.Hour.Should().BeEqualTo(18);
        await utc.Minute.Should().BeEqualTo(30);
    }

    [Test]
    public async Task TodayStartUtc_RespectsBangladeshMidnightAcrossUtcBoundary()
    {
        // 00:30 AM BDT on Dec 10 = 18:30 UTC on Dec 9 -> BDT day started at Dec 9 18:00 UTC
        var afterBdtMidnight = new DateTimeOffset(2026, 12, 9, 18, 30, 0, TimeSpan.Zero);
        var startAfter = BangladeshTime.TodayStartUtc(afterBdtMidnight);
        await startAfter.Offset.Should().BeEqualTo(TimeSpan.Zero);
        await startAfter.Should().BeEqualTo(new DateTimeOffset(2026, 12, 9, 18, 0, 0, TimeSpan.Zero));

        // 23:30 PM BDT on Dec 9 = 17:30 UTC on Dec 9 -> BDT day started at Dec 8 18:00 UTC
        var beforeBdtMidnight = new DateTimeOffset(2026, 12, 9, 17, 30, 0, TimeSpan.Zero);
        var startBefore = BangladeshTime.TodayStartUtc(beforeBdtMidnight);
        await startBefore.Should().BeEqualTo(new DateTimeOffset(2026, 12, 8, 18, 0, 0, TimeSpan.Zero));
    }

    [Test]
    public async Task SalesTotals_NetDiscountedSalesCalculatesProfitMarginAndRevenue()
    {
        // Gross 1000 - discount 200 = net sales 800; cost 600; delivery 80
        var totals = new SalesTotals(Orders: 1, Units: 1, Sales: 800m, Cost: 600m, DeliveryFees: 80m, EstimatedUnits: 0);

        await totals.Profit.Should().BeEqualTo(200m);
        await totals.Revenue.Should().BeEqualTo(880m);
        await totals.Margin.Should().BeEqualTo(25m);
    }
}
