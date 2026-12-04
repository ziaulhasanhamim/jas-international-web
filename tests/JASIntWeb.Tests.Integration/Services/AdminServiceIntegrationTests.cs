using JASIntWeb.Client.Dtos;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Services.Meta;
using JASIntWeb.Helpers;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace JASIntWeb.Tests.Integration.Services;

public class AdminServiceIntegrationTests : JasIntegrationTestBase
{
    [Test]
    [Arguments("TEST_FBCLID_123", null)]
    [Arguments("fbclid", null)]
    [Arguments("IwAR_MixedCASE.WithSuffix", "IwAR_MixedCASE.WithSuffix")]
    public async Task Checkout_StoresOnlyValidUnmodifiedClickAttribution(string click, string? expected)
    {
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var placed = (await shop.CheckoutAsync(null, new CheckoutRequest
        {
            RequestId = Guid.NewGuid(), Items = [new CartLineRequest(1, 1)],
            CustomerName = "Attribution Regression", PhoneNumber = "01712345678",
            Address = "Test address", Division = "Khulna", District = "Khulna",
            Thana = "Khulna Sadar", City = "Khulna", PaymentMethod = "COD",
            Fbclid = click, Fbc = "fb.1.1796400451596." + click
        })).Unwrap();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var order = await db.Orders.AsNoTracking().SingleAsync(o => o.Id == placed.OrderId);
        await order.Fbclid.Should().BeEqualTo(expected);
        await order.Fbc.Should().BeEqualTo(expected is null ? null : "fb.1.1796400451596." + expected);
        await order.MetaPurchaseSent.Should().BeFalse();
    }

    [Test]
    [Arguments(OrderStatus.Delivered)]
    [Arguments(OrderStatus.Cancelled)]
    public async Task ProcessingTransition_SendsPurchaseOnceBeforeFinalStatus(OrderStatus finalStatus)
    {
        await using var scope = CreateScope();
        var placed = await PlaceMetaOrderAsync(scope.ServiceProvider);
        var meta = Substitute.For<IMetaConversionsApiService>();
        var admin = ActivatorUtilities.CreateInstance<AdminService>(scope.ServiceProvider, meta);

        await admin.ChangeOrderAsync(new OrderEditForm { Id = placed.OrderId, Status = "Processing" });
        await meta.Received(1).EnqueuePurchaseEventAsync(Arg.Is<Order>(o => o.Id == placed.OrderId && o.Status == OrderStatus.Processing));

        await admin.ChangeOrderAsync(new OrderEditForm { Id = placed.OrderId, Status = "Processing", AdminNotes = "Confirmed by phone" });
        await admin.ChangeOrderAsync(new OrderEditForm { Id = placed.OrderId, Status = finalStatus.ToString() });
        await meta.Received(1).EnqueuePurchaseEventAsync(Arg.Is<Order>(o => o.Id == placed.OrderId));
        if (finalStatus == OrderStatus.Delivered)
            await meta.Received(1).EnqueueDeliveredEventAsync(Arg.Is<Order>(o => o.Id == placed.OrderId));
        else
            await meta.Received(1).EnqueueCancelledEventAsync(Arg.Is<Order>(o => o.Id == placed.OrderId));
    }

    [Test]
    public async Task PendingCancellation_DoesNotSendPurchase()
    {
        await using var scope = CreateScope();
        var placed = await PlaceMetaOrderAsync(scope.ServiceProvider);
        var meta = Substitute.For<IMetaConversionsApiService>();
        var admin = ActivatorUtilities.CreateInstance<AdminService>(scope.ServiceProvider, meta);
        await admin.ChangeOrderAsync(new OrderEditForm { Id = placed.OrderId, Status = "Cancelled" });
        await meta.DidNotReceiveWithAnyArgs().EnqueuePurchaseEventAsync(default!);
        await meta.Received(1).EnqueueCancelledEventAsync(Arg.Is<Order>(o => o.Id == placed.OrderId));
    }

    private static async Task<CheckoutResult> PlaceMetaOrderAsync(IServiceProvider services)
    {
        var shop = services.GetRequiredService<ShoppingService>();
        return (await shop.CheckoutAsync(null, new CheckoutRequest
        {
            RequestId = Guid.NewGuid(), Items = [new CartLineRequest(1, 1)],
            CustomerName = "Test Confirmation", PhoneNumber = "01712345678",
            Address = "Test address", Division = "Khulna", District = "Khulna",
            Thana = "Khulna Sadar", City = "Khulna", PaymentMethod = "COD"
        })).Unwrap();
    }

    [Test]
    public async Task ToggleCategoryFeaturedAsync_TogglesPlacementInDatabase()
    {
        await using var scope = CreateScope();
        var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var catId = 1; // Power & Chargers (featured = true in seed)
        await admin.ToggleCategoryFeaturedAsync(catId);

        var placement = await db.CategoryPlacements.AsNoTracking()
            .FirstOrDefaultAsync(p => p.CategoryId == catId && p.PlacementType == CategoryPlacementType.HomepageFeatured);

        await placement.Should().NotBeNull();
        await placement!.IsActive.Should().BeFalse();

        // Toggle again
        await admin.ToggleCategoryFeaturedAsync(catId);
        var placement2 = await db.CategoryPlacements.AsNoTracking()
            .FirstOrDefaultAsync(p => p.CategoryId == catId && p.PlacementType == CategoryPlacementType.HomepageFeatured);

        await placement2!.IsActive.Should().BeTrue();
    }

    [Test]
    public async Task DeleteCategoryAsync_SoftDeletesCategory()
    {
        await using var scope = CreateScope();
        var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var cat = new Category { Name = "Temporary Category", Slug = "temp-cat-test" };
        db.Categories.Add(cat);
        await db.SaveChangesAsync();

        await admin.DeleteCategoryAsync(cat.Id);

        var inDb = await db.Categories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cat.Id);
        await inDb.Should().NotBeNull();
        await inDb!.IsDeleted.Should().BeTrue();
    }

    [Test]
    public async Task SaveBrandAsync_PersistsBrandToDatabase()
    {
        await using var scope = CreateScope();
        var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var brandForm = new BrandEditForm
        {
            Id = 0,
            Name = "Sony Audio",
            Slug = "sony-audio",
            LogoUrl = "https://example.com/sony.png",
            Description = "World leading audio brand",
            IsFeatured = true,
            SortOrder = 5
        };

        await admin.SaveBrandAsync(brandForm);

        var inDb = await db.Brands.AsNoTracking().FirstOrDefaultAsync(b => b.Name == "Sony Audio");
        await inDb.Should().NotBeNull();
        await inDb!.Slug.Should().BeEqualTo("sony-audio");
        await inDb.LogoUrl.Should().BeEqualTo("https://example.com/sony.png");
        await inDb.IsFeatured.Should().BeTrue();
    }

    [Test]
    public async Task DeleteBrandAsync_SoftDeletesBrand()
    {
        await using var scope = CreateScope();
        var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var brand = new Brand { Name = "Brand To Delete", Slug = "brand-to-delete" };
        db.Brands.Add(brand);
        await db.SaveChangesAsync();

        await admin.DeleteBrandAsync(brand.Id);

        var inDb = await db.Brands.AsNoTracking().FirstOrDefaultAsync(b => b.Id == brand.Id);
        await inDb.Should().NotBeNull();
        await inDb!.IsDeleted.Should().BeTrue();
    }
}
