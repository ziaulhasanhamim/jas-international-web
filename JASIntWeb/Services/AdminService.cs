using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using JASIntWeb.Services.Meta;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Hybrid;
namespace JASIntWeb.Services;
// Called through AdminSession, which authorizes every operation in a fresh service scope.

public sealed partial class AdminService(AppDbContext db, UserManager<User> users, HybridCache cache, AccountMailService mailService, IMetaConversionsApiService? metaApi = null, CatalogService? catalog = null, CampaignPricingService? campaignPricing = null, AdminNotificationService? notifications = null, SteadfastCourierService? steadfast = null, IConfiguration? configuration = null)
{
    private static readonly IConfiguration EmptyConfiguration = new ConfigurationBuilder().Build();
    private static void Validate(object input)
    {
        var errors = new List<ValidationResult>();
        if (!Validator.TryValidateObject(input, new ValidationContext(input), errors, true))
        {
            throw new InvalidOperationException(string.Join(" ", errors.Select(e => e.ErrorMessage)));
        }
    }

    private static string Code(string value)
    {
        value = value.Trim().ToLowerInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(value, "^[a-z0-9]+(?:-[a-z0-9]+)*$"))
        {
            throw new InvalidOperationException("Codes and slugs use lowercase letters, digits and hyphens.");
        }
        return value;
    }

    private static string Url(string? value, bool optional = false)
    {
        value = value?.Trim() ?? "";
        if (optional && value.Length == 0)
        {
            return value;
        }
        if (value.StartsWith('/') && !value.StartsWith("//") && !value.Contains('\\'))
        {
            return value;
        }
        if (Uri.TryCreate(value, UriKind.Absolute, out var u) && u.Scheme == "https")
        {
            return value;
        }
        throw new InvalidOperationException("Use a site-relative path or HTTPS URL.");
    }

    private static void Price(decimal value)
    {
        if (value < 0 || value > 10000000 || decimal.Round(value, 2) != value)
        {
            throw new InvalidOperationException("Prices must be non-negative with at most two decimal places.");
        }
    }

    private Task LockProductAsync(int id) => db.Database.ExecuteSqlAsync($"SELECT \"Id\" FROM \"Products\" WHERE \"Id\" = {id} FOR UPDATE");

    public async Task<int> SaveProductAsync(ProductEditForm input, bool unifiedEditor = false)
    {
        if (!unifiedEditor) Validate(input);
        await using var transaction = unifiedEditor ? null : await db.Database.BeginTransactionAsync();
        if (input.Id != 0) await LockProductAsync(input.Id);
        var p = input.Id == 0 ? new Product
        {
            Name = "",
            Slug = "",
            Details = "",
            MainImageUrl = "",
            CategoryId = 0
        }
        : (await db.Products.Include(p => p.ProductImages)
            .SingleOrDefaultAsync(p => p.Id == input.Id)) ?? throw new InvalidOperationException("Product not found. Return to the product list.");
        if (input.Id != 0 && p.CatalogRevision != input.CatalogRevision) throw new InvalidOperationException("Product changed in another session. Reload before saving your draft.");
        p.Name = input.Name.Trim();

        // Auto-generate or normalize product slug
        var baseSlug = string.IsNullOrWhiteSpace(input.Slug)
            ? SlugAndSkuGenerator.GenerateSlug(p.Name)
            : SlugAndSkuGenerator.GenerateSlug(input.Slug);
        var productSlug = baseSlug;
        var slugCounter = 2;
        while (await db.Products.AnyAsync(x => x.Slug == productSlug && x.Id != p.Id))
        {
            productSlug = $"{baseSlug}-{slugCounter++}";
        }
        if (input.Id != 0 && !string.IsNullOrEmpty(p.Slug) && !p.Slug.Equals(productSlug, StringComparison.OrdinalIgnoreCase))
        {
            var oldPath = $"/product/{p.Slug}";
            var newPath = $"/product/{productSlug}";
            if (!await db.UrlRedirects.AnyAsync(r => r.OldPath == oldPath))
            {
                db.UrlRedirects.Add(new UrlRedirect
                {
                    OldPath = oldPath,
                    NewPath = newPath,
                    StatusCode = 301,
                    CreatedAt = DateTimeOffset.UtcNow
                });
            }
        }
        p.Slug = productSlug;
        p.MetaTitle = input.MetaTitle?.Trim();
        p.MetaDescription = input.MetaDescription?.Trim();
        p.OgImageUrl = string.IsNullOrWhiteSpace(input.OgImageUrl) ? null : Url(input.OgImageUrl);
        p.Synonyms = input.Synonyms?.Trim();
        p.BanglaName = input.BanglaName?.Trim();
        p.BanglaDescription = input.BanglaDescription?.Trim();
        p.WarrantyInfo = input.WarrantyInfo?.Trim() ?? "1 Year Official Brand Warranty";

        p.Description = input.Description?.Trim();
        p.Details = input.Details.Trim();
        p.MainImageUrl = unifiedEditor && input.Hidden && string.IsNullOrWhiteSpace(input.Image) ? "" : Url(input.Image);
        p.CategoryId = input.CategoryId;
        if (input.BrandId.HasValue && input.BrandId.Value > 0)
        {
            if (!await db.Brands.AnyAsync(b => b.Id == input.BrandId.Value && !b.IsDeleted))
            {
                throw new InvalidOperationException("Select a valid brand.");
            }
            p.BrandId = input.BrandId.Value;
        }
        else
        {
            p.BrandId = null;
        }
        if (!unifiedEditor && input.Id != 0 && !input.Hidden && !await db.ProductVariants.AnyAsync(v => v.ProductId == p.Id && v.IsDefault && v.IsActive && !v.IsDeleted && v.SellingPrice > 0))
            throw new InvalidOperationException("Configure an active default variant with a positive price before publishing.");
        p.IsDeleted = unifiedEditor ? input.Hidden : input.Id == 0 || input.Hidden;
        p.CatalogRevision++;

        p.IsFeatured = input.IsFeatured;
        p.IsNewArrival = input.IsNewArrival;
        if (input.CodAdvanceAmount is < 0 or > 1000000m
            || (input.CodAdvanceAmount is { } advance && decimal.Round(advance, 2) != advance))
            throw new InvalidOperationException("Use a product advance from ৳0 to ৳1,000,000 with up to two decimal places.");
        p.RequireAdvanceForCOD = input.RequireAdvanceForCOD ?? p.RequireAdvanceForCOD;
        if (input.RequireAdvanceForCOD.HasValue || input.CodAdvanceAmount.HasValue)
            p.CodAdvanceAmount = input.CodAdvanceAmount;

        p.UpdatedAt = DateTimeOffset.UtcNow;
        if (!await db.Categories.AnyAsync(c => c.Id == p.CategoryId && !c.IsDeleted && (c.ParentCategory == null || !c.ParentCategory.IsDeleted)))
        {
            throw new InvalidOperationException("Select a visible category.");
        }
        var images = (input.Images ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct()
            .ToArray();
        if (images.Length > 20)
        {
            throw new InvalidOperationException("Use at most 20 gallery images.");
        }
        foreach (var image in images)
        {
            Url(image);
        }
        if (input.Id == 0)
        {
            db.Products.Add(p);
        }
        db.ProductImages.RemoveRange(p.ProductImages);
        p.ProductImages.Clear();
        for (var i = 0; i < images.Length; i++)
        {
            p.ProductImages.Add(new ProductImage
            {
                ProductId = p.Id,
                ImageUrl = images[i],
                SortOrder = i
            });
        }
        await db.SaveChangesAsync();

        if (input.Id == 0 && !unifiedEditor)
        {
            db.ProductVariants.Add(new ProductVariant { ProductId = p.Id, SKU = $"JAS-{p.Id}-BASE", IsDefault = true, IsActive = false });
            await db.SaveChangesAsync();
        }

        if (transaction is not null) await transaction.CommitAsync();
        notifications?.NotifyChanged();
        if (!unifiedEditor)
        {
            await cache.RemoveByTagAsync(CatalogService.TagProducts);
            await cache.RemoveByTagAsync(CatalogService.TagSections);
        }
        return p.Id;
    }

    public async Task<int> SaveVariantAsync(VariantEditForm input)
    {
        Validate(input);
        Price(input.SellingPrice);
        Price(input.CostPrice);
        await using var tx = await db.Database.BeginTransactionAsync();
        await LockProductAsync(input.ProductId);
        if (!await db.Products.AnyAsync(p => p.Id == input.ProductId))
        {
            throw new InvalidOperationException("Product not found.");
        }
        if (input.Id != 0)
        {
            await db.Database.ExecuteSqlAsync($"SELECT \"Id\" FROM \"InventoryItems\" WHERE \"ProductVariantId\" = {input.Id} FOR UPDATE");
        }
        var definitions = await db.ProductAttributeDefinitions.Where(a => a.ProductId == input.ProductId).ToListAsync();
        if (input.Choices.Count != definitions.Count
            || input.Choices.Select(c => c.ProductAttributeDefinitionId)
            .Distinct()
            .Count() != definitions.Count
            ||
            input.Choices.Any(c => !definitions.Any(a => a.Id == c.ProductAttributeDefinitionId)))
        {
            throw new InvalidOperationException("Product options changed. Reload this page before saving.");
        }
        var ids = input.Choices.Where(c => c.ProductAttributeOptionId > 0).Select(c => c.ProductAttributeOptionId).ToList();
        var options = await db.ProductAttributeOptions.Where(o => o.ProductId == input.ProductId && ids.Contains(o.Id))
            .ToListAsync();
        if (options.Count != ids.Count || definitions.Any(a => a.IsRequired && !options.Any(o => o.ProductAttributeDefinitionId == a.Id))
            ||
            input.Choices.Any(c => c.ProductAttributeOptionId != 0
                && !options.Any(o => o.Id == c.ProductAttributeOptionId
                    && o.ProductAttributeDefinitionId == c.ProductAttributeDefinitionId)))
        {
            throw new InvalidOperationException("Choose one allowed value for every required attribute.");
        }
        var signature = string.Join("-", ids.Order());
        if (await db.ProductVariants.AnyAsync(v => v.ProductId == input.ProductId
                && v.Id != input.Id
                && !v.IsDeleted
                && v.OptionSignature == signature))
        {
            throw new InvalidOperationException("That combination already exists. Edit its variant instead.");
        }
        var v = input.Id == 0 ? new ProductVariant
        {
            ProductId = input.ProductId,
            SKU = "",
            IsDefault = false
        }
        : (await db.ProductVariants.Include(v => v.Options)
            .SingleOrDefaultAsync(v => v.Id == input.Id
                && v.ProductId == input.ProductId)) ?? throw new InvalidOperationException("Variant not found. Return to the variant list.");
        v.SKU = input.Sku.Trim();
        v.SellingPrice = input.SellingPrice;
        v.CostPrice = input.CostPrice;
        if (input.ImageUrl is not null)
        {
            v.ImageUrl = string.IsNullOrWhiteSpace(input.ImageUrl) ? null : Url(input.ImageUrl);
        }
        v.IsActive = input.Active;
        v.IsDefault = input.Default;
        v.OptionSignature = signature;
        v.UpdatedAt = DateTimeOffset.UtcNow;
        if (await db.ProductVariants.AnyAsync(x => x.SKU == v.SKU && x.Id != v.Id))
        {
            throw new InvalidOperationException("This SKU is already in use.");
        }
        if (v.IsDefault)
        {
            if (!v.IsActive)
            {
                throw new InvalidOperationException("The default variant must be active.");
            }
            await db.ProductVariants.Where(x => x.ProductId == input.ProductId
                && x.Id != v.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDefault, false));
        }
        else if (!await db.ProductVariants.AnyAsync(x => x.ProductId == input.ProductId && x.Id != v.Id && x.IsDefault && x.IsActive && !x.IsDeleted))
        {
            throw new InvalidOperationException("Select an active default variant. The first variant must be the default.");
        }
        db.ProductVariantOptions.RemoveRange(v.Options);
        v.Options.Clear();
        if (v.Id != 0)
        {
            await db.SaveChangesAsync();
        }
        foreach (var o in options)
        {
            v.Options.Add(new()
            {
                ProductId = input.ProductId,
                ProductAttributeDefinitionId = o.ProductAttributeDefinitionId,
                ProductAttributeOptionId = o.Id
            });
        }
        if (v.Id == 0)
        {
            db.ProductVariants.Add(v);
        }
        await db.SaveChangesAsync();
        await SetStockCoreAsync(v.Id, input.Stock, "Variant editor stock count");
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        notifications?.NotifyChanged();
        if (catalog != null) await catalog.InvalidateProductCacheAsync();
        await cache.RemoveByTagAsync(CatalogService.TagProducts);
        await cache.RemoveByTagAsync(CatalogService.TagSections);
        return v.Id;
    }

    private async Task SetStockCoreAsync(int variantId, int quantity, string reason)
    {
        await db.Database.ExecuteSqlAsync($"SELECT \"Id\" FROM \"InventoryItems\" WHERE \"ProductVariantId\" = {variantId} FOR UPDATE");
        var inventory = await db.InventoryItems.SingleOrDefaultAsync(i => i.ProductVariantId == variantId);
        if (inventory is null)
        {
            inventory = new()
            {
                ProductVariantId = variantId
            };
            db.InventoryItems.Add(inventory);
        }
        if (quantity < inventory.QuantityReserved)
        {
            throw new InvalidOperationException($"Stock cannot be below {inventory.QuantityReserved} units already reserved for orders.");
        }
        var delta = quantity - inventory.QuantityOnHand;
        inventory.QuantityOnHand = quantity;
        if (delta != 0)
        {
            db.InventoryTransactions.Add(new()
            {
                ProductVariantId = variantId,
                QuantityChange = delta,
                Type = InventoryTransactionType.Adjustment,
                ReferenceType = "AdminStock",
                Note = reason
            });
        }
    }

    public async Task SaveStockAsync(StockEditForm input)
    {
        Validate(input);
        await using var tx = await db.Database.BeginTransactionAsync();
        if (!await db.ProductVariants.AnyAsync(v => v.Id == input.VariantId))
        {
            throw new InvalidOperationException("Variant not found.");
        }
        await SetStockCoreAsync(input.VariantId, input.Quantity, input.Reason.Trim());
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        notifications?.NotifyChanged();
        if (catalog != null) await catalog.InvalidateProductCacheAsync();
        await cache.RemoveByTagAsync(CatalogService.TagProducts);
    }

    public async Task SaveProductAttributesAsync(ProductAttributesForm input)
    {
        if (input.Attributes.Count > 500
            || input.Attributes.Select(a => a.AttributeDefinitionId)
            .Distinct()
            .Count() != input.Attributes.Count)
        {
            throw new InvalidOperationException("Invalid product attribute selection.");
        }
        await using var tx = await db.Database.BeginTransactionAsync();
        await LockProductAsync(input.ProductId);
        if (!await db.Products.AnyAsync(p => p.Id == input.ProductId))
        {
            throw new InvalidOperationException("Product not found.");
        }
        var definitions = await db.AttributeDefinitions.AsNoTracking().Select(a => a.Id).ToListAsync();
        var globalOptions = await db.AttributeOptions.AsNoTracking().ToDictionaryAsync(o => o.Id);
        var current = await db.ProductAttributeDefinitions.Include(a => a.Options)
            .Where(a => a.ProductId == input.ProductId)
            .ToListAsync();
        var used = await db.ProductVariantOptions.Where(o => o.ProductId == input.ProductId)
            .Select(o => o.ProductAttributeOptionId)
            .ToListAsync();
        var wanted = input.Attributes.Where(a => a.Enabled).ToList();
        if (wanted.Count > 50)
        {
            throw new InvalidOperationException("Use at most 50 attributes per product.");
        }
        foreach (var row in wanted)
        {
            if (!definitions.Contains(row.AttributeDefinitionId))
            {
                throw new InvalidOperationException("Attribute no longer exists.");
            }
            var selected = row.Options.Where(o => o.Enabled).Select(o => o.AttributeOptionId).ToList();
            if (selected.Count == 0
                || selected.Count > 100
                || selected.Distinct()
                .Count() != selected.Count
                || selected.Any(id => !globalOptions.TryGetValue(id, out var o)
                    || o.AttributeDefinitionId != row.AttributeDefinitionId))
            {
                throw new InvalidOperationException("Select at least one valid option for each enabled attribute.");
            }
            var binding = current.FirstOrDefault(a => a.AttributeDefinitionId == row.AttributeDefinitionId);
            if (binding is null)
            {
                binding = new()
                {
                    ProductId = input.ProductId,
                    AttributeDefinitionId = row.AttributeDefinitionId,
                    SortOrder = current.Count
                };
                current.Add(binding);
                db.ProductAttributeDefinitions.Add(binding);
                await db.SaveChangesAsync();
            }
            if (row.Required
                && await db.ProductVariants.AnyAsync(v => v.ProductId == input.ProductId
                    && v.IsActive
                    && !v.IsDeleted
                    && !v.Options.Any(o => o.ProductAttributeDefinitionId == binding.Id)))
            {
                throw new InvalidOperationException("An active variant is missing this attribute. Add it as optional first, update the variants, then mark it required.");
            }
            binding.IsRequired = row.Required;
            foreach (var removed in binding.Options.Where(o => (!o.AttributeOptionId.HasValue || !selected.Contains(o.AttributeOptionId.Value))).ToList())
            {
                if (used.Contains(removed.Id))
                {
                    throw new InvalidOperationException("An option is still used by a variant. Edit that variant before removing the option.");
                }
                db.ProductAttributeOptions.Remove(removed);
            }
            foreach (var id in selected.Where(id => !binding.Options.Any(o => o.AttributeOptionId == id)))
            {
                binding.Options.Add(new()
                {
                    ProductId = input.ProductId,
                    AttributeDefinitionId = row.AttributeDefinitionId,
                    AttributeOptionId = id,
                    Value = globalOptions[id].Value,
                    Code = globalOptions[id].Code,
                    NormalizedValue = globalOptions[id].Value.Trim().ToUpperInvariant(),
                    SortOrder = binding.Options.Count
                });
            }
        }
        foreach (var removed in current.Where(a => !wanted.Any(w => w.AttributeDefinitionId == a.AttributeDefinitionId)))
        {
            if (removed.Options.Any(o => used.Contains(o.Id)))
            {
                throw new InvalidOperationException("An attribute is still used by a variant. Edit its variants before removing it.");
            }
            db.ProductAttributeDefinitions.Remove(removed);
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        if (catalog != null) await catalog.InvalidateProductCacheAsync();
        await cache.RemoveByTagAsync(CatalogService.TagProducts);
    }

    public async Task<int> GenerateVariantsAsync(VariantGenerateForm input)
    {
        Validate(input);
        Price(input.SellingPrice);
        Price(input.CostPrice);
        await using var tx = await db.Database.BeginTransactionAsync();
        await LockProductAsync(input.ProductId);
        if (!await db.Products.AnyAsync(p => p.Id == input.ProductId))
        {
            throw new InvalidOperationException("Product not found.");
        }
        var attributes = await db.ProductAttributeDefinitions.Include(a => a.Options)
            .Where(a => a.ProductId == input.ProductId)
            .OrderBy(a => a.SortOrder)
            .ThenBy(a => a.Id)
            .ToListAsync();
        if (input.Groups.Count != attributes.Count
            || input.Groups.Select(g => g.ProductAttributeDefinitionId)
            .Distinct()
            .Count() != attributes.Count)
        {
            throw new InvalidOperationException("Product attributes changed. Reload this page.");
        }
        var combinations = new List<List<ProductAttributeOption>>
        {
            new()
        };
        foreach (var attribute in attributes)
        {
            var group = input.Groups.SingleOrDefault(g => g.ProductAttributeDefinitionId == attribute.Id) ?? throw new InvalidOperationException("Invalid attribute.");
            var ids = group.Options.Where(o => o.Selected).Select(o => o.ProductAttributeOptionId).Distinct().ToList();
            if (ids.Any(id => !attribute.Options.Any(o => o.Id == id)) || (group.IncludeNotApplicable && attribute.IsRequired))
            {
                throw new InvalidOperationException("Invalid option selection.");
            }
            var values = attribute.Options.Where(o => ids.Contains(o.Id)).Cast<ProductAttributeOption?>().ToList();
            if (group.IncludeNotApplicable && !attribute.IsRequired)
            {
                values.Add(null);
            }
            if (values.Count == 0)
            {
                throw new InvalidOperationException("Choose values for every attribute.");
            }
            if (combinations.Count * values.Count > 100)
            {
                throw new InvalidOperationException("Generate at most 100 combinations at a time. Select fewer values.");
            }
            combinations = [.. combinations.SelectMany(c => values.Select(v => v is null ? c.ToList() : [.. c, v]))];
        }
        var existing = (await db.ProductVariants.Where(v => v.ProductId == input.ProductId
                && !v.IsDeleted)
            .Select(v => v.OptionSignature)
            .ToListAsync()).ToHashSet();
        var count = 0;
        var needsDefault = !await db.ProductVariants.AnyAsync(v => v.ProductId == input.ProductId && v.IsDefault && v.IsActive && !v.IsDeleted);
        foreach (var combination in combinations)
        {
            var signature = string.Join("-", combination.Select(o => o.Id).Order());
            if (existing.Contains(signature))
            {
                continue;
            }
            var suffix = signature.Length == 0 ? "base" : signature;
            var sku = input.SkuPrefix.Trim() + "-" + suffix;
            if (sku.Length > 100 || await db.ProductVariants.AnyAsync(v => v.SKU == sku))
            {
                throw new InvalidOperationException("Generated SKU is too long or already used. Choose a different prefix.");
            }
            var variant = new ProductVariant
            {
                ProductId = input.ProductId,
                SKU = sku,
                OptionSignature = signature,
                SellingPrice = input.SellingPrice,
                CostPrice = input.CostPrice,
                IsActive = true,
                IsDefault = needsDefault && count == 0,
                Options = [.. combination.Select(o => new ProductVariantOption
                    {
                        ProductId = input.ProductId,
                        ProductAttributeDefinitionId = o.ProductAttributeDefinitionId,
                        ProductAttributeOptionId = o.Id
                    })]
            };
            db.ProductVariants.Add(variant);
            await db.SaveChangesAsync();
            db.InventoryItems.Add(new()
            {
                ProductVariantId = variant.Id,
                QuantityOnHand = 0
            });
            count++;
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        if (catalog != null) await catalog.InvalidateProductCacheAsync();
        await cache.RemoveByTagAsync(CatalogService.TagProducts);
        return count;
    }

    private static bool IsSteadfastCourier(string? courierName) =>
        !string.IsNullOrWhiteSpace(courierName)
        && courierName.Contains("steadfast", StringComparison.OrdinalIgnoreCase);

    public async Task<SteadfastCreateOrderResult> BookSteadfastParcelAsync(int orderId)
    {
        if (steadfast is null)
        {
            throw new InvalidOperationException("Steadfast courier integration service is unavailable.");
        }

        var order = await db.Orders.AsNoTracking()
            .Include(o => o.Items)
            .Include(o => o.Payments)
            .Include(o => o.DeliveryAddress)
            .SingleOrDefaultAsync(o => o.Id == orderId)
            ?? throw new InvalidOperationException("Order not found.");

        if (order.Status is OrderStatus.Delivered or OrderStatus.Cancelled)
        {
            throw new InvalidOperationException("Cannot book a courier parcel for a delivered or cancelled order.");
        }

        if (!string.IsNullOrWhiteSpace(order.ConsignmentId) || !string.IsNullOrWhiteSpace(order.CourierTrackingId))
        {
            throw new InvalidOperationException(
                $"Order #{orderId} already has a parcel/tracking ID ({order.ConsignmentId ?? order.CourierTrackingId}). Clear it first if you want to create a new parcel.");
        }

        var settings = await db.DeliverySettings.AsNoTracking().FirstOrDefaultAsync();
        var creds = CourierFraudCheckService.ResolveCredentials(settings?.Customization, configuration ?? EmptyConfiguration);
        if (!creds.HasSteadfast)
        {
            throw new InvalidOperationException("Steadfast API Key and Secret Key are not saved yet. Add them in Settings → Courier & Fraud APIs.");
        }

        var booking = await steadfast.CreateConsignmentAsync(order, creds.SteadfastApiKey!, creds.SteadfastSecretKey!);
        if (!booking.Succeeded)
        {
            throw new InvalidOperationException(booking.Message);
        }

        await ChangeOrderAsync(new OrderEditForm
        {
            Id = orderId,
            Status = order.Status.ToString(),
            CourierName = "Steadfast Courier",
            ConsignmentId = booking.ConsignmentId,
            CourierTrackingId = booking.TrackingCode,
            CourierTrackingUrl = booking.TrackingUrl,
            AdminNotes = order.AdminNotes
        }, prebookedSteadfast: booking);

        return booking;
    }

    public Task ChangeOrderAsync(OrderEditForm input) => ChangeOrderAsync(input, prebookedSteadfast: null);

    private async Task ChangeOrderAsync(OrderEditForm input, SteadfastCreateOrderResult? prebookedSteadfast)
    {
        Validate(input);
        var id = input.Id;
        if (!Enum.TryParse<OrderStatus>(input.Status, out var status) || !Enum.IsDefined(status))
        {
            throw new InvalidOperationException("Invalid order status.");
        }

        var steadfastBooking = prebookedSteadfast;
        if (steadfastBooking is null
            && steadfast is not null
            && IsSteadfastCourier(input.CourierName)
            && status == OrderStatus.Processing
            && string.IsNullOrWhiteSpace(input.ConsignmentId)
            && string.IsNullOrWhiteSpace(input.CourierTrackingId))
        {
            var snapshot = await db.Orders.AsNoTracking()
                .Include(o => o.Items)
                .Include(o => o.Payments)
                .Include(o => o.DeliveryAddress)
                .SingleOrDefaultAsync(o => o.Id == id)
                ?? throw new InvalidOperationException("Order not found.");

            var eligibleState = snapshot.Status is OrderStatus.Pending or OrderStatus.Processing;
            var noExistingParcel = string.IsNullOrWhiteSpace(snapshot.ConsignmentId)
                && string.IsNullOrWhiteSpace(snapshot.CourierTrackingId);

            if (eligibleState && noExistingParcel)
            {
                var deliverySettings = await db.DeliverySettings.AsNoTracking().FirstOrDefaultAsync();
                var creds = CourierFraudCheckService.ResolveCredentials(deliverySettings?.Customization, configuration ?? EmptyConfiguration);
                if (creds.HasSteadfast && creds.SteadfastAutoCreateOnProcessing)
                {
                    var result = await steadfast.CreateConsignmentAsync(snapshot, creds.SteadfastApiKey!, creds.SteadfastSecretKey!);
                    if (!result.Succeeded)
                    {
                        throw new InvalidOperationException($"Steadfast automatic delivery booking failed: {result.Message}");
                    }

                    steadfastBooking = result;
                    input.CourierName = "Steadfast Courier";
                    input.ConsignmentId = result.ConsignmentId;
                    input.CourierTrackingId = result.TrackingCode;
                    input.CourierTrackingUrl = result.TrackingUrl;
                }
            }
        }

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"SELECT \"Id\" FROM \"Orders\" WHERE \"Id\" = {id} FOR UPDATE");
        var order = (await db.Orders
            .Include(o => o.Items).ThenInclude(i => i.ProductVariant)
            .Include(o => o.Payments)
            .Include(o => o.DeliveryAddress)
            .Include(o => o.User)
            .SingleOrDefaultAsync(o => o.Id == id)) ?? throw new InvalidOperationException("Order not found.");
        await db.Entry(order).ReloadAsync();
        foreach (var payment in order.Payments) await db.Entry(payment).ReloadAsync();

        var trackingChanged = order.CourierName != input.CourierName
            || order.CourierTrackingId != input.CourierTrackingId
            || order.CourierTrackingUrl != input.CourierTrackingUrl
            || order.ConsignmentId != input.ConsignmentId;
        var codBalance = OrderPaymentState.BalanceAfterBkash(order);
        if (order.Status is not (OrderStatus.Delivered or OrderStatus.Cancelled))
            order.CodAmountToCollect = codBalance;

        order.CourierName = input.CourierName;
        order.CourierTrackingId = input.CourierTrackingId;
        order.CourierTrackingUrl = input.CourierTrackingUrl;
        order.ConsignmentId = input.ConsignmentId;
        order.AdminNotes = input.AdminNotes;

        var previousStatus = order.Status;
        var statusChanged = status != previousStatus;

        if (statusChanged)
        {
            await ApplyOrderStatusTransitionAsync(order, status, actor: "Admin Staff");
        }
        else
        {
            order.UpdatedAt = DateTimeOffset.UtcNow;
        }

        if (trackingChanged)
        {
            db.OrderTimelineEvents.Add(new OrderTimelineEvent
            {
                OrderId = order.Id,
                Title = steadfastBooking is not null
                    ? (steadfastBooking.AlreadyExisted ? "Steadfast Parcel Linked" : "Steadfast Parcel Created")
                    : "Courier tracking updated",
                Description = steadfastBooking is not null
                    ? $"Consignment #{order.ConsignmentId} · Tracking: {order.CourierTrackingId} · COD: ৳{order.CodAmountToCollect:N0}"
                    : (string.IsNullOrWhiteSpace(order.CourierTrackingId) && string.IsNullOrWhiteSpace(order.ConsignmentId)
                        ? "Courier details updated."
                        : $"{order.CourierName ?? "Courier"} · {order.CourierTrackingId ?? order.ConsignmentId}"),
                Actor = "Admin Staff",
                BadgeColor = steadfastBooking is not null ? "emerald" : "blue"
            });
        }

        await db.SaveChangesAsync();
        await tx.CommitAsync();

        await NotifyOrderChangedPostCommitAsync(order, statusChanged, previousStatus, status);
    }

    public async Task<SteadfastWebhookApplyResult> ApplySteadfastWebhookAsync(
        SteadfastWebhookNotification notification,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        if (SteadfastCourierService.IsAccountLevelEvent(notification.NotificationType))
            return new(false, false, false, null, null, notification.ConsignmentId, "Account notification ignored.");

        var invoiceOrderId = SteadfastCourierService.ParseOrderIdFromInvoice(notification.Invoice);
        var orderId = await ResolveSteadfastOrderIdAsync(notification, invoiceOrderId, ct);
        if (orderId is not { } resolvedOrderId)
        {
            return new(
                Matched: false,
                Applied: false,
                Duplicate: false,
                OrderId: null,
                Status: null,
                ConsignmentId: notification.ConsignmentId,
                Message: "No matching order found for Steadfast webhook.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT \"Id\" FROM \"Orders\" WHERE \"Id\" = {resolvedOrderId} FOR UPDATE", ct);

        var order = await db.Orders
            .Include(o => o.Items).ThenInclude(i => i.ProductVariant)
            .Include(o => o.Payments)
            .Include(o => o.DeliveryAddress)
            .Include(o => o.User)
            .Include(o => o.TimelineEvents)
            .SingleOrDefaultAsync(o => o.Id == resolvedOrderId, ct);

        if (order is null)
        {
            return new(false, false, false, null, null, notification.ConsignmentId, "Order not found.");
        }

        await db.Entry(order).ReloadAsync(ct);
        // An old parcel can still reference the invoice after the order was rebooked.
        var differentInvoice = invoiceOrderId.HasValue && invoiceOrderId != order.Id
            && notification.Invoice!.StartsWith("JAS-", StringComparison.OrdinalIgnoreCase);
        if (differentInvoice || (!string.IsNullOrWhiteSpace(order.CourierName) && !IsSteadfastCourier(order.CourierName))
            || Conflicts(order.ConsignmentId, notification.ConsignmentId)
            || Conflicts(order.CourierTrackingId, notification.TrackingCode))
        {
            return new(false, false, false, null, null, notification.ConsignmentId,
                "Courier, invoice or parcel identifiers conflict with the linked order.");
        }

        static bool Conflicts(string? saved, string? incoming) =>
            !string.IsNullOrWhiteSpace(saved) && !string.IsNullOrWhiteSpace(incoming)
            && !string.Equals(saved.Trim(), incoming.Trim(), StringComparison.OrdinalIgnoreCase);

        foreach (var payment in order.Payments) await db.Entry(payment).ReloadAsync(ct);

        var metadataUpdated = BackfillSteadfastOrderFields(order, notification);
        var mapping = SteadfastCourierService.MapWebhookStatus(notification.NormalizedStatus, notification.NotificationType);
        var baseDescription = BuildSteadfastWebhookDescription(notification);

        var previousStatus = order.Status;
        var eligible = mapping.TargetStatus is { } targetStatus
            && CanSteadfastWebhookTransition(order.Status, targetStatus);
        var paymentBlocked = eligible && (mapping.TargetStatus is OrderStatus.InTransit or OrderStatus.Delivered)
            && OrderPaymentState.RequiresPaymentBeforeDispatch(order);
        var canTransition = eligible && !paymentBlocked;

        var timelineTitle = paymentBlocked
            ? $"{mapping.TimelineTitle} (Payment Hold)"
            : mapping.TimelineTitle;
        var timelineBadge = paymentBlocked ? "amber" : mapping.BadgeColor;
        var timelineDescription = paymentBlocked
            ? $"{baseDescription} · Automatic update paused. Verify the submitted payment or record the required advance, then retry the update."
            : baseDescription;

        var isDuplicateEvent = order.TimelineEvents.Any(e =>
            string.Equals(e.Title, timelineTitle, StringComparison.Ordinal)
            && string.Equals(e.Description, timelineDescription, StringComparison.Ordinal));

        if (isDuplicateEvent && !canTransition && !metadataUpdated)
        {
            await tx.CommitAsync(ct);
            return new(
                Matched: true,
                Applied: false,
                Duplicate: true,
                OrderId: order.Id,
                Status: order.Status.ToString(),
                ConsignmentId: order.ConsignmentId,
                Message: "Duplicate Steadfast webhook ignored.");
        }

        var statusChanged = false;
        if (canTransition && mapping.TargetStatus is { } nextStatus)
        {
            await ApplyOrderStatusTransitionAsync(
                order,
                nextStatus,
                actor: "Steadfast Webhook",
                allowDirectDeliveryFromPending: true,
                customTimelineTitle: timelineTitle,
                customTimelineDescription: timelineDescription,
                badgeColorOverride: timelineBadge);
            statusChanged = true;
        }
        else
        {
            order.UpdatedAt = DateTimeOffset.UtcNow;
            if (!isDuplicateEvent)
            {
                db.OrderTimelineEvents.Add(new OrderTimelineEvent
                {
                    OrderId = order.Id,
                    Title = timelineTitle,
                    Description = timelineDescription,
                    Actor = "Steadfast Webhook",
                    BadgeColor = timelineBadge
                });
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await NotifyOrderChangedPostCommitAsync(order, statusChanged, previousStatus, order.Status);

        return new(
            Matched: true,
            Applied: statusChanged || !isDuplicateEvent || metadataUpdated,
            Duplicate: isDuplicateEvent && !statusChanged && !metadataUpdated,
            OrderId: order.Id,
            Status: order.Status.ToString(),
            ConsignmentId: order.ConsignmentId,
            Message: statusChanged ? $"Fulfillment changed from {previousStatus} to {order.Status}."
                : paymentBlocked ? "Payment hold prevented the fulfillment change."
                : mapping.TargetStatus is null ? "Timeline only. No fulfillment status mapped."
                : "Timeline only. Order is already at or beyond this status.");
    }

    private async Task<int?> ResolveSteadfastOrderIdAsync(
        SteadfastWebhookNotification notification,
        int? invoiceOrderId,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(notification.ConsignmentId))
        {
            var cid = notification.ConsignmentId.Trim();
            var byCid = await db.Orders.AsNoTracking()
                .Where(o => o.ConsignmentId == cid)
                .OrderByDescending(o => o.Id)
                .Select(o => (int?)o.Id)
                .FirstOrDefaultAsync(ct);
            if (byCid.HasValue) return byCid;
        }

        if (!string.IsNullOrWhiteSpace(notification.TrackingCode))
        {
            var code = notification.TrackingCode.Trim();
            var byTracking = await db.Orders.AsNoTracking()
                .Where(o => o.CourierTrackingId == code)
                .OrderByDescending(o => o.Id)
                .Select(o => (int?)o.Id)
                .FirstOrDefaultAsync(ct);
            if (byTracking.HasValue) return byTracking;
        }

        if (invoiceOrderId is > 0)
        {
            var exists = await db.Orders.AsNoTracking()
                .Where(o => o.Id == invoiceOrderId.Value)
                .Select(o => (int?)o.Id)
                .FirstOrDefaultAsync(ct);
            if (exists.HasValue) return exists;
        }

        return null;
    }

    private static bool BackfillSteadfastOrderFields(Order order, SteadfastWebhookNotification notification)
    {
        var changed = false;
        if (string.IsNullOrWhiteSpace(order.CourierName))
        {
            order.CourierName = "Steadfast Courier";
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(order.ConsignmentId) && !string.IsNullOrWhiteSpace(notification.ConsignmentId))
        {
            order.ConsignmentId = notification.ConsignmentId;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(order.CourierTrackingId) && !string.IsNullOrWhiteSpace(notification.TrackingCode))
        {
            order.CourierTrackingId = notification.TrackingCode;
            changed = true;
        }

        var trackingCode = !string.IsNullOrWhiteSpace(order.CourierTrackingId)
            ? order.CourierTrackingId
            : notification.TrackingCode;
        if (string.IsNullOrWhiteSpace(order.CourierTrackingUrl)
            && !string.IsNullOrWhiteSpace(trackingCode)
            && IsSteadfastCourier(order.CourierName))
        {
            order.CourierTrackingUrl = $"https://steadfast.com.bd/t/{Uri.EscapeDataString(trackingCode.Trim())}";
            changed = true;
        }

        return changed;
    }

    private static string BuildSteadfastWebhookDescription(SteadfastWebhookNotification notification)
    {
        List<string> parts = [];
        if (!string.IsNullOrWhiteSpace(notification.TrackingMessage))
        {
            parts.Add(notification.TrackingMessage);
        }
        else if (!string.IsNullOrWhiteSpace(notification.RawStatus))
        {
            parts.Add($"Courier status: {notification.RawStatus}");
        }

        if (!string.IsNullOrWhiteSpace(notification.ConsignmentId))
        {
            parts.Add($"Consignment #{notification.ConsignmentId}");
        }

        if (notification.CodAmount is > 0m)
        {
            parts.Add($"COD ৳{notification.CodAmount.Value:N0}");
        }

        if (notification.DeliveryCharge is > 0m)
        {
            parts.Add($"Charge ৳{notification.DeliveryCharge.Value:N0}");
        }

        if (!string.IsNullOrWhiteSpace(notification.UpdatedAt))
        {
            parts.Add($"Courier time: {notification.UpdatedAt}");
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : "Steadfast delivery status update received.";
    }

    private static bool CanSteadfastWebhookTransition(OrderStatus current, OrderStatus target) =>
        (current, target) switch
        {
            (var c, var t) when c == t => false,
            (OrderStatus.Delivered or OrderStatus.Cancelled, _) => false,
            (OrderStatus.Pending, OrderStatus.Processing or OrderStatus.InTransit or OrderStatus.Delivered or OrderStatus.Cancelled) => true,
            (OrderStatus.Processing, OrderStatus.InTransit or OrderStatus.Delivered or OrderStatus.Cancelled) => true,
            (OrderStatus.InTransit, OrderStatus.Delivered or OrderStatus.Cancelled) => true,
            _ => false
        };

    private async Task ApplyOrderStatusTransitionAsync(
        Order order,
        OrderStatus status,
        string actor,
        bool allowDirectDeliveryFromPending = false,
        string? customTimelineTitle = null,
        string? customTimelineDescription = null,
        string? badgeColorOverride = null)
    {
        var codBalance = OrderPaymentState.BalanceAfterBkash(order);
        var valid = order.Status switch
        {
            OrderStatus.Pending => status is OrderStatus.Processing or OrderStatus.InTransit or OrderStatus.Cancelled
                || (allowDirectDeliveryFromPending && status == OrderStatus.Delivered),
            OrderStatus.Processing => status is OrderStatus.InTransit or OrderStatus.Delivered or OrderStatus.Cancelled,
            OrderStatus.InTransit => status is OrderStatus.Delivered or OrderStatus.Cancelled,
            _ => false
        };
        if (!valid)
        {
            throw new InvalidOperationException($"Invalid status transition from {order.Status} to {status}. Delivered or cancelled orders cannot be reopened.");
        }

        if ((status is OrderStatus.InTransit or OrderStatus.Delivered) && OrderPaymentState.RequiresPaymentBeforeDispatch(order))
            throw new InvalidOperationException("Resolve the bKash payment before dispatching or completing delivery.");

        if (status is OrderStatus.Delivered or OrderStatus.Cancelled)
        {
            foreach (var item in order.Items.OrderBy(i => i.ProductVariantId))
            {
                await db.Database.ExecuteSqlAsync($"SELECT \"Id\" FROM \"InventoryItems\" WHERE \"ProductVariantId\" = {item.ProductVariantId} FOR UPDATE");
                var stock = (await db.InventoryItems.SingleOrDefaultAsync(i => i.ProductVariantId == item.ProductVariantId))
                    ?? throw new InvalidOperationException("Inventory is missing. Review stock before changing this order.");
                if (stock.QuantityReserved < item.Quantity)
                {
                    throw new InvalidOperationException("Reserved stock is inconsistent. Review inventory before changing this order.");
                }

                stock.QuantityReserved -= item.Quantity;
                if (status == OrderStatus.Delivered)
                {
                    stock.QuantityOnHand -= item.Quantity;
                    db.InventoryTransactions.Add(new()
                    {
                        ProductVariantId = item.ProductVariantId,
                        QuantityChange = -item.Quantity,
                        Type = InventoryTransactionType.Sale,
                        ReferenceType = "Order",
                        ReferenceId = order.Id,
                        Note = actor == "Steadfast Webhook" ? "Order delivered (Steadfast webhook)" : "Order delivered"
                    });
                }
            }

            var codPayment = status == OrderStatus.Delivered && codBalance > 0m
                ? order.Payments.FirstOrDefault(p => p.Method == PaymentMethod.CashOnDelivery && p.Status == PaymentStatus.Pending)
                : null;
            if (status == OrderStatus.Delivered && codBalance > 0m)
            {
                if (codPayment is null)
                {
                    codPayment = new Payment { OrderId = order.Id, Method = PaymentMethod.CashOnDelivery, Status = PaymentStatus.Completed };
                    order.Payments.Add(codPayment);
                }
                codPayment.Amount = codBalance;
                codPayment.Status = PaymentStatus.Completed;
            }

            foreach (var payment in order.Payments.Where(p => p.Status == PaymentStatus.Pending))
                payment.Status = PaymentStatus.Failed;
        }

        order.Status = status;
        order.UpdatedAt = DateTimeOffset.UtcNow;
        if (status == OrderStatus.Delivered)
        {
            order.DeliveredAt = order.UpdatedAt;
        }
        else if (status == OrderStatus.Cancelled)
        {
            order.CodAmountToCollect = 0m;
        }

        db.OrderTimelineEvents.Add(new OrderTimelineEvent
        {
            OrderId = order.Id,
            Title = customTimelineTitle ?? $"Status Updated: {status}",
            Description = customTimelineDescription ?? (status switch
            {
                OrderStatus.Delivered when codBalance > 0m => $"Delivery confirmed with ৳{codBalance:N2} collected from the customer.",
                OrderStatus.Cancelled when OrderPaymentState.IsVerified(order) => "Order cancelled and reserved stock released. Review the received payment for refund.",
                OrderStatus.Cancelled => "Order cancelled and reserved stock released.",
                _ => "Order status updated by admin."
            }),
            Actor = actor,
            BadgeColor = badgeColorOverride ?? (status == OrderStatus.Delivered ? "emerald" : (status == OrderStatus.Cancelled ? "rose" : "blue"))
        });
    }

    private async Task NotifyOrderChangedPostCommitAsync(Order order, bool statusChanged, OrderStatus previousStatus, OrderStatus status)
    {
        notifications?.NotifyChanged();
        if (catalog != null) await catalog.InvalidateProductCacheAsync();

        if (!statusChanged) return;

        if (metaApi != null)
        {
            try
            {
                if (!order.MetaPurchaseSent
                    && (status == OrderStatus.Processing
                        || (previousStatus == OrderStatus.Pending && status is OrderStatus.InTransit or OrderStatus.Delivered)))
                {
                    // Confirmation/dispatch is the conversion milestone; use saved customer attribution.
                    await metaApi.EnqueuePurchaseEventAsync(order);
                }
                if (status == OrderStatus.Delivered)
                {
                    await metaApi.EnqueueDeliveredEventAsync(order);
                }
                else if (status == OrderStatus.Cancelled)
                {
                    await metaApi.EnqueueCancelledEventAsync(order);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MetaCAPI] Failed to enqueue status event: {ex.Message}");
            }
        }

        // Dispatch order status update email to customer
        try
        {
            await mailService.SendOrderStatusUpdateEmailAsync(order, status);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Email] Failed to send order status update email: {ex.Message}");
        }
    }

    public async Task RecordAdvancePaymentAsync(int orderId, PaymentMethod method, decimal amount, string? reference)
    {
        if (!OrderPaymentState.IsAdvanceMethod(method))
        {
            throw new InvalidOperationException("Unsupported advance payment method.");
        }

        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"SELECT \"Id\" FROM \"Orders\" WHERE \"Id\" = {orderId} FOR UPDATE");
        var order = (await db.Orders
            .Include(o => o.Payments)
            .SingleOrDefaultAsync(o => o.Id == orderId)) ?? throw new InvalidOperationException("Order not found.");

        await db.Entry(order).ReloadAsync();
        foreach (var existing in order.Payments)
        {
            await db.Entry(existing).ReloadAsync();
        }

        if (order.Status is OrderStatus.Delivered or OrderStatus.Cancelled)
        {
            throw new InvalidOperationException("Cannot record advance payment on a delivered or cancelled order.");
        }

        var remaining = OrderPaymentState.BalanceAfterBkash(order);
        if (amount <= 0m || amount > remaining)
        {
            throw new InvalidOperationException($"Advance amount must be between ৳1.00 and ৳{remaining:N2}.");
        }

        var cleanRef = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim();
        if (cleanRef?.Length > 100)
        {
            cleanRef = cleanRef[..100];
        }

        order.Payments.Add(new Payment
        {
            OrderId = order.Id,
            Method = method,
            Status = PaymentStatus.Completed,
            Amount = amount,
            ExternalReference = cleanRef
        });

        order.PaidAmount = OrderPaymentState.TotalAdvancePaid(order);
        order.CodAmountToCollect = Math.Max(0m, order.Total - order.PaidAmount);
        order.UpdatedAt = DateTimeOffset.UtcNow;

        db.OrderTimelineEvents.Add(new OrderTimelineEvent
        {
            OrderId = order.Id,
            Title = "Advance Payment Recorded",
            Description = $"Recorded ৳{amount:N2} via {OrderPaymentState.MethodLabel(method)}{(cleanRef is not null ? $" (Ref: {cleanRef})" : "")}.",
            Actor = "Admin",
            BadgeColor = "emerald"
        });

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        notifications?.NotifyChanged();
    }

    public async Task RemoveAdvancePaymentAsync(int orderId, int paymentId)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"SELECT \"Id\" FROM \"Orders\" WHERE \"Id\" = {orderId} FOR UPDATE");
        var order = (await db.Orders
            .Include(o => o.Payments)
            .SingleOrDefaultAsync(o => o.Id == orderId)) ?? throw new InvalidOperationException("Order not found.");

        await db.Entry(order).ReloadAsync();
        foreach (var existing in order.Payments)
        {
            await db.Entry(existing).ReloadAsync();
        }

        if (order.Status is OrderStatus.Delivered or OrderStatus.Cancelled)
        {
            throw new InvalidOperationException("Cannot modify payments on a delivered or cancelled order.");
        }

        var payment = order.Payments.FirstOrDefault(p =>
            p.Id == paymentId
            && p.Status == PaymentStatus.Completed
            && OrderPaymentState.IsAdvanceMethod(p.Method))
            ?? throw new InvalidOperationException("Advance payment record not found.");

        var methodLabel = OrderPaymentState.MethodLabel(payment.Method);
        var removedAmount = payment.Amount;
        var cleanRef = string.IsNullOrWhiteSpace(payment.ExternalReference) ? null : payment.ExternalReference.Trim();

        order.Payments.Remove(payment);
        db.Payments.Remove(payment);

        order.PaidAmount = OrderPaymentState.TotalAdvancePaid(order);
        order.CodAmountToCollect = Math.Max(0m, order.Total - order.PaidAmount);
        order.UpdatedAt = DateTimeOffset.UtcNow;

        db.OrderTimelineEvents.Add(new OrderTimelineEvent
        {
            OrderId = order.Id,
            Title = "Advance Payment Removed",
            Description = $"Removed ৳{removedAmount:N2} via {methodLabel}{(cleanRef is not null ? $" (Ref: {cleanRef})" : "")}.",
            Actor = "Admin",
            BadgeColor = "amber"
        });

        await db.SaveChangesAsync();
        await tx.CommitAsync();
        notifications?.NotifyChanged();
    }

    public async Task<int> SaveCategoryAsync(CategoryEditForm input)
    {
        Validate(input);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"Categories\" IN SHARE ROW EXCLUSIVE MODE");
        var c = input.Id == 0 ? new Category
        {
            Name = "",
            Slug = ""
        }
        : (await db.Categories.SingleOrDefaultAsync(c => c.Id == input.Id)) ?? throw new InvalidOperationException("Category not found.");
        c.Name = input.Name.Trim();

        var baseCategorySlug = string.IsNullOrWhiteSpace(input.Slug)
            ? SlugAndSkuGenerator.GenerateSlug(c.Name)
            : SlugAndSkuGenerator.GenerateSlug(input.Slug);
        var catSlug = baseCategorySlug;
        var categories = await db.Categories.AsNoTracking().ToListAsync();
        var catCounter = 2;
        while (categories.Any(x => x.Slug == catSlug && x.Id != c.Id))
        {
            catSlug = $"{baseCategorySlug}-{catCounter++}";
        }
        if (input.Id != 0 && !string.IsNullOrEmpty(c.Slug) && !c.Slug.Equals(catSlug, StringComparison.OrdinalIgnoreCase))
        {
            var oldPath = $"/category/{c.Slug}";
            var newPath = $"/category/{catSlug}";
            if (!await db.UrlRedirects.AnyAsync(r => r.OldPath == oldPath))
            {
                db.UrlRedirects.Add(new UrlRedirect
                {
                    OldPath = oldPath,
                    NewPath = newPath,
                    StatusCode = 301,
                    CreatedAt = DateTimeOffset.UtcNow
                });
            }
        }
        c.Slug = catSlug;
        c.MetaTitle = input.MetaTitle?.Trim();
        c.MetaDescription = input.MetaDescription?.Trim();
        c.OgImageUrl = string.IsNullOrWhiteSpace(input.OgImageUrl) ? null : Url(input.OgImageUrl);
        c.IntroText = input.IntroText?.Trim();
        c.BottomSeoCopy = input.BottomSeoCopy?.Trim();

        c.Icon = input.Icon?.Trim();
        c.IsDeleted = input.Hidden;
        c.ParentCategoryId = input.ParentId;
        if (c.ParentCategoryId.HasValue)
        {
            if (c.ParentCategoryId == c.Id || !categories.Any(x => x.Id == c.ParentCategoryId && !x.ParentCategoryId.HasValue && !x.IsDeleted))
            {
                throw new InvalidOperationException("Select a visible top-level parent category.");
            }
            if (c.Id != 0 && categories.Any(x => x.ParentCategoryId == c.Id))
            {
                // Re-parent existing children to top level to preserve clean 2-tier hierarchy
                var childCategories = await db.Categories.Where(x => x.ParentCategoryId == c.Id).ToListAsync();
                foreach (var child in childCategories)
                {
                    child.ParentCategoryId = null;
                }
            }
        }
        if (c.Id == 0)
        {
            db.Categories.Add(c);
        }
        await db.SaveChangesAsync();
        var placement = await db.CategoryPlacements.SingleOrDefaultAsync(p => p.CategoryId == c.Id
            && p.PlacementType == CategoryPlacementType.HomepageFeatured);
        if (placement is null)
        {
            placement = new()
            {
                CategoryId = c.Id,
                PlacementType = CategoryPlacementType.HomepageFeatured,
                SortOrder = (await db.CategoryPlacements.MaxAsync(p => (int?)p.SortOrder) ?? -1) + 1
            };
            db.CategoryPlacements.Add(placement);
        }
        placement.IsActive = input.Featured && !input.Hidden;
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        if (catalog != null) await catalog.InvalidateProductCacheAsync();
        await cache.RemoveByTagAsync(CatalogService.TagCategories);
        await cache.RemoveByTagAsync(CatalogService.TagSections);

        return c.Id;
    }

    public async Task ToggleCategoryVisibilityAsync(int id)
    {
        var c = await db.Categories.SingleOrDefaultAsync(x => x.Id == id) ?? throw new InvalidOperationException("Category not found.");
        c.IsDeleted = !c.IsDeleted;
        c.DeletedAt = c.IsDeleted ? DateTimeOffset.UtcNow : null;
        if (c.IsDeleted)
        {
            var placements = await db.CategoryPlacements.Where(p => p.CategoryId == id).ToListAsync();
            foreach (var p in placements)
            {
                p.IsActive = false;
            }
        }
        await db.SaveChangesAsync();
        await cache.RemoveByTagAsync(CatalogService.TagCategories);
        await cache.RemoveByTagAsync(CatalogService.TagSections);
    }

    public async Task ToggleCategoryFeaturedAsync(int id)
    {
        var c = await db.Categories.SingleOrDefaultAsync(x => x.Id == id) ?? throw new InvalidOperationException("Category not found.");
        var placement = await db.CategoryPlacements.SingleOrDefaultAsync(p => p.CategoryId == id && p.PlacementType == CategoryPlacementType.HomepageFeatured);
        if (placement is null)
        {
            var maxSort = await db.CategoryPlacements.MaxAsync(p => (int?)p.SortOrder) ?? -1;
            placement = new CategoryPlacement
            {
                CategoryId = id,
                PlacementType = CategoryPlacementType.HomepageFeatured,
                SortOrder = maxSort + 1,
                IsActive = true
            };
            db.CategoryPlacements.Add(placement);
        }
        else
        {
            placement.IsActive = !placement.IsActive;
        }
        await db.SaveChangesAsync();
        await cache.RemoveByTagAsync(CatalogService.TagCategories);
        await cache.RemoveByTagAsync(CatalogService.TagSections);
    }

    public async Task DeleteCategoryAsync(int id, bool permanent = false)
    {
        var c = await db.Categories
            .Include(x => x.ChildCategories)
            .Include(x => x.Products)
            .SingleOrDefaultAsync(x => x.Id == id) ?? throw new InvalidOperationException("Category not found.");

        var totalProductsCount = c.Products.Count;

        // If permanent or if already hidden with no referenced products, perform permanent removal
        if (permanent || (c.IsDeleted && totalProductsCount == 0))
        {
            if (totalProductsCount > 0)
            {
                throw new InvalidOperationException($"Cannot permanently delete '{c.Name}' because it is still referenced by {totalProductsCount} product(s) (including archived ones). Reassign those products first, or click 'Hide' to remove this category from the storefront.");
            }

            // Re-parent any child categories so FK_Categories_Categories_ParentCategoryId restrict doesn't crash
            var childCategories = await db.Categories.Where(x => x.ParentCategoryId == id).ToListAsync();
            foreach (var child in childCategories)
            {
                child.ParentCategoryId = c.ParentCategoryId;
            }

            // Remove placements
            var placementsToRemove = await db.CategoryPlacements.Where(p => p.CategoryId == id).ToListAsync();
            db.CategoryPlacements.RemoveRange(placementsToRemove);

            db.Categories.Remove(c);
        }
        else
        {
            c.IsDeleted = true;
            c.DeletedAt = DateTimeOffset.UtcNow;
            var placements = await db.CategoryPlacements.Where(p => p.CategoryId == id).ToListAsync();
            foreach (var p in placements)
            {
                p.IsActive = false;
            }

            // Soft-delete child categories as well
            foreach (var child in c.ChildCategories)
            {
                child.IsDeleted = true;
                child.DeletedAt = DateTimeOffset.UtcNow;
            }
            var childIds = c.ChildCategories.Select(ch => ch.Id).ToList();
            var childPlacements = await db.CategoryPlacements.Where(p => childIds.Contains(p.CategoryId)).ToListAsync();
            foreach (var p in childPlacements)
            {
                p.IsActive = false;
            }
        }

        await db.SaveChangesAsync();
        await cache.RemoveByTagAsync(CatalogService.TagCategories);
        await cache.RemoveByTagAsync(CatalogService.TagSections);
    }

    public Task HardDeleteCategoryAsync(int id) => DeleteCategoryAsync(id, permanent: true);

    public async Task BulkCategoryActionAsync(List<int> ids, string action)
    {
        if (ids.Count == 0) return;
        var categories = await db.Categories
            .Include(c => c.Products)
            .Where(c => ids.Contains(c.Id))
            .ToListAsync();

        foreach (var c in categories)
        {
            switch (action.ToLowerInvariant())
            {
                case "hide":
                    c.IsDeleted = true;
                    c.DeletedAt = DateTimeOffset.UtcNow;
                    var hidePlacements = await db.CategoryPlacements.Where(p => p.CategoryId == c.Id).ToListAsync();
                    foreach (var p in hidePlacements)
                    {
                        p.IsActive = false;
                    }
                    break;
                case "restore":
                    c.IsDeleted = false;
                    c.DeletedAt = null;
                    break;
                case "delete":
                    if (c.Products.Count == 0)
                    {
                        // Detach child categories to avoid FK restriction
                        var childCategories = await db.Categories.Where(x => x.ParentCategoryId == c.Id).ToListAsync();
                        foreach (var child in childCategories)
                        {
                            child.ParentCategoryId = c.ParentCategoryId;
                        }

                        var placements = await db.CategoryPlacements.Where(p => p.CategoryId == c.Id).ToListAsync();
                        db.CategoryPlacements.RemoveRange(placements);
                        db.Categories.Remove(c);
                    }
                    else
                    {
                        c.IsDeleted = true;
                        c.DeletedAt = DateTimeOffset.UtcNow;
                        var placements = await db.CategoryPlacements.Where(p => p.CategoryId == c.Id).ToListAsync();
                        foreach (var p in placements)
                        {
                            p.IsActive = false;
                        }
                    }
                    break;
            }
        }
        await db.SaveChangesAsync();
        await cache.RemoveByTagAsync(CatalogService.TagCategories);
        await cache.RemoveByTagAsync(CatalogService.TagSections);
    }

    public async Task BulkProductActionAsync(List<int> ids, string action, int? targetCategoryId = null)
    {
        if (ids.Count == 0) return;
        var products = await db.Products
            .Where(p => ids.Contains(p.Id))
            .ToListAsync();

        foreach (var p in products)
        {
            switch (action.ToLowerInvariant())
            {
                case "publish":
                    p.IsDeleted = false;
                    p.DeletedAt = null;
                    break;
                case "archive":
                    p.IsDeleted = true;
                    p.DeletedAt = DateTimeOffset.UtcNow;
                    break;
                case "delete":
                    p.IsDeleted = true;
                    p.DeletedAt = DateTimeOffset.UtcNow;
                    break;
                case "category":
                    if (targetCategoryId.HasValue && targetCategoryId.Value > 0)
                    {
                        p.CategoryId = targetCategoryId.Value;
                    }
                    break;
            }
        }
        await db.SaveChangesAsync();
        await cache.RemoveByTagAsync(CatalogService.TagProducts);
    }

    public async Task<int> SaveBrandAsync(BrandEditForm input)
    {
        Validate(input);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"Brands\" IN SHARE ROW EXCLUSIVE MODE");
        var b = input.Id == 0 ? new Brand
        {
            Name = "",
            Slug = ""
        }
        : (await db.Brands.SingleOrDefaultAsync(x => x.Id == input.Id)) ?? throw new InvalidOperationException("Brand not found.");
        b.Name = input.Name.Trim();

        var baseBrandSlug = string.IsNullOrWhiteSpace(input.Slug)
            ? SlugAndSkuGenerator.GenerateSlug(b.Name)
            : SlugAndSkuGenerator.GenerateSlug(input.Slug);
        var brandSlug = baseBrandSlug;
        var brandCounter = 2;
        while (await db.Brands.AnyAsync(x => x.Slug == brandSlug && x.Id != b.Id))
        {
            brandSlug = $"{baseBrandSlug}-{brandCounter++}";
        }
        if (input.Id != 0 && !string.IsNullOrEmpty(b.Slug) && !b.Slug.Equals(brandSlug, StringComparison.OrdinalIgnoreCase))
        {
            var oldPath = $"/brand/{b.Slug}";
            var newPath = $"/brand/{brandSlug}";
            if (!await db.UrlRedirects.AnyAsync(r => r.OldPath == oldPath))
            {
                db.UrlRedirects.Add(new UrlRedirect
                {
                    OldPath = oldPath,
                    NewPath = newPath,
                    StatusCode = 301,
                    CreatedAt = DateTimeOffset.UtcNow
                });
            }
        }
        b.Slug = brandSlug;
        b.MetaTitle = input.MetaTitle?.Trim();
        b.MetaDescription = input.MetaDescription?.Trim();
        b.OgImageUrl = string.IsNullOrWhiteSpace(input.OgImageUrl) ? null : Url(input.OgImageUrl);
        b.IntroText = input.IntroText?.Trim();
        b.BottomSeoCopy = input.BottomSeoCopy?.Trim();

        b.Description = input.Description?.Trim();
        b.LogoUrl = string.IsNullOrWhiteSpace(input.LogoUrl) ? null : Url(input.LogoUrl);
        b.IsFeatured = input.IsFeatured;
        b.SortOrder = input.SortOrder;
        b.IsDeleted = input.Hidden;
        b.UpdatedAt = DateTimeOffset.UtcNow;
        if (await db.Brands.AnyAsync(x => x.Slug == b.Slug && x.Id != b.Id))
        {
            throw new InvalidOperationException("This brand slug already exists.");
        }
        if (b.Id == 0)
        {
            db.Brands.Add(b);
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        if (catalog != null) await catalog.InvalidateProductCacheAsync();
        await cache.RemoveByTagAsync(CatalogService.TagBrands);

        return b.Id;
    }

    public async Task ToggleBrandFeaturedAsync(int id)
    {
        var b = await db.Brands.SingleOrDefaultAsync(x => x.Id == id) ?? throw new InvalidOperationException("Brand not found.");
        b.IsFeatured = !b.IsFeatured;
        b.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        await cache.RemoveByTagAsync(CatalogService.TagBrands);
    }

    public async Task ToggleBrandVisibilityAsync(int id)
    {
        var b = await db.Brands.SingleOrDefaultAsync(x => x.Id == id) ?? throw new InvalidOperationException("Brand not found.");
        b.IsDeleted = !b.IsDeleted;
        b.DeletedAt = b.IsDeleted ? DateTimeOffset.UtcNow : null;
        b.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        await cache.RemoveByTagAsync(CatalogService.TagBrands);
        await cache.RemoveByTagAsync(CatalogService.TagProducts);
    }

    public async Task DeleteBrandAsync(int id, bool permanent = false)
    {
        var b = await db.Brands.Include(x => x.Products).SingleOrDefaultAsync(x => x.Id == id) ?? throw new InvalidOperationException("Brand not found.");
        var activeProductsCount = b.Products.Count(p => !p.IsDeleted);
        if (activeProductsCount > 0)
        {
            throw new InvalidOperationException($"Cannot delete brand '{b.Name}' because it contains {activeProductsCount} active products. Please reassign or delete its products first.");
        }

        if (permanent || b.IsDeleted)
        {
            db.Brands.Remove(b);
        }
        else
        {
            b.IsDeleted = true;
            b.DeletedAt = DateTimeOffset.UtcNow;
        }

        await db.SaveChangesAsync();
        await cache.RemoveByTagAsync(CatalogService.TagBrands);
        await cache.RemoveByTagAsync(CatalogService.TagProducts);
    }

    public async Task BulkBrandActionAsync(List<int> ids, string action)
    {
        if (ids.Count == 0) return;
        var brands = await db.Brands.Where(b => ids.Contains(b.Id)).ToListAsync();
        var act = action.Trim().ToLowerInvariant();

        if (act == "delete")
        {
            var brandProducts = await db.Products.Where(p => p.BrandId != null && ids.Contains(p.BrandId.Value)).ToListAsync();
            foreach (var p in brandProducts)
            {
                p.BrandId = null;
            }
            db.Brands.RemoveRange(brands);
        }
        else if (act == "hide")
        {
            foreach (var b in brands)
            {
                b.IsDeleted = true;
                b.DeletedAt = DateTimeOffset.UtcNow;
            }
        }
        else if (act == "restore")
        {
            foreach (var b in brands)
            {
                b.IsDeleted = false;
                b.DeletedAt = null;
            }
        }
        await db.SaveChangesAsync();
        await cache.RemoveByTagAsync(CatalogService.TagBrands);
        await cache.RemoveByTagAsync(CatalogService.TagProducts);
    }

    public async Task<int> SaveAttributeAsync(AttributeEditForm input)
    {
        Validate(input);
        var code = Code(input.Code);
        var a = input.Id == 0 ? new AttributeDefinition
        {
            Name = "",
            Code = code
        }
        : (await db.AttributeDefinitions.SingleOrDefaultAsync(a => a.Id == input.Id)) ?? throw new InvalidOperationException("Attribute not found.");
        if (await db.AttributeDefinitions.AnyAsync(x => x.Code == code && x.Id != input.Id))
        {
            throw new InvalidOperationException("Attribute code already exists.");
        }
        if (a.Id != 0 && a.Code != code && await db.ProductAttributeDefinitions.AnyAsync(binding => binding.AttributeDefinitionId == a.Id))
            throw new InvalidOperationException("This attribute code is used in product selection URLs and cannot be changed. Edit its display name instead.");
        a.Name = input.Name.Trim();
        a.Code = code;
        a.Unit = input.Unit?.Trim();
        if (a.Id == 0)
        {
            db.AttributeDefinitions.Add(a);
        }
        await db.SaveChangesAsync();
        if (catalog is not null) await catalog.InvalidateAllAsync();
        return a.Id;
    }

    public async Task SaveOptionAsync(OptionEditForm input)
    {
        Validate(input);
        if (!await db.AttributeDefinitions.AnyAsync(a => a.Id == input.AttributeDefinitionId))
        {
            throw new InvalidOperationException("Attribute not found.");
        }
        var o = input.Id == 0 ? new AttributeOption
        {
            AttributeDefinitionId = input.AttributeDefinitionId,
            Value = "",
            Code = ""
        }
        : (await db.AttributeOptions.SingleOrDefaultAsync(o => o.Id == input.Id
                && o.AttributeDefinitionId == input.AttributeDefinitionId)) ?? throw new InvalidOperationException("Attribute option not found.");
        o.Value = input.Value.Trim();
        o.Code = Code(input.Code);
        if (await db.AttributeOptions.AnyAsync(x => x.AttributeDefinitionId == o.AttributeDefinitionId
                && x.Id != o.Id
                && (x.Value == o.Value
                    || x.Code == o.Code)))
        {
            throw new InvalidOperationException("This attribute already has that value or code.");
        }
        if (o.Id == 0)
        {
            db.AttributeOptions.Add(o);
        }
        await db.SaveChangesAsync();
    }

    public async Task SaveSlideAsync(SlideEditForm input)
    {
        Validate(input);
        if (input.Active && input.Placement != HeroBannerPlacement.Carousel
            && await db.CarouselSlides.AnyAsync(s => s.Id != input.Id && s.IsActive && s.Placement == input.Placement))
            throw new InvalidOperationException("This side-banner position is already in use. Edit the existing banner or hide it first.");
        var s = input.Id == 0 ? new CarouselSlide
        {
            ImageUrl = "",
            ImageAlt = "",
            SortOrder = (await db.CarouselSlides.MaxAsync(x => (int?)x.SortOrder) ?? -1) + 1
        }
        : (await db.CarouselSlides.SingleOrDefaultAsync(s => s.Id == input.Id)) ?? throw new InvalidOperationException("Carousel slide not found.");
        s.Placement = input.Placement;
        s.IsFullWidth = input.IsFullWidth;
        s.Title = input.Title?.Trim();
        s.Eyebrow = input.Eyebrow?.Trim();
        s.Copy = input.Copy?.Trim();
        s.ImageUrl = Url(input.Image);
        s.ImageAlt = input.Alt.Trim();
        s.LinkUrl = Url(input.Link, true);
        s.LinkText = input.LinkText?.Trim();
        s.IsActive = input.Active;
        if (s.Id == 0)
        {
            db.CarouselSlides.Add(s);
        }
        await db.SaveChangesAsync();
        if (catalog is not null) await catalog.InvalidateSlidesCacheAsync();
        else await cache.RemoveByTagAsync(CatalogService.TagSlides);
    }

    public async Task DeleteSlideAsync(int id)
    {
        var slide = (await db.CarouselSlides.SingleOrDefaultAsync(s => s.Id == id)) ?? throw new InvalidOperationException("Carousel slide not found.");
        db.CarouselSlides.Remove(slide);
        await db.SaveChangesAsync();
        if (catalog is not null) await catalog.InvalidateSlidesCacheAsync();
        else await cache.RemoveByTagAsync(CatalogService.TagSlides);
    }

    public async Task ChangeRoleAsync(RoleEditForm input, int actorId)
    {
        if (input.Id == actorId)
        {
            throw new InvalidOperationException("Use a different administrator to change your own role.");
        }
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"AspNetUserRoles\" IN SHARE ROW EXCLUSIVE MODE");
        var actor = await users.FindByIdAsync(actorId.ToString());
        if (actor is null || !await users.IsInRoleAsync(actor, "Admin"))
        {
            throw new InvalidOperationException("Administrator access is required.");
        }
        var user = await users.FindByIdAsync(input.Id.ToString()) ?? throw new InvalidOperationException("User not found.");
        if (await users.IsInRoleAsync(user, "Admin") != input.Admin)
        {
            var result = input.Admin ? await users.AddToRoleAsync(user, "Admin") : await users.RemoveFromRoleAsync(user, "Admin");
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
            }
            var stamp = await users.UpdateSecurityStampAsync(user);
            if (!stamp.Succeeded)
            {
                throw new InvalidOperationException("The account changed. Reload before changing access again.");
            }
        }
        await tx.CommitAsync();
        if (catalog != null) await catalog.InvalidateProductCacheAsync();
    }

    public async Task ReorderAsync(OrderableKind kind, int scopeId, List<int> ids)
    {
        if (ids.Count > 500 || ids.Count != ids.Distinct().Count())
        {
            throw new InvalidOperationException("Invalid ordering.");
        }
        await using var tx = await db.Database.BeginTransactionAsync();
        if (kind == OrderableKind.ProductAttributes)
        {
            await LockProductAsync(scopeId);
        }
        if (kind == OrderableKind.ProductOptions)
        {
            var productId = (await db.ProductAttributeDefinitions.Where(a => a.Id == scopeId)
                .Select(a => (int?)a.ProductId)
                .SingleOrDefaultAsync()) ?? throw new InvalidOperationException("Product attribute no longer exists. Reload the list.");
            await LockProductAsync(productId);
        }
        void Same(IEnumerable<int> existing)
        {
            if (!existing.ToHashSet().SetEquals(ids))
            {
                throw new InvalidOperationException("This list changed. Reload it before saving the order.");
            }
        }
        switch (kind)
        {
            case OrderableKind.ProductAttributes:
                var attributes = await db.ProductAttributeDefinitions.Where(a => a.ProductId == scopeId).ToListAsync();
                Same(attributes.Select(a => a.Id));
                foreach (var a in attributes)
                {
                    a.SortOrder = ids.IndexOf(a.Id);
                }
                break;
            case OrderableKind.ProductOptions:
                var options = await db.ProductAttributeOptions.Where(o => o.ProductAttributeDefinitionId == scopeId)
                    .ToListAsync();
                Same(options.Select(o => o.Id));
                foreach (var o in options)
                {
                    o.SortOrder = ids.IndexOf(o.Id);
                }
                break;
            case OrderableKind.Carousel:
                var slides = await db.CarouselSlides.ToListAsync();
                Same(slides.Select(s => s.Id));
                foreach (var s in slides)
                {
                    s.SortOrder = ids.IndexOf(s.Id);
                }
                break;
            case OrderableKind.FeaturedCategories:
                var placements = await db.CategoryPlacements.Where(p => p.IsActive
                    && p.PlacementType == CategoryPlacementType.HomepageFeatured
                    && !p.Category!.IsDeleted)
                    .ToListAsync();
                Same(placements.Select(p => p.Id));
                foreach (var p in placements)
                {
                    p.SortOrder = ids.IndexOf(p.Id);
                }
                break;
            default: throw new InvalidOperationException("Unknown ordering list.");
        }
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        if (catalog != null) await catalog.InvalidateProductCacheAsync();
        if (catalog is not null) await catalog.InvalidateSlidesCacheAsync();
        else await cache.RemoveByTagAsync(CatalogService.TagSlides);
        await cache.RemoveByTagAsync(CatalogService.TagCategories);
        await cache.RemoveByTagAsync(CatalogService.TagSections);
    }

    public async Task<int> CreateUserByAdminAsync(AdminUserCreateForm input)
    {
        Validate(input);
        var email = input.Email.Trim().ToLowerInvariant();
        var existing = await users.FindByEmailAsync(email);
        if (existing != null)
        {
            throw new InvalidOperationException("An account with this email address already exists.");
        }

        var user = new User
        {
            Email = email,
            UserName = email,
            EmailConfirmed = input.EmailConfirmed
        };

        var result = await users.CreateAsync(user, input.Password);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
        }

        if (!string.IsNullOrWhiteSpace(input.FullName))
        {
            await users.AddClaimAsync(user, new Claim("name", input.FullName.Trim()));
        }

        if (input.IsAdmin)
        {
            await users.AddToRoleAsync(user, "Admin");
        }

        return user.Id;
    }

    public async Task UpdateUserProfileAsync(AdminUserEditProfileForm input)
    {
        Validate(input);
        var user = await users.FindByIdAsync(input.Id.ToString()) ?? throw new InvalidOperationException("User not found.");
        var newEmail = input.Email.Trim().ToLowerInvariant();

        if (!string.Equals(user.Email, newEmail, StringComparison.OrdinalIgnoreCase))
        {
            var existing = await users.FindByEmailAsync(newEmail);
            if (existing != null && existing.Id != user.Id)
            {
                throw new InvalidOperationException("Another user already has this email address.");
            }
            user.Email = newEmail;
            user.UserName = newEmail;
        }

        var updateResult = await users.UpdateAsync(user);
        if (!updateResult.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", updateResult.Errors.Select(e => e.Description)));
        }

        var existingClaims = await users.GetClaimsAsync(user);
        var nameClaim = existingClaims.FirstOrDefault(c => c.Type == "name");
        if (nameClaim != null)
        {
            await users.RemoveClaimAsync(user, nameClaim);
        }
        if (!string.IsNullOrWhiteSpace(input.FullName))
        {
            await users.AddClaimAsync(user, new Claim("name", input.FullName.Trim()));
        }

        await users.UpdateSecurityStampAsync(user);
    }

    public async Task AdminResetPasswordAsync(AdminUserPasswordResetForm input)
    {
        Validate(input);
        var user = await users.FindByIdAsync(input.Id.ToString()) ?? throw new InvalidOperationException("User not found.");

        var token = await users.GeneratePasswordResetTokenAsync(user);
        var result = await users.ResetPasswordAsync(user, token, input.NewPassword);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
        }

        await users.UpdateSecurityStampAsync(user);
    }

    public async Task ToggleEmailConfirmationAsync(int userId)
    {
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw new InvalidOperationException("User not found.");
        user.EmailConfirmed = !user.EmailConfirmed;
        var result = await users.UpdateAsync(user);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
        }
    }

    public async Task ToggleLockoutAsync(int userId, int actorId)
    {
        if (userId == actorId)
        {
            throw new InvalidOperationException("You cannot lock out your own administrator account.");
        }
        var user = await users.FindByIdAsync(userId.ToString()) ?? throw new InvalidOperationException("User not found.");

        var isLocked = user.LockoutEnd.HasValue && user.LockoutEnd.Value > DateTimeOffset.UtcNow;
        if (isLocked)
        {
            await users.SetLockoutEndDateAsync(user, null);
            await users.ResetAccessFailedCountAsync(user);
        }
        else
        {
            await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddYears(100));
            await users.UpdateSecurityStampAsync(user);
        }
    }

    public async Task<int> CreateCustomerAsync(SignupForm input)
    {
        Validate(input);
        var email = input.Email.Trim();
        var user = new User
        {
            Email = email,
            UserName = email
        };
        var result = await users.CreateAsync(user, input.Password);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
        }
        return user.Id;
    }

    public async Task SaveCatalogFeedTokenAsync(string? token)
    {
        var cleanToken = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        if (cleanToken?.Length > 120)
        {
            throw new InvalidOperationException("Feed token must be 120 characters or fewer.");
        }

        var settings = await db.DeliverySettings.FirstOrDefaultAsync();
        if (settings is null)
        {
            settings = new DeliverySettings { CatalogFeedToken = cleanToken };
            db.DeliverySettings.Add(settings);
        }
        else
        {
            settings.CatalogFeedToken = cleanToken;
        }

        await db.SaveChangesAsync();
        await DeliverySettingsService.InvalidateCacheAsync(cache);
        await cache.RemoveByTagAsync("courier-fraud");
    }

    public async Task SaveAppCustomizationAsync(
        AppCustomization input,
        string? googleSiteVerification,
        string? facebookDomainVerification)
    {
        ArgumentNullException.ThrowIfNull(input);

        static string? Clean(string? value, int maxLen = 400)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var trimmed = value.Trim();
            return trimmed.Length > maxLen ? trimmed[..maxLen] : trimmed;
        }

        var publicUrl = Clean(input.PublicWebsiteUrl, 300);
        if (publicUrl is not null)
        {
            if (!Uri.TryCreate(publicUrl, UriKind.Absolute, out var parsed)
                || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidOperationException("Public website URL must be a valid http or https URL.");
            }
            publicUrl = publicUrl.TrimEnd('/');
        }

        if (input.VisitorRetentionDays is { } days && (days < 7 || days > 365))
        {
            throw new InvalidOperationException("Visitor retention days must be between 7 and 365.");
        }

        var announcementHref = Clean(input.AnnouncementBarHref, 300);
        if (announcementHref is not null)
        {
            var isRelative = announcementHref.StartsWith("/", StringComparison.Ordinal)
                && !announcementHref.StartsWith("//", StringComparison.Ordinal);
            var isAbsoluteHttp = Uri.TryCreate(announcementHref, UriKind.Absolute, out var hrefUri)
                && (hrefUri.Scheme == Uri.UriSchemeHttp || hrefUri.Scheme == Uri.UriSchemeHttps);
            if (!isRelative && !isAbsoluteHttp)
            {
                throw new InvalidOperationException("Announcement link must start with '/' or be a valid http/https URL.");
            }
        }

        var normalized = new AppCustomization
        {
            StoreName = Clean(input.StoreName, 120),
            StoreShortName = Clean(input.StoreShortName, 40),
            EstablishedText = Clean(input.EstablishedText, 40),
            StoreTagline = Clean(input.StoreTagline, 160),
            StoreLogoUrl = Clean(input.StoreLogoUrl, 300),
            PublicWebsiteUrl = publicUrl,
            SupportHotline = Clean(input.SupportHotline, 40),
            SupportEmail = Clean(input.SupportEmail, 160),
            WhatsAppNumber = Clean(input.WhatsAppNumber, 40),
            MessengerPageId = Clean(input.MessengerPageId, 120),
            FacebookPageUrl = Clean(input.FacebookPageUrl, 300),
            ShowroomAddressLine1 = Clean(input.ShowroomAddressLine1, 200),
            ShowroomAddressLine2 = Clean(input.ShowroomAddressLine2, 200),
            ShowroomHours = Clean(input.ShowroomHours, 80),
            ShowPaymentBreakdownInBill = input.ShowPaymentBreakdownInBill,
            InvoiceHeaderSubtitle = Clean(input.InvoiceHeaderSubtitle, 120),
            InvoiceFooterNote = Clean(input.InvoiceFooterNote, 400),
            ShowSignaturesOnA4Bill = input.ShowSignaturesOnA4Bill,
            AnnouncementBarEnabled = input.AnnouncementBarEnabled,
            AnnouncementBarText = Clean(input.AnnouncementBarText, 240),
            AnnouncementBarHref = announcementHref,
            FacebookAppId = Clean(input.FacebookAppId, 80),
            DefaultOgImageUrl = Clean(input.DefaultOgImageUrl, 300),
            VisitorRetentionDays = input.VisitorRetentionDays,
            MailDisplayName = Clean(input.MailDisplayName, 120),
            MailReplyToEmail = Clean(input.MailReplyToEmail, 160)
        };

        var settings = await db.DeliverySettings.FirstOrDefaultAsync();
        if (settings is null)
        {
            settings = new DeliverySettings();
            db.DeliverySettings.Add(settings);
        }

        var existingCustom = settings.Customization ?? new AppCustomization();
        normalized.SteadfastApiKey = existingCustom.SteadfastApiKey;
        normalized.SteadfastSecretKey = existingCustom.SteadfastSecretKey;
        normalized.SteadfastWebhookToken = existingCustom.SteadfastWebhookToken;
        normalized.SteadfastMerchantId = existingCustom.SteadfastMerchantId;
        normalized.SteadfastAutoCreateOnProcessing = existingCustom.SteadfastAutoCreateOnProcessing;
        normalized.PathaoEmail = existingCustom.PathaoEmail;
        normalized.PathaoPassword = existingCustom.PathaoPassword;
        normalized.PathaoAccessToken = existingCustom.PathaoAccessToken;
        normalized.RedxAccessToken = existingCustom.RedxAccessToken;

        settings.Customization = normalized;
        settings.WhatsAppNumber = normalized.WhatsAppNumber;
        settings.MessengerPageId = normalized.MessengerPageId;
        settings.GoogleSearchConsoleVerification = Clean(googleSiteVerification, 200);
        settings.FacebookDomainVerification = Clean(facebookDomainVerification, 200);
        settings.UpdatedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync();
        await DeliverySettingsService.InvalidateCacheAsync(cache);
        await cache.RemoveByTagAsync("courier-fraud");
    }

    public async Task SaveCourierFraudSettingsAsync(CourierFraudSettingsInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        static string? Clean(string? value, int maxLen = 1000)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var trimmed = value.Trim();
            return trimmed.Length > maxLen ? trimmed[..maxLen] : trimmed;
        }

        static string? MergeSecret(string? existing, string? incoming, bool clear, int maxLen = 1500)
        {
            if (clear) return null;
            var cleaned = Clean(incoming, maxLen);
            return cleaned ?? existing;
        }

        var settings = await db.DeliverySettings.FirstOrDefaultAsync();
        if (settings is null)
        {
            settings = new DeliverySettings();
            db.DeliverySettings.Add(settings);
        }

        var existing = settings.Customization ?? new AppCustomization();
        settings.Customization = new AppCustomization
        {
            StoreName = existing.StoreName,
            StoreShortName = existing.StoreShortName,
            EstablishedText = existing.EstablishedText,
            StoreTagline = existing.StoreTagline,
            StoreLogoUrl = existing.StoreLogoUrl,
            PublicWebsiteUrl = existing.PublicWebsiteUrl,
            SupportHotline = existing.SupportHotline,
            SupportEmail = existing.SupportEmail,
            WhatsAppNumber = existing.WhatsAppNumber,
            MessengerPageId = existing.MessengerPageId,
            FacebookPageUrl = existing.FacebookPageUrl,
            ShowroomAddressLine1 = existing.ShowroomAddressLine1,
            ShowroomAddressLine2 = existing.ShowroomAddressLine2,
            ShowroomHours = existing.ShowroomHours,
            ShowPaymentBreakdownInBill = existing.ShowPaymentBreakdownInBill,
            InvoiceHeaderSubtitle = existing.InvoiceHeaderSubtitle,
            InvoiceFooterNote = existing.InvoiceFooterNote,
            ShowSignaturesOnA4Bill = existing.ShowSignaturesOnA4Bill,
            AnnouncementBarEnabled = existing.AnnouncementBarEnabled,
            AnnouncementBarText = existing.AnnouncementBarText,
            AnnouncementBarHref = existing.AnnouncementBarHref,
            FacebookAppId = existing.FacebookAppId,
            DefaultOgImageUrl = existing.DefaultOgImageUrl,
            VisitorRetentionDays = existing.VisitorRetentionDays,
            MailDisplayName = existing.MailDisplayName,
            MailReplyToEmail = existing.MailReplyToEmail,
            SteadfastApiKey = MergeSecret(existing.SteadfastApiKey, input.SteadfastApiKey, input.ClearSteadfastKeys),
            SteadfastSecretKey = MergeSecret(existing.SteadfastSecretKey, input.SteadfastSecretKey, input.ClearSteadfastKeys),
            SteadfastWebhookToken = MergeSecret(existing.SteadfastWebhookToken, input.SteadfastWebhookToken, input.ClearSteadfastWebhookToken),
            SteadfastMerchantId = input.ClearSteadfastKeys ? null : (Clean(input.SteadfastMerchantId, 80) ?? existing.SteadfastMerchantId),
            SteadfastAutoCreateOnProcessing = input.SteadfastAutoCreateOnProcessing,
            PathaoEmail = input.ClearPathao ? null : (Clean(input.PathaoEmail, 200) ?? existing.PathaoEmail),
            PathaoPassword = MergeSecret(existing.PathaoPassword, input.PathaoPassword, input.ClearPathao),
            PathaoAccessToken = MergeSecret(existing.PathaoAccessToken, input.PathaoAccessToken, input.ClearPathao, 3000),
            RedxAccessToken = MergeSecret(existing.RedxAccessToken, input.RedxAccessToken, input.ClearRedx, 3000)
        };
        settings.UpdatedAt = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync();
        await DeliverySettingsService.InvalidateCacheAsync(cache);
        await cache.RemoveByTagAsync("courier-fraud");
    }
}

public sealed class CourierFraudSettingsInput
{
    public string? SteadfastApiKey { get; set; }
    public string? SteadfastSecretKey { get; set; }
    public string? SteadfastWebhookToken { get; set; }
    public string? SteadfastMerchantId { get; set; }
    public bool ClearSteadfastKeys { get; set; }
    public bool ClearSteadfastWebhookToken { get; set; }
    public bool SteadfastAutoCreateOnProcessing { get; set; } = true;
    public string? PathaoEmail { get; set; }
    public string? PathaoPassword { get; set; }
    public string? PathaoAccessToken { get; set; }
    public bool ClearPathao { get; set; }
    public string? RedxAccessToken { get; set; }
    public bool ClearRedx { get; set; }
}
