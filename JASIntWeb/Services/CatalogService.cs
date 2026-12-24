using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using NpgsqlTypes;
namespace JASIntWeb.Services;

public sealed class CatalogService(
    IDbContextFactory<AppDbContext> dbFactory,
    HybridCache cache,
    IOutputCacheStore? outputCache = null,
    CollectionService? collectionService = null,
    CampaignPricingService? campaignPricing = null)
{
    public const string TagCatalog = "catalog";
    public const string TagCategories = "categories";
    public const string TagBrands = "brands";
    public const string TagSlides = "slides";
    public const string TagSections = "sections";
    public const string TagProducts = "products";

    public const string CategoriesCacheKey = "catalog:categories";
    public const string HomeCategoriesCacheKey = "catalog:home-categories";
    public const string SlidesCacheKey = "catalog:slides";
    public const string BrandsCacheKey = "catalog:brands";
    public const string FeaturedBrandsCacheKey = "catalog:featured-brands";
    public const string HomepageSectionsCacheKey = "catalog:homepage-sections";
    public static string ProductDetailsCacheKey(string slug) => $"catalog:product:{slug.Trim().ToLowerInvariant()}";

    private static readonly HybridCacheEntryOptions LongLivedOptions = new()
    {
        Expiration = TimeSpan.FromHours(2),
        LocalCacheExpiration = TimeSpan.FromHours(2)
    };

    private static readonly HybridCacheEntryOptions StandardOptions = new()
    {
        Expiration = TimeSpan.FromMinutes(30),
        LocalCacheExpiration = TimeSpan.FromMinutes(30)
    };

    private static readonly HybridCacheEntryOptions ProductOptions = new()
    {
        Expiration = TimeSpan.FromMinutes(15),
        LocalCacheExpiration = TimeSpan.FromMinutes(15)
    };

    public async Task<List<BrandLinkDto>> BrandsAsync() =>
        await cache.GetOrCreateAsync(
            BrandsCacheKey,
            async ct =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                return await db.Brands.AsNoTracking().Where(b => !b.IsDeleted)
                    .OrderBy(b => b.SortOrder)
                    .ThenBy(b => b.Name)
                    .Select(b => new BrandLinkDto(b.Id, b.Name, b.Slug, b.LogoUrl, b.IsFeatured, b.SortOrder))
                    .ToListAsync(ct);
            },
            options: LongLivedOptions,
            tags: [TagCatalog, TagBrands]);

    public async Task<List<BrandLinkDto>> FeaturedBrandsAsync(int limit = 10) =>
        await cache.GetOrCreateAsync(
            $"{FeaturedBrandsCacheKey}_{limit}",
            async ct =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                return await db.Brands.AsNoTracking().Where(b => !b.IsDeleted && b.IsFeatured)
                    .OrderBy(b => b.SortOrder)
                    .ThenBy(b => b.Name)
                    .Take(limit)
                    .Select(b => new BrandLinkDto(b.Id, b.Name, b.Slug, b.LogoUrl, b.IsFeatured, b.SortOrder))
                    .ToListAsync(ct);
            },
            options: LongLivedOptions,
            tags: [TagCatalog, TagBrands]);

    private async Task EvictCatalogOutputCacheAsync(bool includeSeo = false)
    {
        if (outputCache != null)
        {
            try
            {
                await outputCache.EvictByTagAsync("homepage", default);
                if (includeSeo) await outputCache.EvictByTagAsync("seo", default);
            }
            catch
            {
                // In-memory/OutputCache eviction failure should not disrupt business operations
            }
        }
    }

    public async Task InvalidateBrandsCacheAsync()
    {
        await cache.RemoveByTagAsync(TagBrands);
        await cache.RemoveByTagAsync(CollectionService.TagCollections);
        await cache.RemoveByTagAsync(TagSections);
        await EvictCatalogOutputCacheAsync(includeSeo: true);
    }

    public void InvalidateBrandsCache() =>
        _ = InvalidateBrandsCacheAsync();

    public async Task<List<CategoryLinkDto>> CategoriesAsync() =>
        await cache.GetOrCreateAsync(
            CategoriesCacheKey,
            async ct =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                return await db.Categories.AsNoTracking().Where(c => !c.IsDeleted
                    && (c.ParentCategoryId == null || !c.ParentCategory!.IsDeleted))
                    .OrderBy(c => c.Name)
                    .ThenBy(c => c.Id)
                    .Select(c => new CategoryLinkDto(c.Id, c.Name, c.Slug, c.ParentCategoryId) { MetaTitle = c.MetaTitle, MetaDescription = c.MetaDescription, OgImageUrl = c.OgImageUrl, IntroText = c.IntroText, BottomSeoCopy = c.BottomSeoCopy })
                    .ToListAsync(ct);
            },
            options: LongLivedOptions,
            tags: [TagCatalog, TagCategories]);

    public async Task InvalidateCategoriesCacheAsync()
    {
        await cache.RemoveByTagAsync(TagCategories);
        await cache.RemoveByTagAsync(CollectionService.TagCollections);
        await cache.RemoveByTagAsync(TagSections);
        await EvictCatalogOutputCacheAsync(includeSeo: true);
    }

    public void InvalidateCategoriesCache() =>
        _ = InvalidateCategoriesCacheAsync();

    public async Task<List<CategoryDto>> HomeCategoriesAsync() =>
        await cache.GetOrCreateAsync(
            HomeCategoriesCacheKey,
            async ct =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                return await db.CategoryPlacements.AsNoTracking().Where(cp => cp.IsActive
                    && cp.PlacementType == CategoryPlacementType.HomepageFeatured
                    && !cp.Category!.IsDeleted
                    && (cp.Category.ParentCategoryId == null || !cp.Category.ParentCategory!.IsDeleted))
                    .OrderBy(cp => cp.SortOrder)
                    .ThenBy(cp => cp.Id)
                    .Select(cp => new CategoryDto(cp.Category!.Name, cp.Category.Icon, cp.Category.Slug))
                    .ToListAsync(ct);
            },
            options: LongLivedOptions,
            tags: [TagCatalog, TagCategories]);

    public async Task<List<CarouselSlideDto>> SlidesAsync() =>
        await cache.GetOrCreateAsync(
            SlidesCacheKey,
            async ct =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                return await db.CarouselSlides.AsNoTracking().Where(s => s.IsActive)
                    .OrderBy(s => s.SortOrder)
                    .ThenBy(s => s.Id)
                    .Select(s => new CarouselSlideDto(s.Id, s.Eyebrow, s.Title, s.Copy, s.ImageUrl,
                        s.ImageAlt, s.LinkUrl, s.LinkText, s.IsFullWidth, s.Placement))
                    .ToListAsync(ct);
            },
            options: StandardOptions,
            tags: [TagCatalog, TagSlides]);

    public async Task InvalidateSlidesCacheAsync()
    {
        await cache.RemoveByTagAsync(TagSlides);
        await EvictCatalogOutputCacheAsync();
    }

    public void InvalidateSlidesCache() =>
        _ = InvalidateSlidesCacheAsync();

    public async Task<ProductDetailsDto?> DetailsAsync(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return null;
        var normalizedSlug = slug.Trim().ToLowerInvariant();
        var key = ProductDetailsCacheKey(normalizedSlug);

        var details = await cache.GetOrCreateAsync(
            key,
            async ct =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                // Bounded projections for product, active variants and configured product attributes.
                var p = await db.Products.AsNoTracking().Where(x => x.Slug == normalizedSlug && !x.IsDeleted
                    && !x.Category!.IsDeleted
                    && (x.Category.ParentCategoryId == null || !x.Category.ParentCategory!.IsDeleted))
                    .Select(x => new
                    {
                        x.Id,
                        x.Name,
                        x.Slug,
                        x.Description,
                        x.Details,
                        x.MainImageUrl,
                        x.MetaTitle,
                        x.MetaDescription,
                        x.OgImageUrl,
                        x.WarrantyInfo,
                        Rating = db.ProductReviews.Where(r => r.ProductId == x.Id && r.IsApproved).Average(r => (decimal?)r.Rating) ?? 0m,
                        ReviewCount = db.ProductReviews.Count(r => r.ProductId == x.Id && r.IsApproved),
                        BrandName = x.Brand != null ? x.Brand.Name : null,
                        BrandSlug = x.Brand != null ? x.Brand.Slug : null,
                        Category = new CategoryLinkDto(x.CategoryId, x.Category!.Name, x.Category.Slug, x.Category.ParentCategoryId),
                        Parent = x.Category.ParentCategoryId == null ? null : new CategoryLinkDto(x.Category.ParentCategory!.Id,
                            x.Category.ParentCategory.Name, x.Category.ParentCategory.Slug, x.Category.ParentCategory.ParentCategoryId),
                        Images = x.ProductImages.OrderBy(i => i.SortOrder).ThenBy(i => i.Id).Select(i => i.ImageUrl).ToList()
                    })
                    .SingleOrDefaultAsync(ct);
                if (p is null)
                {
                    return null;
                }
                var variants = await db.ProductVariants.AsNoTracking().Where(v => v.ProductId == p.Id && v.IsActive && !v.IsDeleted)
                    .OrderByDescending(v => v.IsDefault)
                    .ThenBy(v => v.Id)
                    .Select(v => new
                    {
                        v.Id,
                        v.SKU,
                        v.Barcode,
                        v.SellingPrice,
                        v.CompareAtPrice,
                        v.ImageUrl,
                        v.IsDefault,
                        Stock = db.InventoryItems.Where(i => i.ProductVariantId == v.Id)
                        .Select(i => i.QuantityOnHand - i.QuantityReserved)
                        .FirstOrDefault(),
                        Options = v.Options.Select(o => new
                        {
                            DefinitionCode = o.ProductAttributeOption!.ProductAttributeDefinition!.AttributeDefinition!.Code,
                            Code = o.ProductAttributeOption.Code
                        })
                        .ToList()
                    })
                    .ToListAsync(ct);
                // Configured product options remain visible even if no active variant currently offers a combination.
                var configured = await db.ProductAttributeDefinitions.AsNoTracking()
                    .Include(a => a.AttributeDefinition).Include(a => a.Options)
                    .Where(a => a.ProductId == p.Id && !a.IsRetired).OrderBy(a => a.SortOrder).ThenBy(a => a.Id).ToListAsync(ct);
                var bindings = configured.Select(a => new ProductAttributeDto(a.AttributeDefinition!.Code, a.AttributeDefinition.Name,
                    a.Options.Where(o => !o.IsRetired).OrderBy(o => o.SortOrder).ThenBy(o => o.Id)
                        .Select(o => new AttributeOptionDto(o.Id, o.Code, o.Value, o.SortOrder,
                            JASIntWeb.Client.Services.ProductEditorRules.Swatch(o.MetadataJson, a.SwatchFieldKey))).ToList(), a.IsRequired)).ToList();
                var breadcrumbs = new List<CategoryLinkDto>();
                if (p.Parent is not null)
                {
                    breadcrumbs.Add(p.Parent);
                }
                breadcrumbs.Add(p.Category);
                var tags = await db.ProductTags.AsNoTracking()
                    .Where(pt => pt.ProductId == p.Id && !pt.Tag.IsDeleted && !pt.Tag.IsHidden)
                    .OrderBy(pt => pt.Tag.SortOrder)
                    .ThenBy(pt => pt.Tag.Name)
                    .Select(pt => new TagDto(pt.Tag.Id, pt.Tag.Name, pt.Tag.Slug, pt.Tag.IsHidden, pt.Tag.BadgeColor, pt.Tag.SortOrder, 0))
                    .ToListAsync(ct);

                var variantImages = variants
                    .Select(v => v.ImageUrl)
                    .Where(u => !string.IsNullOrWhiteSpace(u))
                    .Select(u => u!)
                    .ToList();

                return new ProductDetailsDto(p.Id, p.Name, p.Slug, p.Category.Name, p.Category.Slug, p.Description, p.Details, p.MainImageUrl,
                    [.. p.Images.Prepend(p.MainImageUrl).Concat(variantImages).Distinct()], bindings,
                    [.. variants.Select(v => new ProductVariantDto(v.Id, v.SKU, v.SellingPrice, v.Stock, v.IsDefault,
                            v.Options.ToDictionary(o => o.DefinitionCode, o => o.Code), v.CompareAtPrice, ImageUrl: v.ImageUrl, Barcode: v.Barcode))], breadcrumbs, p.BrandName, p.BrandSlug)
                {
                    MetaTitle = p.MetaTitle,
                    MetaDescription = p.MetaDescription,
                    OgImageUrl = p.OgImageUrl,
                    Rating = p.Rating,
                    ReviewCount = p.ReviewCount,
                    Tags = tags,
                    WarrantyInfo = p.WarrantyInfo
                };
            },
            options: ProductOptions,
            tags: [TagCatalog, TagProducts, $"product:{normalizedSlug}"]);

        if (details is null || campaignPricing is null || details.Variants.Count == 0)
        {
            return details;
        }

        var offers = await campaignPricing.ResolveVariantOffersAsync(
            details.Variants.Select(v => (details.Id, v.Id, v.Price, v.OriginalPrice)).ToList());

        if (offers.Count == 0)
        {
            return details;
        }

        var updatedVariants = details.Variants.Select(v =>
        {
            if (offers.TryGetValue(v.Id, out var offer) && offer.EffectivePrice < v.Price)
            {
                var crossedOut = v.OriginalPrice.HasValue && v.OriginalPrice.Value > v.Price ? v.OriginalPrice.Value : v.Price;
                return v with
                {
                    Price = offer.EffectivePrice,
                    OriginalPrice = crossedOut,
                    CampaignOffer = CampaignPricingService.ReconcileOfferWithCrossedOutPrice(offer, crossedOut)
                };
            }
            return v;
        }).ToList();

        return details with { Variants = updatedVariants };
    }

    public async Task InvalidateProductCacheAsync(string? slug = null)
    {
        campaignPricing?.InvalidateCache();
        if (!string.IsNullOrWhiteSpace(slug))
        {
            var normalized = slug.Trim().ToLowerInvariant();
            await cache.RemoveByTagAsync($"product:{normalized}");
            await cache.RemoveAsync(ProductDetailsCacheKey(normalized));
        }
        else
        {
            await cache.RemoveByTagAsync(TagProducts);
        }
        await cache.RemoveByTagAsync(CollectionService.TagCollections);
        await cache.RemoveByTagAsync(TagSections);
        await EvictCatalogOutputCacheAsync(includeSeo: true);
    }

    public void InvalidateProductCache(string? slug = null) =>
        _ = InvalidateProductCacheAsync(slug);

    internal static IQueryable<Product> VisibleProducts(AppDbContext db) => db.Products.AsNoTracking().Where(p => !p.IsDeleted
        &&
        !p.Category!.IsDeleted
        && (p.Category.ParentCategoryId == null || !p.Category.ParentCategory!.IsDeleted)
        &&
        p.ProductVariants.Any(v => v.IsActive && !v.IsDeleted));

    private async Task<IQueryable<Product>> InCategoryAsync(IQueryable<Product> query, string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return query;
        }
        var categories = await CategoriesAsync();
        var ids = categories.Where(c => c.Slug == slug).Select(c => c.Id).ToHashSet();
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var c in categories)
            {
                if (c.ParentId.HasValue && ids.Contains(c.ParentId.Value) && ids.Add(c.Id))
                {
                    changed = true;
                }
            }
        }
        return query.Where(p => ids.Contains(p.CategoryId));
    }

    public async Task<List<ProductSummaryDto>> RelatedProductsAsync(
        string category, int productId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var products = await InCategoryAsync(VisibleProducts(db), category);
        var latest = products.Where(p => p.Id != productId)
            .OrderByDescending(p => p.CreatedAt)
            .ThenBy(p => p.Id)
            .Take(4);

        // The related-products card only displays an image, name and price.
        // Read both prices and the campaign variant ID from the same live variant row.
        var cards = await (
            from product in latest
            let variantId = product.ProductVariants.Where(v => v.IsActive && !v.IsDeleted)
                .OrderByDescending(v => v.IsDefault).ThenBy(v => v.Id)
                .Select(v => v.Id).First()
            join variant in db.ProductVariants on variantId equals variant.Id
            orderby product.CreatedAt descending, product.Id
            select new ProductSummaryDto(product.Id, product.Name, product.Slug,
                variant.SellingPrice, product.Category!.Name, product.MainImageUrl, variant.Id, 0,
                null, null, variant.CompareAtPrice, 0m, 0, false, false, false))
            .TagWith("Storefront related products")
            .ToListAsync(cancellationToken);

        return campaignPricing is null
            ? cards
            : await campaignPricing.ApplyCampaignPricingAsync(cards, cancellationToken);
    }

    public async Task<ProductInternalLinksDto> GetProductInternalLinksAsync(
        ProductDetailsDto product,
        decimal referencePrice,
        IReadOnlyCollection<int> excludeProductIds,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var excluded = new HashSet<int>(excludeProductIds) { product.Id };

        List<ProductSummaryDto> sameBrand = [];
        if (!string.IsNullOrWhiteSpace(product.BrandSlug))
        {
            var brandQuery = VisibleProducts(db)
                .Where(p => !excluded.Contains(p.Id) && p.Brand != null && p.Brand.Slug == product.BrandSlug)
                .OrderByDescending(p => p.IsFeatured)
                .ThenByDescending(p => p.CreatedAt)
                .ThenBy(p => p.Id)
                .Take(4);

            sameBrand = await ProjectSummaryCardsAsync(db, brandQuery, "Storefront same-brand links", cancellationToken);
            foreach (var item in sameBrand) excluded.Add(item.Id);
        }

        List<ProductSummaryDto> budgetAlternatives = [];
        decimal? budgetMin = null;
        decimal? budgetMax = null;
        if (referencePrice > 0)
        {
            budgetMin = Math.Max(0m, Math.Floor((referencePrice * 0.65m) / 50m) * 50m);
            budgetMax = Math.Ceiling((referencePrice * 1.35m) / 50m) * 50m;
            var minPrice = budgetMin.Value;
            var maxPrice = budgetMax.Value;

            var candidates = await (
                from p in VisibleProducts(db).Where(p => !excluded.Contains(p.Id))
                let variantId = p.ProductVariants.Where(v => v.IsActive && !v.IsDeleted)
                    .OrderByDescending(v => v.IsDefault).ThenBy(v => v.Id)
                    .Select(v => v.Id).First()
                join v in db.ProductVariants on variantId equals v.Id
                where v.SellingPrice >= minPrice && v.SellingPrice <= maxPrice
                orderby Math.Abs(v.SellingPrice - referencePrice), p.CreatedAt descending, p.Id
                select new ProductSummaryDto(p.Id, p.Name, p.Slug,
                    v.SellingPrice, p.Category!.Name, p.MainImageUrl, v.Id, 0,
                    p.Brand != null ? p.Brand.Name : null,
                    p.Brand != null ? p.Brand.Slug : null,
                    v.CompareAtPrice, 0m, 0, false, false, false))
                .Take(4)
                .TagWith("Storefront budget alternative links")
                .ToListAsync(cancellationToken);

            budgetAlternatives = campaignPricing is null
                ? candidates
                : await campaignPricing.ApplyCampaignPricingAsync(candidates, cancellationToken);
        }

        var relevantGuides = await GetRelevantGuidesAsync([product.BrandName, product.Category, product.Name], 3, cancellationToken);

        return new ProductInternalLinksDto(sameBrand, budgetAlternatives, relevantGuides, budgetMin, budgetMax);
    }

    public async Task<List<GuideLinkDto>> GetRelevantGuidesAsync(
        IEnumerable<string?> contextTerms,
        int take = 3,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var publishedGuides = await db.Guides.AsNoTracking()
            .Where(g => g.IsPublished && !g.IsDeleted)
            .OrderByDescending(g => g.PublishedAt)
            .Select(g => new GuideLinkDto(g.Id, g.Title, g.Slug, g.Summary, g.FeaturedImageUrl, g.PublishedAt))
            .Take(24)
            .ToListAsync(cancellationToken);

        var tokens = BuildMatchTokens(contextTerms.ToArray());
        return publishedGuides
            .Select(g => new
            {
                Guide = g,
                Score = ScoreGuideMatch(g, tokens)
            })
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Guide.PublishedAt)
            .Take(Math.Clamp(take, 1, 12))
            .Select(x => x.Guide)
            .ToList();
    }

    public async Task<List<ProductSummaryDto>> GetGuideRelatedProductsAsync(
        string title,
        string slug,
        string summary,
        int take = 4,
        CancellationToken cancellationToken = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var cards = await (
            from product in VisibleProducts(db)
            let variantId = product.ProductVariants.Where(v => v.IsActive && !v.IsDeleted)
                .OrderByDescending(v => v.IsDefault).ThenBy(v => v.Id)
                .Select(v => v.Id).First()
            join variant in db.ProductVariants on variantId equals variant.Id
            select new
            {
                Card = new ProductSummaryDto(product.Id, product.Name, product.Slug,
                    variant.SellingPrice, product.Category!.Name, product.MainImageUrl, variant.Id, 0,
                    product.Brand != null ? product.Brand.Name : null,
                    product.Brand != null ? product.Brand.Slug : null,
                    variant.CompareAtPrice, 0m, 0, false, product.IsFeatured, false),
                product.CreatedAt
            })
            .TagWith("Storefront guide related products")
            .ToListAsync(cancellationToken);

        var tokens = BuildMatchTokens(title, slug, summary);
        var ranked = cards
            .Select(x => new
            {
                x.Card,
                x.CreatedAt,
                Score = ScoreProductMatch(x.Card, tokens)
            })
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Card.IsFeatured)
            .ThenByDescending(x => x.CreatedAt)
            .ThenBy(x => x.Card.Id)
            .Take(Math.Clamp(take, 1, 12))
            .Select(x => x.Card)
            .ToList();

        return campaignPricing is null
            ? ranked
            : await campaignPricing.ApplyCampaignPricingAsync(ranked, cancellationToken);
    }

    private static int ScoreProductMatch(ProductSummaryDto product, HashSet<string> tokens)
    {
        if (tokens.Count == 0) return 0;
        var haystack = $"{product.Name} {product.Slug} {product.Category} {product.BrandName}";
        var score = 0;
        foreach (var token in tokens)
        {
            if (haystack.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                score++;
            }
        }
        return score;
    }

    private async Task<List<ProductSummaryDto>> ProjectSummaryCardsAsync(
        AppDbContext db,
        IQueryable<Product> query,
        string tag,
        CancellationToken cancellationToken)
    {
        var cards = await (
            from product in query
            let variantId = product.ProductVariants.Where(v => v.IsActive && !v.IsDeleted)
                .OrderByDescending(v => v.IsDefault).ThenBy(v => v.Id)
                .Select(v => v.Id).First()
            join variant in db.ProductVariants on variantId equals variant.Id
            select new ProductSummaryDto(product.Id, product.Name, product.Slug,
                variant.SellingPrice, product.Category!.Name, product.MainImageUrl, variant.Id, 0,
                product.Brand != null ? product.Brand.Name : null,
                product.Brand != null ? product.Brand.Slug : null,
                variant.CompareAtPrice, 0m, 0, false, false, false))
            .TagWith(tag)
            .ToListAsync(cancellationToken);

        return campaignPricing is null
            ? cards
            : await campaignPricing.ApplyCampaignPricingAsync(cards, cancellationToken);
    }

    private static readonly HashSet<string> GuideStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "pro", "plus", "mini", "max", "new", "gen", "edition", "black", "white", "blue"
    };

    private static HashSet<string> BuildMatchTokens(params string?[] inputs)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputs)
        {
            if (string.IsNullOrWhiteSpace(input)) continue;
            foreach (var part in input.Split([' ', '-', '/', '(', ')', '&', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Length >= 3 && !GuideStopWords.Contains(part))
                {
                    tokens.Add(part);
                }
            }
        }
        return tokens;
    }

    private static int ScoreGuideMatch(GuideLinkDto guide, HashSet<string> tokens)
    {
        if (tokens.Count == 0) return 0;
        var haystack = $"{guide.Title} {guide.Slug} {guide.Summary}";
        var score = 0;
        foreach (var token in tokens)
        {
            if (haystack.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                score++;
            }
        }
        return score;
    }

    // Homepage sections don't need COUNT queries. Prices and stock remain live, never cached.
    public async Task<List<ProductSummaryDto>> LatestAsync(string? category, int take = 4, int? excludeProductId = null, bool applyCampaignPricing = true)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var q = await InCategoryAsync(VisibleProducts(db), category);
        if (excludeProductId.HasValue) q = q.Where(p => p.Id != excludeProductId.Value);
        var latestItems = await q.OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id).Take(Math.Clamp(take, 1, 24))
            .Select(p => new ProductSummaryDto(p.Id, p.Name, p.Slug,
                p.ProductVariants.Where(v => v.IsActive && !v.IsDeleted).OrderByDescending(v => v.IsDefault)
                .ThenBy(v => v.Id)
                .Select(v => v.SellingPrice)
                .First(), p.Category!.Name, p.MainImageUrl,
                p.ProductVariants.Where(v => v.IsDefault && v.IsActive && !v.IsDeleted)
                .Select(v => (int?)v.Id)
                .FirstOrDefault(),
                db.InventoryItems.Where(i => i.ProductVariant!.ProductId == p.Id && i.ProductVariant.IsDefault
                    &&
                    i.ProductVariant.IsActive
                    && !i.ProductVariant.IsDeleted)
                .Select(i => i.QuantityOnHand - i.QuantityReserved)
                .FirstOrDefault(),
                p.Brand != null ? p.Brand.Name : null,
                p.Brand != null ? p.Brand.Slug : null,
                p.ProductVariants.Where(v => v.IsActive && !v.IsDeleted).OrderByDescending(v => v.IsDefault).ThenBy(v => v.Id).Select(v => v.CompareAtPrice).FirstOrDefault(),
                db.ProductReviews.Where(r => r.ProductId == p.Id && r.IsApproved).Average(r => (decimal?)r.Rating) ?? 0m,
                db.ProductReviews.Count(r => r.ProductId == p.Id && r.IsApproved),
                p.IsNewArrival,
                p.IsFeatured, p.Attributes.Any())
            {
                TopTag = p.ProductTags
                    .Where(pt => !pt.Tag.IsDeleted && !pt.Tag.IsHidden)
                    .OrderBy(pt => pt.Tag.SortOrder)
                    .Select(pt => new TagDto(pt.Tag.Id, pt.Tag.Name, pt.Tag.Slug, pt.Tag.IsHidden, pt.Tag.BadgeColor, pt.Tag.SortOrder, 0))
                    .FirstOrDefault()
            })
            .ToListAsync();

        return applyCampaignPricing && campaignPricing is not null
            ? await campaignPricing.ApplyCampaignPricingAsync(latestItems)
            : latestItems;
    }

    public async Task<List<HomepageSectionDto>> GetHomepageSectionsAsync()
    {
        var sections = await cache.GetOrCreateAsync(
            HomepageSectionsCacheKey,
            async ct =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var sections = await db.HomepageSections.AsNoTracking()
                    .Where(s => s.IsActive)
                    .OrderBy(s => s.SortOrder)
                    .ToListAsync(ct);

                var result = new List<HomepageSectionDto>();
                foreach (var s in sections)
                {
                    List<ProductSummaryDto> products;
                    string viewAllHref = s.ViewAllHref;

                    if (s.CollectionId.HasValue && collectionService != null)
                    {
                        products = await collectionService.GetCollectionProductsAsync(s.CollectionId.Value, s.ItemLimit, ct, applyCampaignPricing: false);
                        if (string.IsNullOrWhiteSpace(viewAllHref) || viewAllHref == "/products")
                        {
                            var colPageSlug = await collectionService.GetPublishedPageSlugForCollectionAsync(s.CollectionId.Value, ct);
                            viewAllHref = !string.IsNullOrWhiteSpace(colPageSlug) ? $"/collections/{colPageSlug}" : "/products";
                        }
                    }
                    else
                    {
                        products = await LatestAsync(s.CategorySlug, s.ItemLimit, applyCampaignPricing: false);
                    }

                    if (products.Count > 0)
                    {
                        result.Add(new HomepageSectionDto(
                            s.Id,
                            s.Title,
                            s.Eyebrow,
                            s.CategorySlug,
                            viewAllHref,
                            s.SortOrder,
                            s.IsActive,
                            s.ItemLimit,
                            products,
                            s.CollectionId
                        ));
                    }
                }
                return result;
            },
            options: StandardOptions,
            tags: [TagCatalog, TagSections, CollectionService.TagCollections]);

        if (campaignPricing is null || sections.Count == 0)
        {
            return sections;
        }

        var enriched = new List<HomepageSectionDto>(sections.Count);
        foreach (var sec in sections)
        {
            var pricedProducts = await campaignPricing.ApplyCampaignPricingAsync(sec.Products);
            enriched.Add(sec with { Products = pricedProducts });
        }
        return enriched;
    }

    public async Task InvalidateHomepageSectionsCacheAsync()
    {
        await cache.RemoveByTagAsync(CollectionService.TagCollections);
        await cache.RemoveByTagAsync(TagSections);
        await EvictCatalogOutputCacheAsync();
    }

    public void InvalidateHomepageSectionsCache() =>
        _ = InvalidateHomepageSectionsCacheAsync();

    public async Task InvalidateAllAsync()
    {
        campaignPricing?.InvalidateCache();
        await cache.RemoveByTagAsync(TagCatalog);
        await EvictCatalogOutputCacheAsync();
    }

    public void InvalidateAll() =>
        _ = InvalidateAllAsync();

    public async Task<TagDto?> GetTagBySlugAsync(string slug, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(slug)) return null;
        var normalized = slug.Trim().ToLowerInvariant();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Tags.AsNoTracking()
            .Where(t => t.Slug == normalized && !t.IsDeleted && !t.IsHidden)
            .Select(t => new TagDto(t.Id, t.Name, t.Slug, t.IsHidden, t.BadgeColor, t.SortOrder, 0))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<(List<ProductSummaryDto> Items, int Total)> SearchAsync(string? category, string? term,
        string? sort, decimal? min, decimal? max, int page, int pageSize = 18, string? brand = null, string? tag = null)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        pageSize = Math.Clamp(pageSize, 1, 48);
        var q = await InCategoryAsync(VisibleProducts(db), category);
        if (!string.IsNullOrWhiteSpace(brand))
        {
            q = q.Where(p => p.Brand != null && p.Brand.Slug == brand);
        }
        if (!string.IsNullOrWhiteSpace(tag))
        {
            q = q.Where(p => p.ProductTags.Any(pt => pt.Tag.Slug == tag && !pt.Tag.IsDeleted && !pt.Tag.IsHidden));
        }
        term = term?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            term = term[..Math.Min(term.Length, 120)];
            var pattern = "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            q = q.Where(p => EF.Property<NpgsqlTsVector>(p, "SearchVector")
                .Matches(EF.Functions.WebSearchToTsQuery("simple", term))
                ||
                EF.Functions.ILike(p.Name, pattern, "\\")
                ||
                (term.Length >= 3 && EF.Functions.TrigramsAreWordSimilar(term, p.Name)));
        }
        var priced = q.Select(p => new
        {
            Product = p,
            Price = p.ProductVariants.Where(v => v.IsActive && !v.IsDeleted)
                .OrderByDescending(v => v.IsDefault)
                .ThenBy(v => v.Id)
                .Select(v => v.SellingPrice)
                .First()
        });
        if (min.HasValue)
        {
            priced = priced.Where(p => p.Price >= min.Value);
        }
        if (max.HasValue)
        {
            priced = priced.Where(p => p.Price <= max.Value);
        }
        var count = min.HasValue || max.HasValue ? await priced.CountAsync() : await q.CountAsync();
        priced = sort switch
        {
            "price-low" => priced.OrderBy(p => p.Price).ThenBy(p => p.Product.Id),
            "price-high" => priced.OrderByDescending(p => p.Price).ThenBy(p => p.Product.Id),
            "name" => priced.OrderBy(p => p.Product.Name).ThenBy(p => p.Product.Id),
            "newest" => priced.OrderByDescending(p => p.Product.CreatedAt).ThenBy(p => p.Product.Id),
            _ when !string.IsNullOrEmpty(term) => priced.OrderByDescending(p => EF.Property<NpgsqlTsVector>(p.Product, "SearchVector")
                .Rank(EF.Functions.WebSearchToTsQuery("simple", term)))
                .ThenByDescending(p => EF.Functions.TrigramsWordSimilarity(term, p.Product.Name))
                .ThenBy(p => p.Product.Id),
            _ => priced.OrderByDescending(p => p.Product.CreatedAt).ThenBy(p => p.Product.Id)
        };
        var searchItems = await priced.Skip((Math.Clamp(page, 1, 10000) - 1) * pageSize).Take(pageSize)
            .Select(p => new ProductSummaryDto(p.Product.Id, p.Product.Name, p.Product.Slug, p.Price,
                    p.Product.Category!.Name, p.Product.MainImageUrl,
                    p.Product.ProductVariants.Where(v => v.IsDefault && v.IsActive && !v.IsDeleted)
                    .Select(v => (int?)v.Id)
                    .FirstOrDefault(),
                    db.InventoryItems.Where(i => i.ProductVariant!.ProductId == p.Product.Id && i.ProductVariant.IsDefault
                        &&
                        i.ProductVariant.IsActive
                        && !i.ProductVariant.IsDeleted)
                    .Select(i => i.QuantityOnHand - i.QuantityReserved)
                    .FirstOrDefault(),
                    p.Product.Brand != null ? p.Product.Brand.Name : null,
                    p.Product.Brand != null ? p.Product.Brand.Slug : null,
                    p.Product.ProductVariants.Where(v => v.IsActive && !v.IsDeleted).OrderByDescending(v => v.IsDefault).ThenBy(v => v.Id).Select(v => v.CompareAtPrice).FirstOrDefault(),
                    db.ProductReviews.Where(r => r.ProductId == p.Product.Id && r.IsApproved).Average(r => (decimal?)r.Rating) ?? 0m,
                    db.ProductReviews.Count(r => r.ProductId == p.Product.Id && r.IsApproved),
                    p.Product.IsNewArrival,
                    p.Product.IsFeatured, p.Product.Attributes.Any())
            {
                TopTag = p.Product.ProductTags
                    .Where(pt => !pt.Tag.IsDeleted && !pt.Tag.IsHidden)
                    .OrderBy(pt => pt.Tag.SortOrder)
                    .Select(pt => new TagDto(pt.Tag.Id, pt.Tag.Name, pt.Tag.Slug, pt.Tag.IsHidden, pt.Tag.BadgeColor, pt.Tag.SortOrder, 0))
                    .FirstOrDefault()
            })
            .ToListAsync();

        if (campaignPricing is not null && searchItems.Count > 0)
        {
            searchItems = await campaignPricing.ApplyCampaignPricingAsync(searchItems);
        }

        return (searchItems, count);
    }
}
