using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services.Analytics;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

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
    public async Task VisitorCart_ReadsCurrentContentsWithoutNewEvents_AndHandlesRemovedOrReassignedCarts()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cart = new Cart { Items = [new CartItem { ProductVariantId = 1, Quantity = 1 }] };
        db.Carts.Add(cart);
        await db.SaveChangesAsync();
        var page = new VisitorLog { VisitorId = "cart-browser", SessionId = "visit", Path = "/cart", CartId = cart.Id };
        db.VisitorLogs.Add(page);
        await db.SaveChangesAsync();
        var service = scope.ServiceProvider.GetRequiredService<VisitorJourneyService>();
        await (await service.LoadAsync(page.Id)).CurrentCart!.Items.Single().Quantity.Should().BeEqualTo(1);
        cart.Items.Single().Quantity = 3;
        await db.SaveChangesAsync();
        await (await service.LoadAsync(page.Id)).CurrentCart!.Items.Single().Quantity.Should().BeEqualTo(3);
        var list = await scope.ServiceProvider.GetRequiredService<IVisitorAnalyticsService>().GetActivityPageAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        await list.Items.Single().Cart!.Items.Single().Quantity.Should().BeEqualTo(3);
        using var admin = AdminClient;
        var html = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync($"/admin/visitors/{page.Id}"));
        await html.Contains("Current cart").Should().BeTrue();
        await html.Contains("Quantity: 3").Should().BeTrue();
        cart.UserId = 2;
        await db.SaveChangesAsync();
        var reassigned = (await service.LoadAsync(page.Id)).CurrentCart!;
        await reassigned.Status.Should().BeEqualTo("Unavailable");
        await reassigned.Items.Count.Should().BeEqualTo(0);
        await db.CartItems.Where(x => x.CartId == cart.Id).ExecuteDeleteAsync();
        await db.Carts.Where(x => x.Id == cart.Id).ExecuteDeleteAsync();
        await (await service.LoadAsync(page.Id)).CurrentCart!.Status.Should().BeEqualTo("Unavailable");
    }
}
