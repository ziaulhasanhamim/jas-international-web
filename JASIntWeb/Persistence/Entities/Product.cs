namespace JASIntWeb.Persistence.Entities;

public sealed class Product : SoftDeletableEntity
{
    public required string Name { get; set; }
    public required string Slug { get; set; }
    public required string Details { get; set; }
    public string? Description { get; set; }
    public required string MainImageUrl { get; set; }
    public required int CategoryId { get; set; }
    public Category? Category { get; set; }
    public int? BrandId { get; set; }
    public Brand? Brand { get; set; }
    public bool IsFeatured { get; set; }
    public bool IsNewArrival { get; set; } = true;
    public bool RequireAdvanceForCOD { get; set; }
    public decimal? CodAdvanceAmount { get; set; }
    public long CatalogRevision { get; set; }
    // Legacy column retained only for historical seed/migration fixtures; runtime pricing reads ProductVariant.
    public decimal? CompareAtPrice { get; set; }
    public decimal Rating { get; set; } = 0m;
    public int ReviewCount { get; set; } = 0;
    public string? MetaTitle { get; set; }
    public string? MetaDescription { get; set; }
    public string? OgImageUrl { get; set; }
    public string? Synonyms { get; set; }
    public string? BanglaName { get; set; }
    public string? BanglaDescription { get; set; }
    public string? WarrantyInfo { get; set; } = "1 Year Official Brand Warranty";
    public ICollection<ProductAttributeDefinition> Attributes { get; set; } = [];
    public ICollection<ProductImage> ProductImages { get; init; } = [];
    public ICollection<ProductVariant> ProductVariants { get; init; } = [];
    public ICollection<ProductReview> Reviews { get; set; } = [];
    public ICollection<ProductTag> ProductTags { get; set; } = [];
}

public sealed class ProductImage
{
    public int Id { get; init; }
    public required string ImageUrl { get; set; }
    public string? ImageAltText { get; set; }
    public required int ProductId { get; init; }
    public int SortOrder { get; set; }
    public Product? Product { get; init; }
}
