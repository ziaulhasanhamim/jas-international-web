using JASIntWeb.Client.Dtos;
using JASIntWeb.Helpers;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration;

public class CouponRulesIntegrationTests : JasIntegrationTestBase
{
    [Test]
    public async Task ValidateCouponAsync_WithIncludeCategoryAndExcludeBrand_CorrectlyApplies()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var couponSvc = scope.ServiceProvider.GetRequiredService<CouponService>();

        // 1. Create Category "Earbuds"
        var category = new Category { Name = "Earbuds Integration", Slug = "earbuds-integration" };
        db.Categories.Add(category);

        // 2. Create Brands "Ulanzi" and "Anker"
        var ulanzi = new Brand { Name = "Ulanzi", Slug = "ulanzi" };
        var anker = new Brand { Name = "Anker Audio", Slug = "anker-audio" };
        db.Brands.AddRange(ulanzi, anker);
        await db.SaveChangesAsync();

        // 3. Create Products
        var prodA = new Product { Name = "Ulanzi Earbuds", Slug = "ulanzi-earbuds", Details = "", CategoryId = category.Id, BrandId = ulanzi.Id, MainImageUrl = "" };
        var varA = new ProductVariant { SKU = "ULZ-EB-01", SellingPrice = 1000m, IsDefault = true, Product = prodA };
        prodA.ProductVariants.Add(varA);

        var prodB = new Product { Name = "Anker Soundcore", Slug = "anker-soundcore", Details = "", CategoryId = category.Id, BrandId = anker.Id, MainImageUrl = "" };
        var varB = new ProductVariant { SKU = "ANK-SC-01", SellingPrice = 2000m, IsDefault = true, Product = prodB };
        prodB.ProductVariants.Add(varB);

        db.Products.AddRange(prodA, prodB);

        // 4. Create Targeting Coupon:
        // Applies to all "Earbuds" except brand "Ulanzi" -> 20% discount
        var coupon = new Coupon
        {
            Code = "EARBUDS20",
            DiscountType = CouponDiscountType.Percentage,
            DiscountValue = 20,
            IncludedCategoryIds = [category.Id],
            ExcludedBrandIds = [ulanzi.Id],
            IsActive = true
        };
        db.Coupons.Add(coupon);
        await db.SaveChangesAsync();

        // Test Case 1: Cart contains only Ulanzi earbuds -> Should reject!
        var ulanziCart = new List<CartLineRequest> { new(varA.Id, 1) };
        var resUlanzi = await couponSvc.ValidateCouponAsync("EARBUDS20", 1000m, 100m, ulanziCart);
        await resUlanzi.IsValid.Should().BeFalse();
        await resUlanzi.Message!.Contains("not valid for any items in your cart").Should().BeTrue();

        // Test Case 2: Cart contains Anker earbuds -> Should apply 20% on 2000 = 400!
        var ankerCart = new List<CartLineRequest> { new(varB.Id, 1) };
        var resAnker = await couponSvc.ValidateCouponAsync("EARBUDS20", 2000m, 100m, ankerCart);
        await resAnker.IsValid.Should().BeTrue();
        await resAnker.DiscountAmount.Should().BeEqualTo(400m);

        // Test Case 3: Mixed cart (Ulanzi 1000 + Anker 2000 = subtotal 3000)
        // Discount should be 20% of 2000 = 400 (NOT 20% of 3000 = 600)
        var mixedCart = new List<CartLineRequest> { new(varA.Id, 1), new(varB.Id, 1) };
        var resMixed = await couponSvc.ValidateCouponAsync("EARBUDS20", 3000m, 100m, mixedCart);
        await resMixed.IsValid.Should().BeTrue();
        await resMixed.DiscountAmount.Should().BeEqualTo(400m);
    }

    [Test]
    public async Task ValidateCouponAsync_CombinedDiscountAndFreeDelivery_PaymentRestrictions_AndCustomerNote()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var couponSvc = scope.ServiceProvider.GetRequiredService<CouponService>();

        db.Coupons.AddRange(
            new Coupon
            {
                Code = "ONLINE11FREE",
                DiscountType = CouponDiscountType.Percentage,
                DiscountValue = 11m,
                IncludesFreeDelivery = true,
                PaymentRestriction = CouponPaymentRestriction.FullOnlineOnly,
                CustomerNote = "Enjoy 11% off + free delivery with full online payment!",
                IsActive = true
            },
            new Coupon
            {
                Code = "CODFLAT150FREE",
                DiscountType = CouponDiscountType.FixedAmount,
                DiscountValue = 150m,
                IncludesFreeDelivery = true,
                PaymentRestriction = CouponPaymentRestriction.CodOnly,
                CustomerNote = "Valid exclusively on Cash on Delivery orders.",
                IsActive = true
            });
        await db.SaveChangesAsync();

        // Preview before payment method selection allows validating combined benefit + returning customer note
        var previewRes = await couponSvc.ValidateCouponAsync("ONLINE11FREE", 2000m, 150m);
        await previewRes.IsValid.Should().BeTrue();
        await previewRes.IncludesFreeDelivery.Should().BeTrue();
        await previewRes.ItemDiscountAmount.Should().BeEqualTo(220m);
        await previewRes.DeliveryDiscountAmount.Should().BeEqualTo(150m);
        await previewRes.DiscountAmount.Should().BeEqualTo(370m);
        await previewRes.PaymentRestriction.Should().BeEqualTo(CouponPaymentRestriction.FullOnlineOnly);
        await previewRes.CustomerNote.Should().BeEqualTo("Enjoy 11% off + free delivery with full online payment!");

        // FullOnlineOnly rejects COD & BkashAdvance, accepts FullPayment
        var rejectCod = await couponSvc.ValidateCouponAsync("ONLINE11FREE", 2000m, 150m, paymentMethod: "COD");
        await rejectCod.IsValid.Should().BeFalse();
        await rejectCod.Message!.Contains("Full Online Payment").Should().BeTrue();

        var rejectAdvance = await couponSvc.ValidateCouponAsync("ONLINE11FREE", 2000m, 150m, paymentMethod: "BkashAdvance");
        await rejectAdvance.IsValid.Should().BeFalse();

        var acceptFull = await couponSvc.ValidateCouponAsync("ONLINE11FREE", 2000m, 150m, paymentMethod: "FullPayment");
        await acceptFull.IsValid.Should().BeTrue();
        await acceptFull.DiscountAmount.Should().BeEqualTo(370m);

        // CodOnly rejects FullPayment, accepts COD & BkashAdvance, and stacks fixed discount + delivery waiver
        var rejectFullOnCod = await couponSvc.ValidateCouponAsync("CODFLAT150FREE", 2000m, 120m, paymentMethod: "FullPayment");
        await rejectFullOnCod.IsValid.Should().BeFalse();
        await rejectFullOnCod.Message!.Contains("Cash on Delivery").Should().BeTrue();

        var acceptCod = await couponSvc.ValidateCouponAsync("CODFLAT150FREE", 2000m, 120m, paymentMethod: "COD");
        await acceptCod.IsValid.Should().BeTrue();
        await acceptCod.ItemDiscountAmount.Should().BeEqualTo(150m);
        await acceptCod.DeliveryDiscountAmount.Should().BeEqualTo(120m);
        await acceptCod.DiscountAmount.Should().BeEqualTo(270m);
        await acceptCod.CustomerNote.Should().BeEqualTo("Valid exclusively on Cash on Delivery orders.");

        var acceptAdvanceCod = await couponSvc.ValidateCouponAsync("CODFLAT150FREE", 2000m, 120m, paymentMethod: "BkashAdvance");
        await acceptAdvanceCod.IsValid.Should().BeTrue();
    }

    [Test]
    public async Task CheckoutAsync_EnforcesCouponPaymentRestriction_AndAppliesCombinedDiscount()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();

        var ds = await db.DeliverySettings.FirstAsync();
        ds.HubDistrict = "Khulna";
        ds.HubCityFee = 80m;
        ds.OutsideFee = 150m;
        ds.FreeDeliveryThreshold = null;
        ds.RequireAdvanceForCOD = false;
        ds.RequireTransactionId = false;

        var category = new Category { Name = "Coupon Checkout Gear", Slug = "coupon-checkout-gear" };
        db.Categories.Add(category);
        await db.SaveChangesAsync();

        var prod = new Product { Name = "Studio Mic", Slug = "studio-mic-combo", Details = "", CategoryId = category.Id, MainImageUrl = "/jas-logo.png" };
        var variant = new ProductVariant { SKU = "MIC-CMB-1", SellingPrice = 2000m, IsDefault = true, IsActive = true, Product = prod };
        prod.ProductVariants.Add(variant);
        db.Products.Add(prod);
        await db.SaveChangesAsync();

        db.InventoryItems.Add(new InventoryItem { ProductVariantId = variant.Id, QuantityOnHand = 10, QuantityReserved = 0 });
        db.Coupons.Add(new Coupon
        {
            Code = "PAYONLINE11",
            DiscountType = CouponDiscountType.Percentage,
            DiscountValue = 11m,
            IncludesFreeDelivery = true,
            PaymentRestriction = CouponPaymentRestriction.FullOnlineOnly,
            CustomerNote = "11% Off + Free Delivery unlocked!",
            IsActive = true
        });
        await db.SaveChangesAsync();

        // Attempting COD checkout with FullOnlineOnly coupon fails server-side
        var codAttempt = await shop.CheckoutAsync(null, new CheckoutRequest
        {
            RequestId = Guid.NewGuid(),
            CustomerName = "Test Buyer",
            PhoneNumber = "01712345678",
            Division = "Dhaka",
            District = "Dhaka",
            Thana = "Dhanmondi",
            City = "Dhanmondi",
            Address = "House 12, Dhanmondi",
            PaymentMethod = "COD",
            CouponCode = "PAYONLINE11",
            Items = [new(variant.Id, 1)]
        });
        await (codAttempt is Error codErr && codErr.Message.Contains("Full Online Payment")).Should().BeTrue();

        // FullPayment checkout applies 11% (220) + Outside delivery (150) = 370 total discount -> Total 1780
        var onlineAttempt = await shop.CheckoutAsync(null, new CheckoutRequest
        {
            RequestId = Guid.NewGuid(),
            CustomerName = "Test Buyer",
            PhoneNumber = "01712345678",
            Division = "Dhaka",
            District = "Dhaka",
            Thana = "Dhanmondi",
            City = "Dhanmondi",
            Address = "House 12, Dhanmondi",
            PaymentMethod = "FullPayment",
            SenderPhoneNumber = "01712345678",
            CouponCode = "PAYONLINE11",
            Items = [new(variant.Id, 1)],
            ExpectedTotal = 1780m
        });
        var result = onlineAttempt.Unwrap();
        await result.DiscountAmount.Should().BeEqualTo(370m);
        await result.DeliveryCharge.Should().BeEqualTo(150m);
        await result.Total.Should().BeEqualTo(1780m);
    }
}
