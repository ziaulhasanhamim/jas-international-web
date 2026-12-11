using System.Net;
using System.Text;
using System.Text.Json;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration;

public class AdminBiAndNotificationsTests : JasIntegrationTestBase
{
    [Test]
    public async Task AdminNotifications_RequireAdmin_AndStreamLiveSseEvent()
    {
        using var anon = Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        var anonJsonRes = await anon.GetAsync("/api/admin/notifications");
        await (anonJsonRes.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden).Should().BeTrue();

        using var admin = AdminClient;
        var json = await admin.GetFromJsonAsync<JsonElement>("/api/admin/notifications");
        await json.GetProperty("signature").GetString().Should().NotBeNull();
        await json.TryGetProperty("counts", out _).Should().BeTrue();
        await json.TryGetProperty("items", out _).Should().BeTrue();

        using var sseCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var sseReq = new HttpRequestMessage(HttpMethod.Get, "/api/admin/notifications/sse");
        using var sseRes = await admin.SendAsync(sseReq, HttpCompletionOption.ResponseHeadersRead, sseCts.Token);
        await sseRes.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        await sseRes.Content.Headers.ContentType!.MediaType.Should().BeEqualTo("text/event-stream");
        await sseRes.Headers.TryGetValues("X-Accel-Buffering", out var accelValues).Should().BeTrue();
        await accelValues!.Should().Contain("no");
        await (sseRes.Headers.CacheControl?.NoCache == true).Should().BeTrue();
        await (sseRes.Headers.CacheControl?.NoStore == true).Should().BeTrue();
        await (sseRes.Headers.CacheControl?.NoTransform == true).Should().BeTrue();

        await using var stream = await sseRes.Content.ReadAsStreamAsync(sseCts.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var (firstEventType, firstData) = await ReadNextSseEventAsync(reader, sseCts.Token);
        await firstEventType.Should().BeEqualTo("notifications");
        using var firstDoc = JsonDocument.Parse(firstData);
        await firstDoc.RootElement.TryGetProperty("signature", out _).Should().BeTrue();
        await firstDoc.RootElement.TryGetProperty("latestOrderId", out _).Should().BeTrue();
        await firstDoc.RootElement.TryGetProperty("counts", out _).Should().BeTrue();
        await firstDoc.RootElement.TryGetProperty("items", out _).Should().BeTrue();

        // Trigger a real mutation while the SSE stream is open and assert instant push (< 4s vs 15s fallback).
        int variantId;
        int initialOnHand;
        int initialReserved;
        await using (var prepScope = CreateScope())
        {
            var db = prepScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var candidate = await db.ProductVariants
                .Include(v => v.Product)
                .Where(v => v.IsActive && !v.IsDeleted && v.Product != null && !v.Product.IsDeleted)
                .OrderBy(v => v.Id)
                .FirstAsync();
            variantId = candidate.Id;
            var inv = await db.InventoryItems.SingleAsync(i => i.ProductVariantId == variantId);
            if (inv.AvailableQuantity < 5)
            {
                inv.QuantityOnHand = inv.QuantityReserved + 5;
                await db.SaveChangesAsync();
            }
            initialOnHand = inv.QuantityOnHand;
            initialReserved = inv.QuantityReserved;
        }

        try
        {
            int createdOrderId;
            await using (var orderScope = CreateScope())
            {
                var adminService = orderScope.ServiceProvider.GetRequiredService<AdminService>();
                createdOrderId = await adminService.CreateManualOrderAsync(new ManualOrderRequest
                {
                    Channel = "whatsapp",
                    CustomerName = "SSE Push Probe",
                    PhoneNumber = "01799001199",
                    Division = "Khulna",
                    District = "Khulna",
                    Thana = "Khulna Sadar",
                    StreetAddress = "25 South Central Road",
                    DeliveryCharge = 50m,
                    InitialStatus = OrderStatus.Pending,
                    Items = [new ManualOrderLineRequest(variantId, 1, 950m)]
                });
            }

            using var pushCts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var receivedOrderUpdate = false;
            while (!pushCts.IsCancellationRequested)
            {
                var (nextEventType, nextData) = await ReadNextSseEventAsync(reader, pushCts.Token);
                if (nextEventType != "notifications" || string.IsNullOrWhiteSpace(nextData))
                {
                    continue;
                }
                using var nextDoc = JsonDocument.Parse(nextData);
                if (nextDoc.RootElement.TryGetProperty("latestOrderId", out var latestProp)
                    && latestProp.GetInt32() >= createdOrderId)
                {
                    receivedOrderUpdate = true;
                    break;
                }
            }
            await receivedOrderUpdate.Should().BeTrue();
        }
        finally
        {
            await using var cleanupScope = CreateScope();
            var db = cleanupScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var inv = await db.InventoryItems.SingleAsync(i => i.ProductVariantId == variantId);
            inv.QuantityOnHand = initialOnHand;
            inv.QuantityReserved = initialReserved;
            await db.SaveChangesAsync();
        }
    }

    private static async Task<(string EventType, string Data)> ReadNextSseEventAsync(StreamReader reader, CancellationToken ct)
    {
        var eventType = "message";
        var data = new StringBuilder();
        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
            {
                break;
            }
            if (line.Length == 0)
            {
                if (data.Length > 0)
                {
                    break;
                }
                continue;
            }
            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                eventType = line["event:".Length..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0) data.Append('\n');
                data.Append(line["data:".Length..].TrimStart());
            }
        }
        return (eventType, data.ToString());
    }

    [Test]
    public async Task BusinessAndStockIntelligencePages_RenderAllTabsAndValuations()
    {
        using var admin = AdminClient;

        foreach (var path in new[]
        {
            "/admin/reports",
            "/admin/reports/intelligence?tab=pnl&preset=30d",
            "/admin/reports/intelligence?tab=categories&preset=all",
            "/admin/reports/intelligence?tab=matrix&preset=all",
            "/admin/reports/intelligence?tab=timing&preset=all",
            "/admin/reports/intelligence?tab=cod&preset=all",
            "/admin/reports/stock-intelligence",
            "/admin/inventory?view=movements",
            "/admin/orders?channel=whatsapp"
        })
        {
            using var res = await admin.GetAsync(path);
            await res.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        }

        var pnlHtml = await admin.GetStringAsync("/admin/reports/intelligence?tab=pnl");
        await pnlHtml.Should().Contain("Cost of Goods Sold (COGS)");
        await pnlHtml.Should().Contain("Monthly Profit &amp; Loss Breakdown");

        var stockHtml = await admin.GetStringAsync("/admin/reports/stock-intelligence");
        await stockHtml.Should().Contain("Dead Stock Capital (30d+)");
        await stockHtml.Should().Contain("Stock Value (Cost)");
    }

    [Test]
    public async Task BulkOrderUpdate_TransitionsMultipleOrdersAndReflectsInCodClearing()
    {
        int variantId;
        int initialOnHand;
        int initialReserved;

        await using (var prepScope = CreateScope())
        {
            var db = prepScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var candidate = await db.ProductVariants
                .Include(v => v.Product)
                .Where(v => v.IsActive && !v.IsDeleted && v.Product != null && !v.Product.IsDeleted)
                .OrderBy(v => v.Id)
                .FirstAsync();
            variantId = candidate.Id;

            var inv = await db.InventoryItems.SingleAsync(i => i.ProductVariantId == variantId);
            if (inv.AvailableQuantity < 10)
            {
                inv.QuantityOnHand = inv.QuantityReserved + 10;
                await db.SaveChangesAsync();
            }
            initialOnHand = inv.QuantityOnHand;
            initialReserved = inv.QuantityReserved;
        }

        try
        {
            int orderId1;
            int orderId2;
            await using (var scope = CreateScope())
            {
                var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
                orderId1 = await admin.CreateManualOrderAsync(new ManualOrderRequest
                {
                    Channel = "whatsapp",
                    CustomerName = "Bulk Test One",
                    PhoneNumber = "01799001101",
                    Division = "Khulna",
                    District = "Khulna",
                    Thana = "Khulna Sadar",
                    StreetAddress = "21 South Central Road",
                    DeliveryCharge = 50m,
                    InitialStatus = OrderStatus.Processing,
                    Items = [new ManualOrderLineRequest(variantId, 1, 1000m)]
                });

                orderId2 = await admin.CreateManualOrderAsync(new ManualOrderRequest
                {
                    Channel = "phone",
                    CustomerName = "Bulk Test Two",
                    PhoneNumber = "01799001102",
                    Division = "Khulna",
                    District = "Khulna",
                    Thana = "Khulna Sadar",
                    StreetAddress = "22 South Central Road",
                    DeliveryCharge = 50m,
                    InitialStatus = OrderStatus.Processing,
                    Items = [new ManualOrderLineRequest(variantId, 1, 1500m)]
                });

                var bulkResult = await admin.BulkUpdateOrderStatusAsync([orderId1, orderId2], OrderStatus.InTransit);
                await bulkResult.Succeeded.Should().BeEqualTo(2);
                await bulkResult.Failed.Should().BeEqualTo(0);

                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var statuses = await db.Orders.AsNoTracking()
                    .Where(o => o.Id == orderId1 || o.Id == orderId2)
                    .Select(o => o.Status)
                    .ToListAsync();
                await statuses.All(s => s == OrderStatus.InTransit).Should().BeTrue();
            }

            await using (var biScope = CreateScope())
            {
                var bi = biScope.ServiceProvider.GetRequiredService<AdminBusinessIntelligenceService>();
                var report = await bi.GetBusinessIntelligenceAsync("30d");
                await (report.CodAndChannels.InTransitOrderCount >= 2).Should().BeTrue();
                await (report.CodAndChannels.InTransitCodReceivable >= 2600m).Should().BeTrue();
            }
        }
        finally
        {
            await using var cleanupScope = CreateScope();
            var db = cleanupScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var inv = await db.InventoryItems.SingleAsync(i => i.ProductVariantId == variantId);
            inv.QuantityOnHand = initialOnHand;
            inv.QuantityReserved = initialReserved;
            await db.SaveChangesAsync();
        }
    }
}
