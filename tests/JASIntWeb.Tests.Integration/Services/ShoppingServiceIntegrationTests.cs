using JASIntWeb.Client.Dtos;
using JASIntWeb.Helpers;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration.Services;

public class ShoppingServiceIntegrationTests : JasIntegrationTestBase
{
    [Test]
    public async Task ChangeAsync_AddsItemToCart_PersistsInDatabase()
    {
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var token = Guid.CreateVersion7();
        var cartDto = (await shop.ChangeAsync(token, null, new CartLineRequest(1, 2), add: true)).Unwrap();

        await cartDto.Should().NotBeNull();
        await cartDto.Items.Count.Should().BeEqualTo(1);
        await cartDto.Items[0].VariantId.Should().BeEqualTo(1);
        await cartDto.Items[0].Quantity.Should().BeEqualTo(2);

        // Verify directly in PostgreSQL container
        var cartInDb = await db.Carts.Include(c => c.Items).FirstOrDefaultAsync(c => c.Token == token);
        await cartInDb.Should().NotBeNull();
        await cartInDb!.Status.Should().BeEqualTo(CartStatus.Active);
        await cartInDb.Items.Count.Should().BeEqualTo(1);
        await cartInDb.Items.First().Quantity.Should().BeEqualTo(2);
    }

    [Test]
    public async Task ChangeAsync_QuantityZero_RemovesItemFromCart()
    {
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var token = Guid.CreateVersion7();
        await shop.ChangeAsync(token, null, new CartLineRequest(1, 3), add: true);

        // Update quantity to 0
        var updated = (await shop.ChangeAsync(token, null, new CartLineRequest(1, 0), add: false)).Unwrap();
        await updated.Items.Count.Should().BeEqualTo(0);

        var cartInDb = await db.Carts.Include(c => c.Items).FirstOrDefaultAsync(c => c.Token == token);
        await cartInDb.Should().NotBeNull();
        await cartInDb!.Items.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task MergeAsync_MergesGuestItemsIntoAuthenticatedUserCart()
    {
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var userId = 2; // Customer user from base seed
        var mergeToken = Guid.CreateVersion7();

        var mergeRequest = new CartMergeRequest(mergeToken, [new CartLineRequest(1, 2)]);
        var userCart = (await shop.MergeAsync(userId, mergeRequest)).Unwrap();

        await userCart.Should().NotBeNull();
        await userCart.Items.Count.Should().BeEqualTo(1);
        await userCart.Items[0].Quantity.Should().BeEqualTo(2);

        // Verify merge receipt is recorded to prevent replay
        var receipt = await db.CartMergeReceipts.FirstOrDefaultAsync(r => r.UserId == userId && r.Token == mergeToken);
        await receipt.Should().NotBeNull();
    }

    [Test]
    public async Task CheckoutAsync_CreatesOrder_ReservesInventory_AndConvertsCart()
    {
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var token = Guid.CreateVersion7();
        await shop.ChangeAsync(token, null, new CartLineRequest(1, 2), add: true);

        var inventoryBefore = await db.InventoryItems.FirstAsync(i => i.ProductVariantId == 1);
        var initialReserved = inventoryBefore.QuantityReserved;

        var checkoutRequest = new CheckoutRequest
        {
            RequestId = Guid.NewGuid(),
            CartToken = token,
            CustomerName = "Rahim Ahmed",
            PhoneNumber = "01712345678",
            Email = "rahim@example.com",
            Division = "Khulna",
            District = "Khulna",
            Thana = "Khulna Sadar",
            City = "Khulna",
            Address = "House 12, Road 4, Sonadanga, Khulna",
            PaymentMethod = "COD",
            Items = [new CartLineRequest(1, 2)],
            ExpectedTotal = 29060m // (14,500 * 2) + 60 delivery fee inside Khulna
        };

        var result = (await shop.CheckoutAsync(null, checkoutRequest)).Unwrap();

        await result.Should().NotBeNull();
        await result.OrderId.Should().BeGreaterThan(0);
        await result.Total.Should().BeEqualTo(29060m);

        // Verify Order in DB
        var order = await db.Orders
            .Include(o => o.Items)
            .Include(o => o.DeliveryAddress)
            .FirstOrDefaultAsync(o => o.Id == result.OrderId);
        await order.Should().NotBeNull();
        await order!.DeliveryAddress!.CustomerName.Should().BeEqualTo("Rahim Ahmed");
        await order.Status.Should().BeEqualTo(OrderStatus.Pending);
        await order.Items.Count.Should().BeEqualTo(1);
        await order.Items.First().Quantity.Should().BeEqualTo(2);

        // Verify Inventory Reservation
        var inventoryAfter = await db.InventoryItems.FirstAsync(i => i.ProductVariantId == 1);
        await inventoryAfter.QuantityReserved.Should().BeEqualTo(initialReserved + 2);

        // Verify Cart is Converted and items cleared
        var cartInDb = await db.Carts.Include(c => c.Items).FirstOrDefaultAsync(c => c.Token == token);
        await cartInDb.Should().NotBeNull();
        await cartInDb!.Status.Should().BeEqualTo(CartStatus.Converted);
        await cartInDb.Items.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task CheckoutAsync_WhenQuantityExceedsAvailableStock_ReturnsError()
    {
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var token = Guid.CreateVersion7();
        await shop.ChangeAsync(token, null, new CartLineRequest(1, 2), add: true);

        // Simulate stock depletion before checkout completes
        var inv = await db.InventoryItems.FirstAsync(i => i.ProductVariantId == 1);
        inv.QuantityOnHand = 1; // only 1 left, but user cart has 2
        inv.QuantityReserved = 0;
        await db.SaveChangesAsync();

        var checkoutRequest = new CheckoutRequest
        {
            RequestId = Guid.NewGuid(),
            CartToken = token,
            CustomerName = "Over Stock Customer",
            PhoneNumber = "01712345678",
            District = "Khulna",
            Address = "Test Address, Khulna",
            PaymentMethod = "COD"
        };

        var res = await shop.CheckoutAsync(null, checkoutRequest);
        await res.IsFailure.Should().BeTrue();
    }

    [Test]
    public async Task AfterCheckout_AddingToCartOrGettingCart_WorksWithoutException()
    {
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var token = Guid.CreateVersion7();
        await shop.ChangeAsync(token, null, new CartLineRequest(1, 1), add: true);

        var checkoutRequest = new CheckoutRequest
        {
            RequestId = Guid.NewGuid(),
            CartToken = token,
            CustomerName = "Test Customer",
            PhoneNumber = "01712345678",
            District = "Dhaka",
            Thana = "Dhanmondi",
            City = "Dhanmondi",
            Address = "Test address",
            PaymentMethod = "BkashAdvance",
            SenderPhoneNumber = "01712345678",
            TransactionId = "TRX123456",
            Items = [new CartLineRequest(1, 1)]
        };

        var result = (await shop.CheckoutAsync(null, checkoutRequest)).Unwrap();
        await result.Should().NotBeNull();

        // 1. Getting cart after checkout returns empty cart without throwing DbUpdateException
        var cartAfterCheckout = await shop.GetCartAsync(token, null);
        await cartAfterCheckout.Items.Count.Should().BeEqualTo(0);

        // 2. Adding to cart after checkout generates a fresh active cart and succeeds
        var newCart = (await shop.ChangeAsync(token, null, new CartLineRequest(1, 1), add: true)).Unwrap();
        await newCart.Items.Count.Should().BeEqualTo(1);
        await newCart.Token.HasValue.Should().BeTrue();
        await newCart.Token!.Value.Should().NotBeEqualTo(token);

        // 3. Verify in database: converted cart remains intact and new active cart exists
        var convertedCart = await db.Carts.AsNoTracking().SingleOrDefaultAsync(c => c.Token == token);
        await convertedCart.Should().NotBeNull();
        await convertedCart!.Status.Should().BeEqualTo(CartStatus.Converted);

        var activeCart = await db.Carts.AsNoTracking().SingleOrDefaultAsync(c => c.Token == newCart.Token!.Value);
        await activeCart.Should().NotBeNull();
        await activeCart!.Status.Should().BeEqualTo(CartStatus.Active);
    }

    [Test]
    public async Task CheckoutAsync_WithPendingPaymentMethod_ReturnsError()
    {
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();

        var token = Guid.CreateVersion7();
        await shop.ChangeAsync(token, null, new CartLineRequest(1, 1), add: true);

        var checkoutRequest = new CheckoutRequest
        {
            RequestId = Guid.NewGuid(),
            CartToken = token,
            CustomerName = "Pending Test",
            PhoneNumber = "01712345678",
            District = "Dhaka",
            Thana = "Dhanmondi",
            City = "Dhanmondi",
            Address = "Test address",
            PaymentMethod = "Pending",
            Items = [new CartLineRequest(1, 1)]
        };

        var res = await shop.CheckoutAsync(null, checkoutRequest);
        await res.IsFailure.Should().BeTrue();
        res.TryGet(out _, out var err);
        await err!.Message.Should().Contain("valid payment method");
    }

    [Test]
    public async Task CheckoutAsync_WithBkash_MissingTransactionIdOrSenderPhone_ReturnsError()
    {
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();

        var token = Guid.CreateVersion7();
        await shop.ChangeAsync(token, null, new CartLineRequest(1, 1), add: true);

        var missingTrx = new CheckoutRequest
        {
            RequestId = Guid.NewGuid(),
            CartToken = token,
            CustomerName = "Missing Trx",
            PhoneNumber = "01712345678",
            District = "Dhaka",
            Thana = "Dhanmondi",
            City = "Dhanmondi",
            Address = "Test address",
            PaymentMethod = "BkashAdvance",
            SenderPhoneNumber = "01712345678",
            TransactionId = null,
            Items = [new CartLineRequest(1, 1)]
        };

        var resTrx = await shop.CheckoutAsync(null, missingTrx);
        await resTrx.IsFailure.Should().BeTrue();
        resTrx.TryGet(out _, out var errTrx);
        await errTrx!.Message.Should().Contain("Transaction ID");

        var missingPhone = new CheckoutRequest
        {
            RequestId = Guid.NewGuid(),
            CartToken = token,
            CustomerName = "Missing Phone",
            PhoneNumber = "01712345678",
            District = "Dhaka",
            Thana = "Dhanmondi",
            City = "Dhanmondi",
            Address = "Test address",
            PaymentMethod = "BkashAdvance",
            SenderPhoneNumber = "",
            TransactionId = "TRX123456",
            Items = [new CartLineRequest(1, 1)]
        };

        var resPhone = await shop.CheckoutAsync(null, missingPhone);
        await resPhone.IsFailure.Should().BeTrue();
        resPhone.TryGet(out _, out var errPhone);
        await errPhone!.Message.Should().Contain("sender phone number");
    }

    [Test]
    public async Task CheckoutAsync_WithValidBkash_PersistsPaymentDetailsAndReservesStock()
    {
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var token = Guid.CreateVersion7();
        await shop.ChangeAsync(token, null, new CartLineRequest(1, 1), add: true);

        var checkoutRequest = new CheckoutRequest
        {
            RequestId = Guid.NewGuid(),
            CartToken = token,
            CustomerName = "Valid Bkash Customer",
            PhoneNumber = "01712345678",
            District = "Dhaka",
            Thana = "Dhanmondi",
            City = "Dhanmondi",
            Address = "Test Road 10",
            PaymentMethod = "BkashAdvance",
            ReferenceCode = "JAS9999",
            SenderPhoneNumber = "01812345678",
            TransactionId = "9K88ABCXYZ",
            Items = [new CartLineRequest(1, 1)]
        };

        var result = (await shop.CheckoutAsync(null, checkoutRequest)).Unwrap();
        await result.Should().NotBeNull();

        var order = await db.Orders
            .Include(o => o.Payments)
            .FirstOrDefaultAsync(o => o.Id == result.OrderId);

        await order.Should().NotBeNull();
        await order!.PaymentReferenceCode.Should().BeEqualTo("JAS9999");
        await order.SenderPhoneNumber.Should().BeEqualTo("01812345678");
        await order.TransactionId.Should().BeEqualTo("9K88ABCXYZ");
        await order.Payments.Count.Should().BeEqualTo(1);
        await order.Payments.First().Method.Should().BeEqualTo(PaymentMethod.Bkash);
        await order.Payments.First().ExternalReference.Should().BeEqualTo("9K88ABCXYZ");
    }

    [Test]
    public async Task CheckoutAsync_WithBkash_WhenTransactionIdNotRequired_SucceedsWithoutTransactionId()
    {
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await db.DeliverySettings.ExecuteUpdateAsync(s => s.SetProperty(x => x.RequireTransactionId, false));
        await DeliverySettingsService.InvalidateCacheAsync(scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Caching.Hybrid.HybridCache>());

        var token = Guid.CreateVersion7();
        await shop.ChangeAsync(token, null, new CartLineRequest(1, 1), add: true);

        var checkoutRequest = new CheckoutRequest
        {
            RequestId = Guid.NewGuid(),
            CartToken = token,
            CustomerName = "No Trx Customer",
            PhoneNumber = "01712345678",
            District = "Dhaka",
            Thana = "Dhanmondi",
            City = "Dhanmondi",
            Address = "Test Road 11",
            PaymentMethod = "BkashAdvance",
            ReferenceCode = "JAS7788",
            SenderPhoneNumber = "01812345678",
            TransactionId = null,
            Items = [new CartLineRequest(1, 1)]
        };

        var result = (await shop.CheckoutAsync(null, checkoutRequest)).Unwrap();
        var order = await db.Orders.AsNoTracking().Include(o => o.Payments).SingleAsync(o => o.Id == result.OrderId);
        await order.TransactionId.Should().BeNull();
        await order.SenderPhoneNumber.Should().BeEqualTo("01812345678");
        await order.Payments.Single().Method.Should().BeEqualTo(PaymentMethod.Bkash);
        await order.Payments.Single().ExternalReference.Should().BeNull();
    }
}
