using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services.Analytics;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration;

public class VisitorActivityPaginationTests : JasIntegrationTestBase
{
    [Test]
    public async Task ActivityPagination_ReachesEveryVisitWithoutDuplicates_AndPreservesTimeframe()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTimeOffset.UtcNow;
        var rows = Enumerable.Range(0, 65).Select(i => new VisitorLog {
            VisitorId = $"browser-{i}", SessionId = $"visit-{i}", Path = $"/product/item-{i}", Timestamp = now }).ToList();
        db.VisitorLogs.AddRange(rows);
        db.VisitorLogs.Add(new VisitorLog { VisitorId = "outside", SessionId = "outside", Path = "/outside-timeframe", Timestamp = now.AddDays(-2) });
        db.VisitorLogs.Add(new VisitorLog { VisitorId = "browser-64", SessionId = "visit-64", EventName = "cart_update", Path = "/cart", Timestamp = now });
        await db.SaveChangesAsync();
        var service = scope.ServiceProvider.GetRequiredService<IVisitorAnalyticsService>();
        var first = await service.GetActivityPageAsync(now.AddHours(-1), now.AddHours(1), 1);
        var second = await service.GetActivityPageAsync(now.AddHours(-1), now.AddHours(1), 2);
        var last = await service.GetActivityPageAsync(now.AddHours(-1), now.AddHours(1), int.MaxValue);
        var negative = await service.GetActivityPageAsync(now.AddHours(-1), now.AddHours(1), -3);
        await first.Total.Should().BeEqualTo(65);
        await first.Items.Count.Should().BeEqualTo(30);
        await second.Items.Count.Should().BeEqualTo(30);
        await last.Items.Count.Should().BeEqualTo(5);
        await last.Page.Should().BeEqualTo(3);
        await negative.Page.Should().BeEqualTo(1);
        var all = first.Items.Concat(second.Items).Concat(last.Items).Select(x => x.Id).ToList();
        await all.Distinct().Count().Should().BeEqualTo(65);
        await all.Order().SequenceEqual(rows.Select(x => x.Id).Order()).Should().BeTrue();
        using var client = AdminClient;
        var html = await client.GetStringAsync("/admin/visitors?period=all&page=2");
        await html.Contains("Page 2 of 3").Should().BeTrue();
        await html.Contains("period=all&amp;page=3").Should().BeTrue();
    }

    [Test]
    public async Task VisitorCart_ShowsLatestSnapshotInListAndDetail_WithoutAnotherBrowsersCart()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTimeOffset.UtcNow;
        var page = new VisitorLog { VisitorId = "cart-browser", SessionId = "visit", Path = "/product/eq34", Timestamp = now };
        db.VisitorLogs.AddRange(page,
            new VisitorLog { VisitorId = "cart-browser", SessionId = "visit", EventName = "cart_update", CartSnapshot = "Old quantity × 1", Timestamp = now.AddMinutes(-2) },
            new VisitorLog { VisitorId = "cart-browser", SessionId = "visit", EventName = "cart_update", CartSnapshot = "EQ34+ earbuds × 3", Timestamp = now.AddMinutes(-1) },
            new VisitorLog { VisitorId = "different-browser", SessionId = "different", EventName = "cart_update", CartSnapshot = "OTHER BROWSER CART", Timestamp = now });
        await db.SaveChangesAsync();
        var result = await scope.ServiceProvider.GetRequiredService<IVisitorAnalyticsService>().GetActivityPageAsync(now.AddHours(-1), now.AddHours(1));
        await result.Items.Single().CartSnapshot!.Should().BeEqualTo("EQ34+ earbuds × 3");
        using var client = AdminClient;
        var list = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync("/admin/visitors?period=all"));
        await list.Contains("EQ34+ earbuds").Should().BeTrue();
        await list.Contains("OTHER BROWSER CART").Should().BeFalse();
        var detail = System.Net.WebUtility.HtmlDecode(await client.GetStringAsync($"/admin/visitors/{page.Id}"));
        await detail.Contains("id=\"visitor-cart\"").Should().BeTrue();
        await detail.Contains("Latest recorded cart").Should().BeTrue();
        await detail.Contains("EQ34+ earbuds").Should().BeTrue();
        await detail.Contains("OTHER BROWSER CART").Should().BeFalse();
    }
}
