using System.Net;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration;

public class AdminCustomerCrmAndInquiriesTests : JasIntegrationTestBase
{
    [Test]
    public async Task CrmAndInquiriesRoutes_RequireAdminAndRenderPages()
    {
        using var anon = Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var inqRes = await anon.GetAsync("/admin/inquiries");
        await (inqRes.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden).Should().BeTrue();

        var contactRes = await anon.GetAsync("/admin/customers/contacts/new");
        await (contactRes.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden).Should().BeTrue();

        using var admin = AdminClient;
        var inqHtml = await admin.GetStringAsync("/admin/inquiries");
        await inqHtml.Should().Contain("Product Requests &amp; Stock Inquiries");

        var contactHtml = await admin.GetStringAsync("/admin/customers/contacts/new");
        await contactHtml.Should().Contain("Save Customer Contact &amp; Notes");
    }

    [Test]
    public async Task OfflineVipContact_WithoutOrders_AppearsInDirectoryDetailsAndOrderPrefill()
    {
        await using (var scope = CreateScope())
        {
            var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
            var saved = await admin.SaveCustomerContactAsync(new CustomerContactSaveRequest
            {
                FullName = "Rezaul Karim VIP",
                PhoneNumber = "+880 1777-889900",
                AlternatePhone = "01911000222",
                MessengerHandle = "fb.com/rezaul.khulna",
                CompanyOrShopName = "Khulna Gadgets Plaza",
                SourceChannel = "showroom",
                IsVip = true,
                Tags = "VIP, Showroom, Wholesale",
                Division = "Khulna",
                District = "Khulna",
                Thana = "Khulna Sadar",
                FullAddress = "Shop 12, Picture Palace More",
                Notes = "Regular offline buyer; prefers factory-sealed global versions."
            });

            await saved.NormalizedPhone.Should().BeEqualTo("01777889900");
        }

        using var adminClient = AdminClient;
        var vipListHtml = await adminClient.GetStringAsync("/admin/customers?filter=vip");
        await vipListHtml.Should().Contain("Rezaul Karim VIP");
        await vipListHtml.Should().Contain("Khulna Gadgets Plaza");
        await vipListHtml.Should().Contain("Saved Contact");
        await vipListHtml.Should().Contain("VIP");

        var detailHtml = await adminClient.GetStringAsync("/admin/customers/p-01777889900");
        await detailHtml.Should().Contain("Rezaul Karim VIP");
        await detailHtml.Should().Contain("01911000222");
        await detailHtml.Should().Contain("fb.com/rezaul.khulna");
        await detailHtml.Should().Contain("Regular offline buyer; prefers factory-sealed global versions.");

        var orderCreateHtml = await adminClient.GetStringAsync("/admin/orders/new?phone=01777889900");
        await orderCreateHtml.Should().Contain("Rezaul Karim VIP");
        await orderCreateHtml.Should().Contain("Shop 12, Picture Palace More");
    }

    [Test]
    public async Task OutOfStockInquiry_TriggersLiveNotificationAndReadyToNotifyWhenRestocked()
    {
        int variantId;
        int initialOnHand;
        int initialReserved;
        string productName;

        await using (var prepScope = CreateScope())
        {
            var db = prepScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var candidate = await db.ProductVariants
                .Include(v => v.Product)
                .Where(v => v.IsActive && !v.IsDeleted && v.Product != null && !v.Product.IsDeleted)
                .OrderBy(v => v.Id)
                .FirstAsync();
            variantId = candidate.Id;
            productName = candidate.Product!.Name;

            var inv = await db.InventoryItems.SingleAsync(i => i.ProductVariantId == variantId);
            initialOnHand = inv.QuantityOnHand;
            initialReserved = inv.QuantityReserved;

            // Force out-of-stock state
            inv.QuantityOnHand = inv.QuantityReserved;
            await db.SaveChangesAsync();
        }

        try
        {
            int inquiryId;
            await using (var scope = CreateScope())
            {
                var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
                inquiryId = await admin.CreateCustomerInquiryAsync(new CustomerInquiryCreateRequest
                {
                    CustomerName = "Sadia Afrin",
                    PhoneNumber = "01766554433",
                    MessengerHandle = "Sadia Afrin BD",
                    SourceChannel = "whatsapp",
                    ProductVariantId = variantId,
                    DesiredQuantity = 2,
                    Channel = "whatsapp",
                    Type = CustomerInquiryType.OutOfStockRequest,
                    Notes = "Ask her on WhatsApp as soon as stock returns."
                });

                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var created = await db.CustomerInquiries.AsNoTracking().SingleAsync(i => i.Id == inquiryId);
                await created.Status.Should().BeEqualTo(CustomerInquiryStatus.WaitingForStock);
                await created.RequestedProductName.Should().Contain(productName);
            }

            await using (var notifScope1 = CreateScope())
            {
                var notifs = notifScope1.ServiceProvider.GetRequiredService<AdminNotificationService>();
                var snapBefore = await notifs.GetSnapshotAsync();
                await snapBefore.Counts.BackInStockInquiries.Should().BeEqualTo(0);
            }

            // Now restock the product variant!
            await using (var restockScope = CreateScope())
            {
                var db = restockScope.ServiceProvider.GetRequiredService<AppDbContext>();
                var inv = await db.InventoryItems.SingleAsync(i => i.ProductVariantId == variantId);
                inv.QuantityOnHand = inv.QuantityReserved + 6;
                await db.SaveChangesAsync();
            }

            await using (var checkScope = CreateScope())
            {
                var dir = checkScope.ServiceProvider.GetRequiredService<AdminCustomerDirectoryService>();
                var board = await dir.GetInquiriesAsync("ready");
                var row = board.Items.SingleOrDefault(i => i.InquiryId == inquiryId);
                await row.Should().NotBeNull();
                await row!.IsBackInStockNow.Should().BeTrue();
                await row.CurrentAvailableStock.Should().BeEqualTo(6);

                var notifs = checkScope.ServiceProvider.GetRequiredService<AdminNotificationService>();
                var snapAfter = await notifs.GetSnapshotAsync();
                await (snapAfter.Counts.BackInStockInquiries >= 1).Should().BeTrue();
                await snapAfter.Items.Any(i => i.Category == "inquiry_restocked" && i.Title.Contains("Sadia Afrin")).Should().BeTrue();
            }

            using var adminClient = AdminClient;
            var readyHtml = await adminClient.GetStringAsync("/admin/inquiries?filter=ready");
            await readyHtml.Should().Contain("Sadia Afrin");
            await readyHtml.Should().Contain("Back in Stock (6)");
            await readyHtml.Should().Contain("https://wa.me/8801766554433");

            // Mark contacted and confirm it clears from BackInStockInquiries alerts
            await using (var contactScope = CreateScope())
            {
                var admin = contactScope.ServiceProvider.GetRequiredService<AdminService>();
                await admin.UpdateCustomerInquiryStatusAsync(inquiryId, CustomerInquiryStatus.Contacted);

                var db = contactScope.ServiceProvider.GetRequiredService<AppDbContext>();
                var updated = await db.CustomerInquiries.Include(i => i.CustomerContact).SingleAsync(i => i.Id == inquiryId);
                await updated.Status.Should().BeEqualTo(CustomerInquiryStatus.Contacted);
                await updated.NotifiedAt.HasValue.Should().BeTrue();
                await updated.CustomerContact!.LastContactedAt.HasValue.Should().BeTrue();

                var notifs = contactScope.ServiceProvider.GetRequiredService<AdminNotificationService>();
                var snapCleared = await notifs.GetSnapshotAsync();
                await snapCleared.Items.Any(i => i.Id == $"inquiry-restocked-{inquiryId}").Should().BeFalse();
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
