using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using JASIntWeb.Persistence;
using JASIntWeb.Services;
using JASIntWeb.Services.Seo;
using Microsoft.EntityFrameworkCore;

namespace JASIntWeb.Endpoints;

public static class MetaFeedEndpoints
{
    private static readonly XNamespace G = "http://base.google.com/ns/1.0";

    // StringWriter otherwise declares UTF-16, while the HTTP response sends UTF-8 bytes.
    private sealed class Utf8StringWriter(StringBuilder builder) : StringWriter(builder)
    {
        public override Encoding Encoding => Encoding.UTF8;
    }

    extension (IEndpointRouteBuilder endpoints)
    {
        public IEndpointRouteBuilder MapMetaFeedEndpoints()
        {
            // 1. Meta XML Product Catalog Feed
            endpoints.MapGet("/feeds/meta.xml", HandleMetaXmlFeed)
                .CacheOutput(p => p.Expire(TimeSpan.FromHours(1)).Tag("catalog"));
            endpoints.MapGet("/api/feeds/meta-products.xml", HandleMetaXmlFeed)
                .CacheOutput(p => p.Expire(TimeSpan.FromHours(1)).Tag("catalog"));

            // 2. Meta CSV Product Catalog Feed
            endpoints.MapGet("/feeds/meta.csv", HandleMetaCsvFeed)
                .CacheOutput(p => p.Expire(TimeSpan.FromHours(1)).Tag("catalog"));
            endpoints.MapGet("/api/feeds/meta-products.csv", HandleMetaCsvFeed)
                .CacheOutput(p => p.Expire(TimeSpan.FromHours(1)).Tag("catalog"));

            // 3. Google Merchant Center XML Feed
            endpoints.MapGet("/feeds/google.xml", HandleGoogleMerchantXmlFeed)
                .CacheOutput(p => p.Expire(TimeSpan.FromHours(1)).Tag("catalog"));

            return endpoints;
        }
    }

    private static async Task<IResult> ValidateTokenAsync(HttpContext context, DeliverySettingsService settingsService)
    {
        var settings = await settingsService.GetSettingsAsync();
        if (!string.IsNullOrWhiteSpace(settings.CatalogFeedToken))
        {
            var token = context.Request.Query["token"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(token) || !string.Equals(token, settings.CatalogFeedToken, StringComparison.Ordinal))
            {
                return Results.Unauthorized();
            }
        }
        return Results.Ok();
    }

    private static string ResolveBaseUrl(IServiceProvider services)
    {
        var raw = services.GetService<ISeoService>()?.PublicBaseUrl;
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = "https://www.jasinternational.com.bd";
        }
        return raw.TrimEnd('/') + "/";
    }

    private static async Task<IResult> HandleMetaXmlFeed(HttpContext context, IServiceScopeFactory scopeFactory)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var settingsSvc = scope.ServiceProvider.GetRequiredService<DeliverySettingsService>();
        var tokenCheck = await ValidateTokenAsync(context, settingsSvc);
        if (tokenCheck is not Microsoft.AspNetCore.Http.HttpResults.Ok) return tokenCheck;

        var baseUrl = ResolveBaseUrl(scope.ServiceProvider);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var campaignPricing = scope.ServiceProvider.GetService<CampaignPricingService>();

        var inventoryMap = await db.InventoryItems.AsNoTracking()
            .ToDictionaryAsync(i => i.ProductVariantId, i => i.AvailableQuantity);

        var variants = await db.ProductVariants.AsNoTracking()
            .Include(v => v.Product).ThenInclude(p => p!.Brand)
            .Include(v => v.Product).ThenInclude(p => p!.Category)
            .Include(v => v.Product).ThenInclude(p => p!.ProductImages)
            .Include(v => v.Options).ThenInclude(o => o.ProductAttributeOption).ThenInclude(pao => pao!.ProductAttributeDefinition).ThenInclude(pad => pad!.AttributeDefinition)
            .Where(v => v.IsActive && !v.IsDeleted && v.Product != null && !v.Product.IsDeleted
                && v.Product.Category != null && !v.Product.Category.IsDeleted
                && (v.Product.Category.ParentCategoryId == null || !v.Product.Category.ParentCategory!.IsDeleted))
            .OrderBy(v => v.ProductId)
            .ThenBy(v => v.Id)
            .ToListAsync();

        var offers = campaignPricing is not null && variants.Count > 0
            ? await campaignPricing.ResolveVariantOffersAsync(
                variants.Select(v => (v.ProductId, v.Id, v.SellingPrice, v.CompareAtPrice)).ToList())
            : new Dictionary<int, JASIntWeb.Client.Dtos.ActiveCampaignDiscountDto>();

        var channel = new XElement("channel",
            new XElement("title", "JAS International · Meta Advantage+ Catalog"),
            new XElement("link", baseUrl),
            new XElement("description", "Dynamic product catalog feed for Meta Ads, Instagram Shopping & Facebook Shops")
        );

        foreach (var v in variants)
        {
            var prod = v.Product!;
            var realBrandName = prod.Brand?.Name;
            var brandName = realBrandName ?? "JAS International";
            var availableStock = inventoryMap.TryGetValue(v.Id, out var qty) ? qty : 0;
            var inStock = availableStock > 0;

            var prodImage = !string.IsNullOrWhiteSpace(v.ImageUrl)
                            ? v.ImageUrl
                            : (prod.ProductImages?.OrderBy(i => i.SortOrder).FirstOrDefault()?.ImageUrl
                                ?? prod.MainImageUrl
                                ?? "/jas-logo.png");

            if (!prodImage.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !prodImage.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                prodImage = baseUrl.TrimEnd('/') + (prodImage.StartsWith('/') ? prodImage : "/" + prodImage);
            }

            var productUrl = $"{baseUrl}product/{prod.Slug}?variant={v.Id}";
            var id = (!string.IsNullOrWhiteSpace(v.SKU) ? v.SKU : $"V{v.Id}").Trim().ToUpperInvariant();
            var title = BuildVariantTitle(v, prod);

            var description = !string.IsNullOrWhiteSpace(prod.Description) ? prod.Description.Trim() : title;
            description = Regex.Replace(description, "<.*?>", string.Empty);
            if (description.Length > 4900) description = description[..4900];

            var (label0, label1, label2, label3, label4) = ComputeCustomLabels(v, prod, availableStock);

            var item = new XElement("item",
                new XElement(G + "id", id),
                new XElement(G + "item_group_id", $"P{prod.Id}"),
                new XElement(G + "title", new XCData(title)),
                new XElement(G + "description", new XCData(description)),
                new XElement(G + "link", productUrl),
                new XElement(G + "image_link", prodImage),
                new XElement(G + "brand", brandName),
                new XElement(G + "condition", "new"),
                new XElement(G + "availability", inStock ? "in stock" : "out of stock"),
                new XElement(G + "price", $"{v.SellingPrice:0.00} BDT"),
                new XElement(G + "google_product_category", ResolveGoogleProductCategory(prod.Category?.Slug)),
                new XElement(G + "custom_label_0", label0),
                new XElement(G + "custom_label_1", label1),
                new XElement(G + "custom_label_2", label2),
                new XElement(G + "custom_label_3", label3),
                new XElement(G + "custom_label_4", label4)
            );

            var validGtin = ProductIdentifierHelper.NormalizeValidGtin(v.Barcode);
            if (!string.IsNullOrWhiteSpace(validGtin))
            {
                item.Add(new XElement(G + "gtin", validGtin));
                item.Add(new XElement(G + "identifier_exists", "true"));
            }
            else if (ProductIdentifierHelper.ShouldDeclareIdentifierMissing(realBrandName, validGtin))
            {
                item.Add(new XElement(G + "identifier_exists", "false"));
            }

            var variantColor = ResolveVariantColor(v);
            if (!string.IsNullOrWhiteSpace(variantColor))
            {
                item.Add(new XElement(G + "color", variantColor));
            }

            if (offers.TryGetValue(v.Id, out var offer) && offer.EffectivePrice < v.SellingPrice)
            {
                var regular = offer.RegularPrice > v.SellingPrice ? offer.RegularPrice : v.SellingPrice;
                item.SetElementValue(G + "price", $"{regular:0.00} BDT");
                item.Add(new XElement(G + "sale_price", $"{offer.EffectivePrice:0.00} BDT"));
            }
            else if (v.CompareAtPrice.HasValue && v.CompareAtPrice.Value > v.SellingPrice)
            {
                item.Add(new XElement(G + "sale_price", $"{v.SellingPrice:0.00} BDT"));
                item.SetElementValue(G + "price", $"{v.CompareAtPrice.Value:0.00} BDT");
            }

            if (!string.IsNullOrWhiteSpace(prod.Category?.Name))
            {
                item.Add(new XElement(G + "product_type", prod.Category.Name));
            }

            channel.Add(item);
        }

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement("rss",
                new XAttribute(XNamespace.Xmlns + "g", G.NamespaceName),
                new XAttribute("version", "2.0"),
                channel
            )
        );

        var sb = new StringBuilder();
        using (var writer = new Utf8StringWriter(sb))
        {
            doc.Save(writer);
        }

        return Results.Content(sb.ToString(), "application/xml; charset=utf-8", Encoding.UTF8);
    }

    private static async Task<IResult> HandleMetaCsvFeed(HttpContext context, IServiceScopeFactory scopeFactory)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var settingsSvc = scope.ServiceProvider.GetRequiredService<DeliverySettingsService>();
        var tokenCheck = await ValidateTokenAsync(context, settingsSvc);
        if (tokenCheck is not Microsoft.AspNetCore.Http.HttpResults.Ok) return tokenCheck;

        var baseUrl = ResolveBaseUrl(scope.ServiceProvider);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var campaignPricing = scope.ServiceProvider.GetService<CampaignPricingService>();

        var inventoryMap = await db.InventoryItems.AsNoTracking()
            .ToDictionaryAsync(i => i.ProductVariantId, i => i.AvailableQuantity);

        var variants = await db.ProductVariants.AsNoTracking()
            .Include(v => v.Product).ThenInclude(p => p!.Brand)
            .Include(v => v.Product).ThenInclude(p => p!.Category)
            .Include(v => v.Product).ThenInclude(p => p!.ProductImages)
            .Include(v => v.Options).ThenInclude(o => o.ProductAttributeOption).ThenInclude(pao => pao!.ProductAttributeDefinition).ThenInclude(pad => pad!.AttributeDefinition)
            .Where(v => v.IsActive && !v.IsDeleted && v.Product != null && !v.Product.IsDeleted
                && v.Product.Category != null && !v.Product.Category.IsDeleted
                && (v.Product.Category.ParentCategoryId == null || !v.Product.Category.ParentCategory!.IsDeleted))
            .OrderBy(v => v.ProductId)
            .ThenBy(v => v.Id)
            .ToListAsync();

        var offers = campaignPricing is not null && variants.Count > 0
            ? await campaignPricing.ResolveVariantOffersAsync(
                variants.Select(v => (v.ProductId, v.Id, v.SellingPrice, v.CompareAtPrice)).ToList())
            : new Dictionary<int, JASIntWeb.Client.Dtos.ActiveCampaignDiscountDto>();

        var sb = new StringBuilder();
        sb.AppendLine("id,title,description,availability,condition,price,link,image_link,brand,item_group_id,google_product_category,gtin,identifier_exists,custom_label_0,custom_label_1,custom_label_2,custom_label_3,custom_label_4");

        foreach (var v in variants)
        {
            var prod = v.Product!;
            var realBrandName = prod.Brand?.Name;
            var brandName = realBrandName ?? "JAS International";
            var availableStock = inventoryMap.TryGetValue(v.Id, out var qty) ? qty : 0;
            var inStock = availableStock > 0;

            var prodImage = !string.IsNullOrWhiteSpace(v.ImageUrl)
                            ? v.ImageUrl
                            : (prod.ProductImages?.OrderBy(i => i.SortOrder).FirstOrDefault()?.ImageUrl
                                ?? prod.MainImageUrl
                                ?? "/jas-logo.png");

            if (!prodImage.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !prodImage.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                prodImage = baseUrl.TrimEnd('/') + (prodImage.StartsWith('/') ? prodImage : "/" + prodImage);
            }

            var productUrl = $"{baseUrl}product/{prod.Slug}?variant={v.Id}";
            var id = (!string.IsNullOrWhiteSpace(v.SKU) ? v.SKU : $"V{v.Id}").Trim().ToUpperInvariant();
            var title = BuildVariantTitle(v, prod);

            var description = !string.IsNullOrWhiteSpace(prod.Description) ? prod.Description : title;
            description = Regex.Replace(description, "<.*?>", string.Empty);
            if (description.Length > 2000) description = description[..2000];

            var availability = inStock ? "in stock" : "out of stock";
            var effectiveCsvPrice = offers.TryGetValue(v.Id, out var csvOffer) && csvOffer.EffectivePrice < v.SellingPrice
                ? csvOffer.EffectivePrice
                : v.SellingPrice;
            var price = $"{effectiveCsvPrice:0.00} BDT";
            var itemGroupId = $"P{prod.Id}";
            var googleCat = ResolveGoogleProductCategory(prod.Category?.Slug);
            var validCsvGtin = ProductIdentifierHelper.NormalizeValidGtin(v.Barcode);
            var gtin = validCsvGtin ?? "";
            var identifierExists = !string.IsNullOrWhiteSpace(validCsvGtin)
                ? "true"
                : (ProductIdentifierHelper.ShouldDeclareIdentifierMissing(realBrandName, validCsvGtin) ? "false" : "");

            var (label0, label1, label2, label3, label4) = ComputeCustomLabels(v, prod, availableStock);

            sb.AppendLine($"{CsvEscape(id)},{CsvEscape(title)},{CsvEscape(description)},{availability},new,{price},{CsvEscape(productUrl)},{CsvEscape(prodImage)},{CsvEscape(brandName)},{CsvEscape(itemGroupId)},{CsvEscape(googleCat)},{CsvEscape(gtin)},{identifierExists},{CsvEscape(label0)},{CsvEscape(label1)},{CsvEscape(label2)},{CsvEscape(label3)},{CsvEscape(label4)}");
        }

        return Results.Content(sb.ToString(), "text/csv; charset=utf-8", Encoding.UTF8);
    }

    private static async Task<IResult> HandleGoogleMerchantXmlFeed(HttpContext context, IServiceScopeFactory scopeFactory)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var settingsSvc = scope.ServiceProvider.GetRequiredService<DeliverySettingsService>();
        var tokenCheck = await ValidateTokenAsync(context, settingsSvc);
        if (tokenCheck is not Microsoft.AspNetCore.Http.HttpResults.Ok) return tokenCheck;

        var deliveryRates = await settingsSvc.GetSettingsAsync();
        var baseUrl = ResolveBaseUrl(scope.ServiceProvider);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var campaignPricing = scope.ServiceProvider.GetService<CampaignPricingService>();

        var inventoryMap = await db.InventoryItems.AsNoTracking()
            .ToDictionaryAsync(i => i.ProductVariantId, i => i.AvailableQuantity);

        var variants = await db.ProductVariants.AsNoTracking()
            .Include(v => v.Product).ThenInclude(p => p!.Brand)
            .Include(v => v.Product).ThenInclude(p => p!.Category)
            .Include(v => v.Product).ThenInclude(p => p!.ProductImages)
            .Include(v => v.Options).ThenInclude(o => o.ProductAttributeOption).ThenInclude(pao => pao!.ProductAttributeDefinition).ThenInclude(pad => pad!.AttributeDefinition)
            .Where(v => v.IsActive && !v.IsDeleted && v.Product != null && !v.Product.IsDeleted
                && v.Product.Category != null && !v.Product.Category.IsDeleted
                && (v.Product.Category.ParentCategoryId == null || !v.Product.Category.ParentCategory!.IsDeleted))
            .OrderBy(v => v.ProductId)
            .ThenBy(v => v.Id)
            .ToListAsync();

        var offers = campaignPricing is not null && variants.Count > 0
            ? await campaignPricing.ResolveVariantOffersAsync(
                variants.Select(v => (v.ProductId, v.Id, v.SellingPrice, v.CompareAtPrice)).ToList())
            : new Dictionary<int, JASIntWeb.Client.Dtos.ActiveCampaignDiscountDto>();

        var channel = new XElement("channel",
            new XElement("title", "JAS International · Google Merchant Center Feed"),
            new XElement("link", baseUrl),
            new XElement("description", "Google Shopping & Merchant Center Product Feed for Bangladesh")
        );

        foreach (var v in variants)
        {
            var prod = v.Product!;
            var availableStock = inventoryMap.TryGetValue(v.Id, out var qty) ? qty : 0;
            offers.TryGetValue(v.Id, out var offer);
            channel.Add(BuildGoogleMerchantItem(v, prod, availableStock, baseUrl, deliveryRates, offer));
        }

        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement("rss",
                new XAttribute(XNamespace.Xmlns + "g", G.NamespaceName),
                new XAttribute("version", "2.0"),
                channel
            )
        );

        var sb = new StringBuilder();
        using (var writer = new Utf8StringWriter(sb))
        {
            doc.Save(writer);
        }

        return Results.Content(sb.ToString(), "application/xml; charset=utf-8", Encoding.UTF8);
    }

    private static (string Label0, string Label1, string Label2, string Label3, string Label4) ComputeCustomLabels(
        Persistence.Entities.ProductVariant variant,
        Persistence.Entities.Product product,
        int availableStock)
    {
        // Custom Label 0: Margin Tier
        string label0;
        if (variant.CostPrice > 0 && variant.SellingPrice > 0)
        {
            var marginPercent = (variant.SellingPrice - variant.CostPrice) / variant.SellingPrice * 100m;
            label0 = marginPercent >= 30m ? "High Margin" : (marginPercent >= 15m ? "Standard Margin" : "Low Margin");
        }
        else
        {
            label0 = "Standard Margin";
        }

        // Custom Label 1: Price Tier
        var label1 = variant.SellingPrice switch
        {
            < 1000m => "Under 1000 BDT",
            < 5000m => "1000-5000 BDT",
            < 15000m => "5000-15000 BDT",
            _ => "Above 15000 BDT"
        };

        // Custom Label 2: Best Seller / Featured
        var label2 = product.IsFeatured ? "BestSeller" : "Standard";

        // Custom Label 3: New Arrival
        var label3 = product.IsNewArrival ? "NewArrival" : "Regular";

        // Custom Label 4: Real Stock Status
        var label4 = availableStock switch
        {
            > 5 => "InStock",
            > 0 => "LowStock",
            _ => "OutOfStock"
        };

        return (label0, label1, label2, label3, label4);
    }

    private static string CsvEscape(string value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";
        var escaped = value.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ");
        return $"\"{escaped}\"";
    }

    public static string ResolveGoogleProductCategory(string? categorySlug) => (categorySlug?.ToLowerInvariant().Trim()) switch
    {
        "true-wireless-earbuds" or "tws" or "neckbands" or "neckband" or "headphones" or "audio-earbuds" or "audio"
            => "Electronics > Audio > Audio Components > Headphones & Headsets",
        "speakers" or "portable-speakers"
            => "Electronics > Audio > Audio Components > Speakers",
        "microphones" or "microphone"
            => "Electronics > Audio > Audio Components > Microphones",
        "smart-watches" or "smartwatches" or "smart-wearables"
            => "Electronics > Wearable Technology > Smartwatches",
        "fitness-bands"
            => "Electronics > Wearable Technology > Activity Trackers",
        "watch-accessories"
            => "Electronics > Electronics Accessories > Watch Accessories",
        "power-charging" or "power-banks" or "wall-chargers" or "wireless-chargers" or "chargers-power-banks"
            => "Electronics > Electronics Accessories > Power > Power Adapters & Chargers",
        "cables" or "cables-adapters"
            => "Electronics > Electronics Accessories > Cables",
        "converters-hubs"
            => "Electronics > Electronics Accessories > Computer Components > USB & FireWire Hubs",
        "tripods-lighting" or "creator-gear" or "creator-essentials" or "tripods-stands"
            => "Cameras & Optics > Camera & Optic Accessories > Tripods & Monopods",
        "cases-protection" or "screen-protectors" or "protective-cases" or "coolers-stands" or "phone-coolers" or "phone-stands" or "ipad-tablet-accessories"
            => "Electronics > Electronics Accessories",
        _ => "Electronics"
    };

    public static XElement BuildGoogleMerchantItem(
        Persistence.Entities.ProductVariant v,
        Persistence.Entities.Product prod,
        int availableStock,
        string baseUrl,
        Persistence.Entities.DeliverySettings deliveryRates,
        JASIntWeb.Client.Dtos.ActiveCampaignDiscountDto? offer = null)
    {
        var normalizedBaseUrl = baseUrl.TrimEnd('/') + "/";
        var realBrandName = prod.Brand?.Name?.Trim();
        var inStock = availableStock > 0;

        static string ToAbsoluteUrl(string url, string baseUrlWithSlash) =>
            url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? url
                : baseUrlWithSlash.TrimEnd('/') + (url.StartsWith('/') ? url : "/" + url);

        var primaryRawImage = !string.IsNullOrWhiteSpace(v.ImageUrl)
            ? v.ImageUrl
            : (prod.ProductImages?.OrderBy(i => i.SortOrder).FirstOrDefault()?.ImageUrl
                ?? prod.MainImageUrl
                ?? "/jas-logo.png");
        var prodImage = ToAbsoluteUrl(primaryRawImage, normalizedBaseUrl);

        var additionalImages = new List<string>();
        if (!string.IsNullOrWhiteSpace(prod.MainImageUrl))
            additionalImages.Add(ToAbsoluteUrl(prod.MainImageUrl, normalizedBaseUrl));
        if (prod.ProductImages is not null)
        {
            foreach (var img in prod.ProductImages.OrderBy(i => i.SortOrder))
            {
                if (!string.IsNullOrWhiteSpace(img.ImageUrl))
                    additionalImages.Add(ToAbsoluteUrl(img.ImageUrl, normalizedBaseUrl));
            }
        }

        var canonicalUrl = $"{normalizedBaseUrl}product/{prod.Slug}";
        var productUrl = $"{canonicalUrl}?variant={v.Id}";
        var id = (!string.IsNullOrWhiteSpace(v.SKU) ? v.SKU : $"V{v.Id}").Trim().ToUpperInvariant();
        var title = BuildVariantTitle(v, prod);

        var description = !string.IsNullOrWhiteSpace(prod.Description) ? prod.Description.Trim() : title;
        description = Regex.Replace(description, "<.*?>", string.Empty);
        if (description.Length > 4900) description = description[..4900];

        var hasCampaignDiscount = offer is not null && offer.EffectivePrice < v.SellingPrice;
        var hasCompareAtDiscount = !hasCampaignDiscount && v.CompareAtPrice.HasValue && v.CompareAtPrice.Value > v.SellingPrice;
        var effectivePrice = hasCampaignDiscount ? offer!.EffectivePrice : v.SellingPrice;
        var shippingPrice = OrderAdvancePolicy.DeliveryCharge(deliveryRates, null, null, effectivePrice);

        var (label0, label1, label2, label3, label4) = ComputeCustomLabels(v, prod, availableStock);

        var item = new XElement("item",
            new XElement(G + "id", id),
            new XElement(G + "item_group_id", $"P{prod.Id}"),
            new XElement(G + "title", new XCData(title)),
            new XElement(G + "description", new XCData(description)),
            new XElement(G + "link", productUrl),
            new XElement(G + "canonical_link", canonicalUrl),
            new XElement(G + "image_link", prodImage),
            new XElement(G + "condition", "new"),
            new XElement(G + "availability", inStock ? "in stock" : "out of stock"),
            new XElement(G + "price", $"{v.SellingPrice:0.00} BDT"),
            new XElement(G + "google_product_category", ResolveGoogleProductCategory(prod.Category?.Slug)),
            new XElement(G + "custom_label_0", label0),
            new XElement(G + "custom_label_1", label1),
            new XElement(G + "custom_label_2", label2),
            new XElement(G + "custom_label_3", label3),
            new XElement(G + "custom_label_4", label4),
            // Align nationwide shipping with ProductDetails (including free-delivery threshold).
            new XElement(G + "shipping",
                new XElement(G + "country", "BD"),
                new XElement(G + "service", "Standard Delivery"),
                new XElement(G + "price", $"{shippingPrice:0.00} BDT"),
                new XElement(G + "min_handling_time", 0),
                new XElement(G + "max_handling_time", 1),
                new XElement(G + "min_transit_time", 2),
                new XElement(G + "max_transit_time", 4)
            )
        );

        foreach (var extraImg in additionalImages
            .Where(u => !string.Equals(u, prodImage, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(10))
        {
            item.Add(new XElement(G + "additional_image_link", extraImg));
        }

        if (!string.IsNullOrWhiteSpace(realBrandName))
        {
            item.Add(new XElement(G + "brand", realBrandName));
        }

        var validGtin = ProductIdentifierHelper.NormalizeValidGtin(v.Barcode);
        if (!string.IsNullOrWhiteSpace(validGtin))
        {
            item.Add(new XElement(G + "gtin", validGtin));
            item.Add(new XElement(G + "identifier_exists", "true"));
        }
        else if (ProductIdentifierHelper.ShouldDeclareIdentifierMissing(realBrandName, validGtin))
        {
            item.Add(new XElement(G + "identifier_exists", "false"));
        }

        var variantColor = ResolveVariantColor(v);
        if (!string.IsNullOrWhiteSpace(variantColor))
            item.Add(new XElement(G + "color", variantColor));

        var variantSize = ResolveVariantOption(v, "size", "capacity", "storage", "wattage");
        if (!string.IsNullOrWhiteSpace(variantSize))
            item.Add(new XElement(G + "size", variantSize));

        var variantMaterial = ResolveVariantOption(v, "material");
        if (!string.IsNullOrWhiteSpace(variantMaterial))
            item.Add(new XElement(G + "material", variantMaterial));

        if (hasCampaignDiscount)
        {
            var regular = offer!.RegularPrice > v.SellingPrice ? offer.RegularPrice : v.SellingPrice;
            item.SetElementValue(G + "price", $"{regular:0.00} BDT");
            item.Add(new XElement(G + "sale_price", $"{offer.EffectivePrice:0.00} BDT"));
            var effectiveDates = FormatSalePriceEffectiveDate(offer.StartsAt, offer.EndsAt);
            if (!string.IsNullOrWhiteSpace(effectiveDates))
                item.Add(new XElement(G + "sale_price_effective_date", effectiveDates));
        }
        else if (hasCompareAtDiscount)
        {
            item.Add(new XElement(G + "sale_price", $"{v.SellingPrice:0.00} BDT"));
            item.SetElementValue(G + "price", $"{v.CompareAtPrice!.Value:0.00} BDT");
        }

        if (!string.IsNullOrWhiteSpace(prod.Category?.Name))
        {
            item.Add(new XElement(G + "product_type", prod.Category.Name));
        }

        return item;
    }

    public static string? FormatSalePriceEffectiveDate(DateTimeOffset? startsAt, DateTimeOffset? endsAt)
    {
        if (!startsAt.HasValue || !endsAt.HasValue || endsAt.Value <= startsAt.Value)
            return null;

        var startBdt = BangladeshTime.ToBdt(startsAt.Value);
        var endBdt = BangladeshTime.ToBdt(endsAt.Value);
        return $"{startBdt:yyyy-MM-ddTHH:mm}+0600/{endBdt:yyyy-MM-ddTHH:mm}+0600";
    }

    private static string? ResolveVariantColor(Persistence.Entities.ProductVariant v) =>
        ResolveVariantOption(v, "color", "colour");

    private static string? ResolveVariantOption(Persistence.Entities.ProductVariant v, params string[] keys) =>
        v.Options
            .Where(o => o.ProductAttributeOption != null
                && !string.IsNullOrWhiteSpace(o.ProductAttributeOption.Value)
                && keys.Any(k =>
                    o.ProductAttributeOption.ProductAttributeDefinition?.AttributeDefinition?.Code?.Equals(k, StringComparison.OrdinalIgnoreCase) == true
                    || o.ProductAttributeOption.ProductAttributeDefinition?.AttributeDefinition?.Name?.Equals(k, StringComparison.OrdinalIgnoreCase) == true))
            .Select(o => o.ProductAttributeOption!.Value.Trim())
            .FirstOrDefault();

    public static string BuildVariantTitle(Persistence.Entities.ProductVariant v, Persistence.Entities.Product prod)
    {
        var optionNames = string.Join(" / ", v.Options
            .Where(o => o.ProductAttributeOption != null && !string.IsNullOrWhiteSpace(o.ProductAttributeOption.Value))
            .OrderBy(o => o.ProductAttributeOption!.ProductAttributeDefinition?.SortOrder ?? 0)
            .ThenBy(o => o.ProductAttributeDefinitionId)
            .Select(o => o.ProductAttributeOption!.Value.Trim())
            .Where(val => !string.IsNullOrWhiteSpace(val)));

        if (!string.IsNullOrWhiteSpace(optionNames))
        {
            return $"{prod.Name} - {optionNames}";
        }

        // Avoid odd numeric suffixes like "2-3" or "~guid-1"
        if (!string.IsNullOrWhiteSpace(v.OptionSignature) &&
            !v.OptionSignature.Equals("Default", StringComparison.OrdinalIgnoreCase) &&
            !Regex.IsMatch(v.OptionSignature.Trim(), @"^~?[0-9a-fA-F-]+$"))
        {
            return $"{prod.Name} - {v.OptionSignature.Trim()}";
        }

        return prod.Name;
    }
}
