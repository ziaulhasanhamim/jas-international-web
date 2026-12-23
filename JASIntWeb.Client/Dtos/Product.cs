namespace JASIntWeb.Client.Dtos;

public sealed record ActiveCampaignDiscountDto(
    int CampaignId,
    string CampaignName,
    string CampaignSlug,
    string BadgeLabel,
    string ThemeColor,
    decimal EffectivePrice,
    decimal RegularPrice,
    decimal SavingsAmount,
    int DiscountPercent,
    DateTimeOffset? EndsAt,
    bool IsUpcoming = false,
    DateTimeOffset? StartsAt = null);

public sealed record ProductSummaryDto(int Id, string Name, string Slug, decimal Price, string Category, string Image,
    int? DefaultVariantId, int DefaultVariantStock, string? BrandName = null, string? BrandSlug = null,
    decimal? OriginalPrice = null, decimal Rating = 0m, int ReviewCount = 0, bool IsNewArrival = false, bool IsFeatured = false, bool RequiresVariantSelection = false)
{
    public TagDto? TopTag { get; init; }
    public ActiveCampaignDiscountDto? CampaignOffer { get; init; }
}

public sealed record HomepageSectionDto(
    int Id,
    string Title,
    string? Eyebrow,
    string? CategorySlug,
    string ViewAllHref,
    int SortOrder,
    bool IsActive,
    int ItemLimit,
    List<ProductSummaryDto> Products,
    int? CollectionId = null);

public sealed record ProductDetailsDto(int Id, string Name, string Slug, string Category, string CategorySlug,
    string? Description, string Details, string MainImage, List<string> Images,
    List<ProductAttributeDto> Attributes, List<ProductVariantDto> Variants, List<CategoryLinkDto> Breadcrumbs,
    string? BrandName = null, string? BrandSlug = null)
{
    public string? MetaTitle { get; init; }
    public string? MetaDescription { get; init; }
    public string? OgImageUrl { get; init; }
    public decimal Rating { get; init; } = 0m;
    public int ReviewCount { get; init; } = 0;
    public List<TagDto> Tags { get; init; } = [];
    public string? WarrantyInfo { get; init; }
}

public sealed record BrandLinkDto(int Id, string Name, string Slug, string? LogoUrl = null, bool IsFeatured = false, int SortOrder = 0);

public sealed record ProductAttributeDto(string Code, string Name, List<AttributeOptionDto> Values, bool IsRequired = true);

public sealed record AttributeOptionDto(int Id, string Code, string Value, int SortOrder, string? SwatchHex = null);

public sealed record ProductVariantDto(int Id, string Sku, decimal Price, int Stock, bool IsDefault,
    Dictionary<string, string> Options, decimal? OriginalPrice = null, ActiveCampaignDiscountDto? CampaignOffer = null, string? ImageUrl = null, string? Barcode = null);

public sealed record GuideLinkDto(int Id, string Title, string Slug, string Summary, string? FeaturedImageUrl, DateTimeOffset PublishedAt);

public sealed record ProductInternalLinksDto(
    List<ProductSummaryDto> SameBrandProducts,
    List<ProductSummaryDto> BudgetAlternatives,
    List<GuideLinkDto> RelevantGuides,
    decimal? BudgetMin,
    decimal? BudgetMax);

public sealed record CategoryLinkDto(int Id, string Name, string Slug, int? ParentId)
{
    public string? IntroText { get; init; }
    public string? BottomSeoCopy { get; init; }
    public string? MetaTitle { get; init; }
    public string? MetaDescription { get; init; }
    public string? OgImageUrl { get; init; }
}

public enum HeroBannerPlacement { Carousel, RightTop, RightBottom }

public sealed record CarouselSlideDto(int Id, string? Eyebrow, string? Title, string? Copy,
    string Image, string ImageAlt, string? LinkUrl, string? LinkText, bool IsFullWidth = false, HeroBannerPlacement Placement = HeroBannerPlacement.Carousel)
{
    public bool HasText => !string.IsNullOrWhiteSpace(Eyebrow + Title + Copy);
}

public sealed record DeviceOrdersQuery(List<Guid> Tokens);

public sealed record DeviceOrderDto(
    int Id,
    Guid PublicToken,
    DateTimeOffset CreatedAt,
    string Status,
    decimal Total,
    int ItemCount,
    List<string> ItemNames,
    string CustomerName,
    bool IsVerified = false,
    string? PaymentLabel = null);
