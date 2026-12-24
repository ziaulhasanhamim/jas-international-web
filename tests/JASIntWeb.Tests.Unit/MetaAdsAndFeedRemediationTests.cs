using System.Xml.Linq;
using JASIntWeb.Client.Dtos;
using JASIntWeb.Endpoints;
using JASIntWeb.Persistence.Entities;

namespace JASIntWeb.Tests.Unit;

public class MetaAdsAndFeedRemediationTests
{
    private static Product CreateDummyProduct(string name) => new()
    {
        Name = name,
        Slug = "test-slug",
        Details = "<p>Details</p>",
        MainImageUrl = "/test.webp",
        CategoryId = 1
    };

    [Test]
    [Arguments("true-wireless-earbuds", "Electronics > Audio > Audio Components > Headphones & Headsets")]
    [Arguments("neckband", "Electronics > Audio > Audio Components > Headphones & Headsets")]
    [Arguments("speakers", "Electronics > Audio > Audio Components > Speakers")]
    [Arguments("smart-watches", "Electronics > Wearable Technology > Smartwatches")]
    [Arguments("power-banks", "Electronics > Electronics Accessories > Power > Power Adapters & Chargers")]
    [Arguments("cables", "Electronics > Electronics Accessories > Cables")]
    [Arguments("tripods-lighting", "Cameras & Optics > Camera & Optic Accessories > Tripods & Monopods")]
    [Arguments("cases-protection", "Electronics > Electronics Accessories")]
    [Arguments("unknown-category", "Electronics")]
    [Arguments(null, "Electronics")]
    public async Task ResolveGoogleProductCategory_MapsAllStorefrontTaxonomiesAccurately(string? categorySlug, string expectedTaxonomy)
    {
        var result = MetaFeedEndpoints.ResolveGoogleProductCategory(categorySlug);
        await result.Should().BeEqualTo(expectedTaxonomy);
    }

    [Test]
    public async Task BuildVariantTitle_FormatsOptionsAccurately()
    {
        var product = CreateDummyProduct("realme Buds Wireless 5 ANC Neckband");
        var defColor = new ProductAttributeDefinition { SortOrder = 1 };
        var defWarranty = new ProductAttributeDefinition { SortOrder = 2 };

        var optColor = new ProductAttributeOption { Value = "Black", ProductAttributeDefinition = defColor };
        var optWarranty = new ProductAttributeOption { Value = "12 Months Warranty", ProductAttributeDefinition = defWarranty };

        var variant = new ProductVariant
        {
            Product = product,
            SKU = "REALME-BW5-BLK",
            OptionSignature = "2-3",
            Options =
            [
                new ProductVariantOption { ProductAttributeOption = optColor },
                new ProductVariantOption { ProductAttributeOption = optWarranty }
            ]
        };

        var title = MetaFeedEndpoints.BuildVariantTitle(variant, product);
        await title.Should().BeEqualTo("realme Buds Wireless 5 ANC Neckband - Black / 12 Months Warranty");
    }

    [Test]
    public async Task BuildVariantTitle_OmitsNumericOptionSignatures()
    {
        var product = CreateDummyProduct("realme Buds Wireless 5 ANC Neckband");
        var variant = new ProductVariant
        {
            Product = product,
            SKU = "REALME-BW5-BLK",
            OptionSignature = "2-3",
            Options = []
        };

        var title = MetaFeedEndpoints.BuildVariantTitle(variant, product);
        await title.Should().BeEqualTo("realme Buds Wireless 5 ANC Neckband");
    }

    [Test]
    public async Task BuildVariantTitle_PreservesHumanReadableOptionSignature()
    {
        var product = CreateDummyProduct("Anker 737 Power Bank");
        var variant = new ProductVariant
        {
            Product = product,
            SKU = "ANKER-737",
            OptionSignature = "24000mAh 140W",
            Options = []
        };

        var title = MetaFeedEndpoints.BuildVariantTitle(variant, product);
        await title.Should().BeEqualTo("Anker 737 Power Bank - 24000mAh 140W");
    }

    [Test]
    public async Task BuildGoogleMerchantItem_AlignsIdentifiersShippingCanonicalAndSaleDates()
    {
        XNamespace g = "http://base.google.com/ns/1.0";
        var settings = new DeliverySettings { OutsideFee = 120m, FreeDeliveryThreshold = 2000m };

        var brandedProduct = new Product
        {
            Id = 42,
            Name = "realme Buds Wireless 5 ANC Neckband",
            Slug = "realme-buds-wireless-5-anc",
            Description = "<p>ANC neckband earbuds.</p>",
            Details = "<p>Details</p>",
            MainImageUrl = "/images/main.webp",
            CategoryId = 1,
            Category = new Category { Name = "Neckbands", Slug = "neckband" },
            Brand = new Brand { Name = "realme", Slug = "realme" },
            ProductImages =
            [
                new ProductImage { ProductId = 42, ImageUrl = "/images/gallery-1.webp", SortOrder = 1 },
                new ProductImage { ProductId = 42, ImageUrl = "/images/gallery-2.webp", SortOrder = 2 }
            ]
        };

        var colorAttr = new ProductAttributeDefinition
        {
            SortOrder = 1,
            AttributeDefinition = new AttributeDefinition { Code = "color", Name = "Color" }
        };
        var brandedVariant = new ProductVariant
        {
            Id = 101,
            ProductId = 42,
            Product = brandedProduct,
            SKU = "jas-rm-w5-blk",
            Barcode = "00017152", // internal store EAN-8 — must NOT be emitted as global GTIN
            ImageUrl = "/images/black.webp",
            SellingPrice = 2500m,
            Options = [new ProductVariantOption { ProductAttributeOption = new ProductAttributeOption { Value = "Midnight Black", ProductAttributeDefinition = colorAttr } }]
        };

        var startsAt = new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.FromHours(6));
        var endsAt = new DateTimeOffset(2026, 12, 31, 23, 59, 0, TimeSpan.FromHours(6));
        var offer = new ActiveCampaignDiscountDto(1, "Year End", "year-end", "SALE", "red", 2200m, 2500m, 300m, 12, endsAt, false, startsAt);

        var brandedItem = MetaFeedEndpoints.BuildGoogleMerchantItem(
            brandedVariant, brandedProduct, availableStock: 5, "https://www.jasinternational.com.bd/", settings, offer);

        await brandedItem.Element(g + "id")!.Value.Should().BeEqualTo("JAS-RM-W5-BLK");
        await brandedItem.Element(g + "item_group_id")!.Value.Should().BeEqualTo("P42");
        await brandedItem.Element(g + "canonical_link")!.Value.Should().BeEqualTo("https://www.jasinternational.com.bd/product/realme-buds-wireless-5-anc");
        await brandedItem.Element(g + "link")!.Value.Should().BeEqualTo("https://www.jasinternational.com.bd/product/realme-buds-wireless-5-anc?variant=101");
        await brandedItem.Element(g + "brand")!.Value.Should().BeEqualTo("realme");
        await brandedItem.Element(g + "color")!.Value.Should().BeEqualTo("Midnight Black");
        await brandedItem.Element(g + "gtin").Should().BeNull();
        await brandedItem.Element(g + "identifier_exists").Should().BeNull();
        await brandedItem.Element(g + "price")!.Value.Should().BeEqualTo("2500.00 BDT");
        await brandedItem.Element(g + "sale_price")!.Value.Should().BeEqualTo("2200.00 BDT");
        await brandedItem.Element(g + "sale_price_effective_date")!.Value.Should().BeEqualTo("2026-12-10T00:00+0600/2026-12-31T23:59+0600");
        await brandedItem.Element(g + "shipping")!.Element(g + "price")!.Value.Should().BeEqualTo("0.00 BDT");
        await brandedItem.Elements(g + "additional_image_link").Count().Should().BeEqualTo(3);

        // Unbranded product with valid GS1 GTIN absent should omit <g:brand>, emit identifier_exists=false, and charge OutsideFee below free threshold.
        var unbrandedProduct = new Product
        {
            Id = 55,
            Name = "Smart Case for Redmi Pad 2",
            Slug = "smart-case-for-redmi-pad-2",
            Details = "<p>Details</p>",
            MainImageUrl = "/images/case.webp",
            CategoryId = 2,
            Brand = null
        };
        var unbrandedVariant = new ProductVariant
        {
            Id = 202,
            ProductId = 55,
            Product = unbrandedProduct,
            SKU = "JAS-CASE-RP2",
            SellingPrice = 850m,
            Barcode = null
        };

        var unbrandedItem = MetaFeedEndpoints.BuildGoogleMerchantItem(
            unbrandedVariant, unbrandedProduct, availableStock: 0, "https://www.jasinternational.com.bd/", settings);

        await unbrandedItem.Element(g + "brand").Should().BeNull();
        await unbrandedItem.Element(g + "identifier_exists")!.Value.Should().BeEqualTo("false");
        await unbrandedItem.Element(g + "availability")!.Value.Should().BeEqualTo("out of stock");
        await unbrandedItem.Element(g + "shipping")!.Element(g + "price")!.Value.Should().BeEqualTo("120.00 BDT");

        // Valid global EAN-13 must emit <g:gtin> and identifier_exists=true.
        unbrandedVariant.Barcode = "4895180792144";
        var withGtin = MetaFeedEndpoints.BuildGoogleMerchantItem(
            unbrandedVariant, unbrandedProduct, availableStock: 2, "https://www.jasinternational.com.bd/", settings);
        await withGtin.Element(g + "gtin")!.Value.Should().BeEqualTo("4895180792144");
        await withGtin.Element(g + "identifier_exists")!.Value.Should().BeEqualTo("true");
    }

    [Test]
    public async Task FormatSalePriceEffectiveDate_FormatsBdtOffsetRangeAndRejectsInvalidRanges()
    {
        var startUtc = new DateTimeOffset(2026, 12, 10, 6, 0, 0, TimeSpan.Zero);
        var endUtc = new DateTimeOffset(2026, 12, 12, 18, 0, 0, TimeSpan.Zero);

        await MetaFeedEndpoints.FormatSalePriceEffectiveDate(startUtc, endUtc)
            .Should().BeEqualTo("2026-12-10T12:00+0600/2026-12-13T00:00+0600");
        await MetaFeedEndpoints.FormatSalePriceEffectiveDate(endUtc, startUtc).Should().BeNull();
        await MetaFeedEndpoints.FormatSalePriceEffectiveDate(startUtc, null).Should().BeNull();
    }
}
