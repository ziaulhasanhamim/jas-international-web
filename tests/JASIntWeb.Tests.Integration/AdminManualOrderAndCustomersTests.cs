using System.Net;
using JASIntWeb.Client.Dtos;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration;

public class AdminManualOrderAndCustomersTests : JasIntegrationTestBase
{
    [Test]
    public async Task AdminRoutes_NewOrderAndCustomers_RequireAdminAuthorization()
    {
        using var anon = Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var createRes = await anon.GetAsync("/admin/orders/new");
        await (createRes.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden).Should().BeTrue();

        var customersRes = await anon.GetAsync("/admin/customers");
        await (customersRes.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden).Should().BeTrue();

        using var admin = AdminClient;
        var createHtml = await admin.GetStringAsync("/admin/orders/new");
        await createHtml.Should().Contain("Create Order on Behalf of Customer");

        var customersHtml = await admin.GetStringAsync("/admin/customers");
        await customersHtml.Should().Contain("Customers, Offline VIPs &amp; Contacts");

        await using var userScope = CreateScope();
        var db = userScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var firstUserId = await db.Users.AsNoTracking().OrderBy(u => u.Id).Select(u => u.Id).FirstAsync();
        var userDetailHtml = await admin.GetStringAsync($"/admin/users/{firstUserId}");
        await userDetailHtml.Should().Contain($"User ID #{firstUserId}");
        var userEditHtml = await admin.GetStringAsync($"/admin/users/{firstUserId}/edit");
        await userEditHtml.Should().Contain($"User ID #{firstUserId}");
    }

    [Test]
    public async Task CreateManualOrder_WhatsAppProcessingAndCancel_UpdatesStockPaymentAndInvoice()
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
            initialOnHand = inv.QuantityOnHand;
            initialReserved = inv.QuantityReserved;
            if (inv.AvailableQuantity < 5)
            {
                inv.QuantityOnHand = inv.QuantityReserved + 10;
                initialOnHand = inv.QuantityOnHand;
                await db.SaveChangesAsync();
            }
        }

        int orderId = 0;
        try
        {
            decimal expectedTotal;
            await using (var scope = CreateScope())
            {
                var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
                orderId = await admin.CreateManualOrderAsync(new ManualOrderRequest
                {
                    Channel = "whatsapp",
                    CustomerName = "Mahmudul Hasan",
                    PhoneNumber = "01755001122",
                    Email = "mahmudul@example.com",
                    Division = "Khulna",
                    District = "Khulna",
                    Thana = "Khulna Sadar",
                    StreetAddress = "22 KDA Avenue, Shib Bari",
                    DeliveryCharge = 60m,
                    DiscountAmount = 50m,
                    InitialStatus = OrderStatus.Processing,
                    AdvancePaymentMethod = PaymentMethod.Bkash,
                    AdvancePaidAmount = 150m,
                    AdvanceReference = "WA-TRX-2026",
                    SenderPhoneNumber = "01755001122",
                    AdminNotes = "Customer confirmed over WhatsApp chat",
                    Items = [new ManualOrderLineRequest(variantId, 2)]
                });

                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var order = await db.Orders.AsNoTracking()
                    .Include(o => o.DeliveryAddress)
                    .Include(o => o.Payments)
                    .Include(o => o.Items)
                    .SingleAsync(o => o.Id == orderId);

                await order.Status.Should().BeEqualTo(OrderStatus.Processing);
                await order.UtmSource.Should().BeEqualTo("whatsapp");
                await order.UtmMedium.Should().BeEqualTo("admin_order");
                await order.PaidAmount.Should().BeEqualTo(150m);
                await order.Total.Should().BeEqualTo(order.Subtotal + 60m - 50m);
                await order.CodAmountToCollect.Should().BeEqualTo(Math.Max(0m, order.Total - 150m));
                await order.Items.Sum(i => i.Quantity).Should().BeEqualTo(2);
                expectedTotal = order.Total;

                var invAfterCreate = await db.InventoryItems.AsNoTracking().SingleAsync(i => i.ProductVariantId == variantId);
                await invAfterCreate.QuantityReserved.Should().BeEqualTo(initialReserved + 2);
                await invAfterCreate.QuantityOnHand.Should().BeEqualTo(initialOnHand);
            }

            using var adminClient = AdminClient;
            var orderPageHtml = await adminClient.GetStringAsync($"/admin/orders/{orderId}?created=1");
            await orderPageHtml.Should().Contain("WhatsApp");
            await orderPageHtml.Should().Contain("Mahmudul Hasan");
            await orderPageHtml.Should().Contain("Order created on behalf of customer");

            var invoiceHtml = await adminClient.GetStringAsync($"/admin/orders/{orderId}/invoice?format=a4");
            await invoiceHtml.Should().Contain("Mahmudul Hasan");
            await invoiceHtml.Should().Contain(expectedTotal.ToString("N2"));

            // Cancelling releases the reserved stock
            await using (var cancelScope = CreateScope())
            {
                var admin = cancelScope.ServiceProvider.GetRequiredService<AdminService>();
                await admin.ChangeOrderAsync(new OrderEditForm { Id = orderId, Status = nameof(OrderStatus.Cancelled) });

                var db = cancelScope.ServiceProvider.GetRequiredService<AppDbContext>();
                var invAfterCancel = await db.InventoryItems.AsNoTracking().SingleAsync(i => i.ProductVariantId == variantId);
                await invAfterCancel.QuantityReserved.Should().BeEqualTo(initialReserved);
                await invAfterCancel.QuantityOnHand.Should().BeEqualTo(initialOnHand);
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

    [Test]
    public async Task CreateManualOrder_ShowroomDelivered_DeductsOnHandStockWithoutReserving()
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
            initialOnHand = inv.QuantityOnHand;
            initialReserved = inv.QuantityReserved;
            if (inv.AvailableQuantity < 5)
            {
                inv.QuantityOnHand = inv.QuantityReserved + 10;
                initialOnHand = inv.QuantityOnHand;
                await db.SaveChangesAsync();
            }
        }

        try
        {
            await using var scope = CreateScope();
            var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
            var orderId = await admin.CreateManualOrderAsync(new ManualOrderRequest
            {
                Channel = "showroom",
                CustomerName = "Tariqul Islam",
                PhoneNumber = "01911223344",
                Division = "Khulna",
                District = "Khulna",
                Thana = "Khulna Sadar",
                StreetAddress = "Showroom Pickup — Khulna Shopping Complex",
                DeliveryCharge = 0m,
                InitialStatus = OrderStatus.Delivered,
                Items = [new ManualOrderLineRequest(variantId, 1, 1250m)]
            });

            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var order = await db.Orders.AsNoTracking()
                .Include(o => o.Payments)
                .SingleAsync(o => o.Id == orderId);

            await order.Status.Should().BeEqualTo(OrderStatus.Delivered);
            await order.DeliveredAt.HasValue.Should().BeTrue();
            await order.Total.Should().BeEqualTo(1250m);
            await order.Payments.Any(p => p.Method == PaymentMethod.CashOnDelivery && p.Status == PaymentStatus.Completed && p.Amount == 1250m).Should().BeTrue();

            var invAfter = await db.InventoryItems.AsNoTracking().SingleAsync(i => i.ProductVariantId == variantId);
            await invAfter.QuantityOnHand.Should().BeEqualTo(initialOnHand - 1);
            await invAfter.QuantityReserved.Should().BeEqualTo(initialReserved);

            var saleTx = await db.InventoryTransactions.AsNoTracking()
                .SingleOrDefaultAsync(t => t.ReferenceType == "Order" && t.ReferenceId == orderId && t.ProductVariantId == variantId);
            await saleTx.Should().NotBeNull();
            await saleTx!.QuantityChange.Should().BeEqualTo(-1);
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

    [Test]
    public async Task CustomersDirectory_GroupsOrdersByNormalizedPhone_AndRendersCustomerHistoryAndProducts()
    {
        List<int> variantIds;
        var initialStock = new Dictionary<int, (int OnHand, int Reserved)>();

        await using (var prepScope = CreateScope())
        {
            var db = prepScope.ServiceProvider.GetRequiredService<AppDbContext>();
            variantIds = await db.ProductVariants
                .Include(v => v.Product)
                .Where(v => v.IsActive && !v.IsDeleted && v.Product != null && !v.Product.IsDeleted)
                .OrderBy(v => v.Id)
                .Select(v => v.Id)
                .Take(2)
                .ToListAsync();

            foreach (var vid in variantIds)
            {
                var inv = await db.InventoryItems.SingleAsync(i => i.ProductVariantId == vid);
                if (inv.AvailableQuantity < 5)
                {
                    inv.QuantityOnHand = inv.QuantityReserved + 10;
                    await db.SaveChangesAsync();
                }
                initialStock[vid] = (inv.QuantityOnHand, inv.QuantityReserved);
            }
        }

        var firstVariantId = variantIds[0];
        var secondVariantId = variantIds.Count > 1 ? variantIds[1] : variantIds[0];
        var phoneA = "01811223344";
        var phoneB = "+8801811-223344";
        int firstOrderId = 0;
        int secondOrderId = 0;
        string secondProductName = "";

        try
        {
            await using (var scope = CreateScope())
            {
                var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
                firstOrderId = await admin.CreateManualOrderAsync(new ManualOrderRequest
                {
                    Channel = "whatsapp",
                    CustomerName = "Farhana Yasmin",
                    PhoneNumber = phoneA,
                    Division = "Dhaka",
                    District = "Dhaka",
                    Thana = "Dhanmondi",
                    StreetAddress = "House 12, Road 7, Dhanmondi",
                    DeliveryCharge = 100m,
                    InitialStatus = OrderStatus.Processing,
                    Items = [new ManualOrderLineRequest(firstVariantId, 1)]
                });

                secondOrderId = await admin.CreateManualOrderAsync(new ManualOrderRequest
                {
                    Channel = "phone",
                    CustomerName = "Farhana Yasmin",
                    PhoneNumber = phoneB,
                    Division = "Dhaka",
                    District = "Dhaka",
                    Thana = "Dhanmondi",
                    StreetAddress = "House 12, Road 7, Dhanmondi",
                    DeliveryCharge = 100m,
                    InitialStatus = OrderStatus.Processing,
                    Items = [new ManualOrderLineRequest(secondVariantId, 2)]
                });

                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                secondProductName = await db.OrderItems.AsNoTracking()
                    .Where(i => i.OrderId == secondOrderId)
                    .Select(i => i.ProductName)
                    .FirstAsync();
            }

            using var adminClient = AdminClient;
            var directoryHtml = await adminClient.GetStringAsync($"/admin/customers?q={Uri.EscapeDataString(phoneA)}");
            await directoryHtml.Should().Contain("Farhana Yasmin");
            await directoryHtml.Should().Contain("House 12, Road 7, Dhanmondi");
            await directoryHtml.Should().Contain(secondProductName);
            await directoryHtml.Should().Contain("/admin/customers/p-01811223344");
            await directoryHtml.Should().Contain("Guest");
            await directoryHtml.Should().Contain("Repeat");

            var detailHtml = await adminClient.GetStringAsync("/admin/customers/p-01811223344");
            await detailHtml.Should().Contain("What This Customer Ordered");
            await detailHtml.Should().Contain("Complete Order History");
            await detailHtml.Should().Contain($"#{firstOrderId}");
            await detailHtml.Should().Contain($"#{secondOrderId}");
            await detailHtml.Should().Contain(secondProductName);
            await detailHtml.Should().Contain("/admin/orders/new?phone=01811223344");

            var prefilledCreateHtml = await adminClient.GetStringAsync("/admin/orders/new?phone=01811223344");
            await prefilledCreateHtml.Should().Contain("Farhana Yasmin");
        }
        finally
        {
            await using var cleanupScope = CreateScope();
            var db = cleanupScope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var (vid, (onHand, reserved)) in initialStock)
            {
                var inv = await db.InventoryItems.SingleAsync(i => i.ProductVariantId == vid);
                inv.QuantityOnHand = onHand;
                inv.QuantityReserved = reserved;
            }
            await db.SaveChangesAsync();
        }
    }
}
