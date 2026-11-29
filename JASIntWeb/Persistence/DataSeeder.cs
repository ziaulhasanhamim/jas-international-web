using System.Text.Json;
using System.Text.Json.Serialization;
using JASIntWeb.Client.Dtos;
using JASIntWeb.Services;
using Microsoft.AspNetCore.Identity;
namespace JASIntWeb.Persistence;

public static class JsonTestDataSeeder
{
    extension (IServiceProvider services)
    {
        public async Task SeedTestDataAsync<TContext>(string jsonPath, CancellationToken ct = default) where TContext : DbContext
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        // Fixtures are for an empty development catalog only. Never overwrite a working catalog.
        if (await db.Set<Product>().AnyAsync(ct))
        {
            return;
        }
        var settings = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true
        };
        settings.Converters.Add(new JsonStringEnumConverter());
        var data = JsonSerializer.Deserialize<SeedData>(await File.ReadAllTextAsync(jsonPath, ct), settings) ?? throw new InvalidOperationException("Invalid seed data.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.AddRange(data.AttributeDefinitions);
        await db.SaveChangesAsync(ct);
        db.AddRange(data.AttributeOptions);
        await db.SaveChangesAsync(ct);
        // Insert roots and descendants in dependency order; no self-parenting sentinel category.
        var pending = data.Categories.ToList();
        var inserted = new HashSet<int>();
        while (pending.Count > 0)
        {
            var batch = pending.Where(c => c.ParentCategoryId is null || inserted.Contains(c.ParentCategoryId.Value))
                .ToList();
            if (batch.Count == 0)
            {
                throw new InvalidOperationException("Seed categories contain a cycle or missing parent.");
            }
            db.AddRange(batch);
            await db.SaveChangesAsync(ct);
            foreach (var c in batch)
            {
                inserted.Add(c.Id);
                pending.Remove(c);
            }
        }
        db.AddRange(data.CategoryPlacements);
        db.AddRange(data.Products);
        await db.SaveChangesAsync(ct);
        db.AddRange(data.ProductAttributeDefinitions);
        await db.SaveChangesAsync(ct);
        foreach (var option in data.ProductAttributeOptions)
        {
            var source = data.AttributeOptions.Single(o => o.Id == option.AttributeOptionId);
            option.Value = source.Value; option.Code = source.Code;
            option.NormalizedValue = Services.ProductWorkspaceService.NormalizeValue(source.Value);
        }
        foreach (var variant in data.ProductVariants) variant.CompareAtPrice = data.Products.Single(p => p.Id == variant.ProductId).CompareAtPrice;
        db.AddRange(data.ProductAttributeOptions);
        await db.SaveChangesAsync(ct);
        db.AddRange(data.ProductImages);
        db.AddRange(data.ProductVariants);
        await db.SaveChangesAsync(ct);
        db.AddRange(data.ProductVariantOptions);
        db.AddRange(data.InventoryItems);
        db.AddRange(data.InventoryTransactions);
        await db.SaveChangesAsync(ct);
        var userIds = new Dictionary<int, int>();
        foreach (var demo in data.Users)
        {
            var existing = await users.FindByEmailAsync(demo.Email);
            if (existing is not null)
            {
                userIds[demo.Id] = existing.Id;
                continue;
            }
            var user = new User
            {
                UserName = demo.Email,
                Email = demo.Email,
                PhoneNumber = demo.PhoneNumber,
                EmailConfirmed = true
            };
            var result = await users.CreateAsync(user, demo.Password);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
            }
            userIds[demo.Id] = user.Id;
        }
        foreach (var a in data.DeliveryAddresses)
        {
            if (a.CustomerId.HasValue)
            {
                a.CustomerId = userIds[a.CustomerId.Value];
            }
        }
        foreach (var c in data.Carts)
        {
            if (c.UserId.HasValue)
            {
                c.UserId = userIds[c.UserId.Value];
            }
        }
        foreach (var o in data.Orders)
        {
            if (o.Status == OrderStatus.Delivered)
            {
                o.DeliveredAt ??= o.UpdatedAt ?? o.CreatedAt;
            }
            if (o.UserId.HasValue)
            {
                o.UserId = userIds[o.UserId.Value];
            }
        }
        db.AddRange(data.DeliveryAddresses);
        db.AddRange(data.Carts);
        db.AddRange(data.Orders);
        db.AddRange(data.CarouselSlides);
        await db.SaveChangesAsync(ct);
        db.AddRange(data.CartItems);
        var variantCosts = data.ProductVariants.ToDictionary(v => v.Id, v => v.CostPrice);
        // Fixture order costs were not recorded at sale time; preserve them as explicit estimates.
        db.AddRange(data.OrderItems.Select(i => new OrderItem
        {
            Id = i.Id,
            OrderId = i.OrderId,
            ProductVariantId = i.ProductVariantId,
            ProductName = i.ProductName,
            VariantName = i.VariantName,
            UnitPrice = i.UnitPrice,
            UnitCost = variantCosts[i.ProductVariantId],
            CostIsEstimated = true,
            Quantity = i.Quantity,
            LineTotal = i.LineTotal,
            CreatedAt = i.CreatedAt,
            UpdatedAt = i.UpdatedAt,
            CreatedByUserId = i.CreatedByUserId,
            UpdatedByUserId = i.UpdatedByUserId
        }));
        db.AddRange(data.Payments);
        await db.SaveChangesAsync(ct);
        // Explicit fixture IDs do not advance PostgreSQL sequences. Repair EVERY identity sequence.
        await db.Database.ExecuteSqlRawAsync("""
            DO $block$
            DECLARE r record; seq text; maximum bigint;
            BEGIN
                FOR r IN SELECT table_name FROM information_schema.columns WHERE table_schema = 'public' AND column_name = 'Id' AND is_identity = 'YES' LOOP
                    seq := pg_get_serial_sequence(format('%I.%I', 'public', r.table_name), 'Id');
                    EXECUTE format('SELECT MAX(%I) FROM %I.%I', 'Id', 'public', r.table_name) INTO maximum;
                    PERFORM setval(seq::regclass, COALESCE(maximum, 1), maximum IS NOT NULL);
                END LOOP;
            END $block$;
            """, ct);
        await tx.CommitAsync(ct);
    }

        public async Task SeedAdminAsync(IConfiguration config)
    {
        await using var scope = services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<int>>>();
        if (!await roles.RoleExistsAsync("Admin"))
        {
            var result = await roles.CreateAsync(new IdentityRole<int>("Admin"));
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
            }
        }
        var email = config["Admin:Email"];
        var password = config["Admin:Password"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return;
        }
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            user = new User
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true
            };
            var result = await users.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
            }
        }
        if (!await users.IsInRoleAsync(user, "Admin"))
        {
            var result = await users.AddToRoleAsync(user, "Admin");
            if (!result.Succeeded)
            {
                throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
            }
        }
    }

        public async Task PatchCatalogDataAsync(CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var libertyProducts = await db.Products
            .Where(p => p.Slug.Contains("liberty-5") || p.Name.Contains("Liberty 5"))
            .ToListAsync(ct);

        var modifiedAny = false;
        foreach (var p in libertyProducts)
        {
            // 1. Fix spec table (Details) contradictions
            if (!string.IsNullOrWhiteSpace(p.Details))
            {
                var newDetails = p.Details
                    .Replace("Bluetooth 5.3", "Bluetooth 5.4")
                    .Replace("Water Resistance: IPX4 rating (splash-proof)", "Water Resistance: IP55 rating (dust, sweat & splash resistant)")
                    .Replace("IPX4 rating", "IP55 rating")
                    .Replace("IPX4", "IP55")
                    .Replace("Liberty 5 NC", "Liberty 5 ANC");

                if (newDetails != p.Details)
                {
                    p.Details = newDetails;
                    modifiedAny = true;
                }
            }

            // 2. Fix repetitive keyword stuffing & intro name in Description
            if (!string.IsNullOrWhiteSpace(p.Description) &&
                (p.Description.Contains("Anker Earbuds") || p.Description.Contains("Bluetooth 5.3") || p.Description.Contains("IPX4") || p.Description.Contains("Liberty 5 NC")))
            {
                p.Description = @"<div class=""full-description"">
<h2>Anker Soundcore Liberty 5 ANC Earbuds</h2>
<p>The <strong>Soundcore Liberty 5</strong> delivers rich, studio-grade wireless sound with advanced noise cancellation and extended battery life. Powered by custom dynamic drivers with Dolby Audio and Hi-Res LDAC certification, it reproduces deep, punchy bass, detailed mids, and sparkling treble for an elevated listening experience across music, movies, and podcasts.</p>
<p>Equipped with Adaptive ANC 3.0, the earbuds sample external sound up to 3 times per second to automatically fine-tune noise reduction. From the steady drone of a commute to ambient cafe chatter, the system maintains a quiet, comfortable soundstage without ear fatigue. For crystal-clear calls, a six-microphone AI array filters out background noise and wind so your voice comes through with total clarity.</p>
<p>Comfort is central to the design: each bud weighs only 4.6g for a virtually weightless in-ear feel. The earbuds provide up to 12 hours of playback on a single charge (8 hours with ANC active), and the pocket-friendly charging case extends total listening time up to 48 hours. When you're in a hurry, a quick 10-minute USB-C charge provides up to 5 hours of playtime.</p>
<p>Built with an IP55 dust and water resistance rating, the Liberty 5 withstands sweaty workout sessions and unexpected rain showers. Modern Bluetooth 5.4 delivers a stable, low-latency connection with seamless dual-device multipoint pairing, while the Soundcore mobile app unlocks personalized HearID EQ tuning and responsive touch gesture controls.</p>
<h3>Adaptive ANC 3.0 — Smarter Noise Cancellation</h3>
<p>Adaptive ANC 3.0 continuously recalibrates noise cancellation in real time based on environmental noise levels and in-ear seal. Whether you are navigating busy city streets or focusing in an office, it delivers seamless immersion without distracting pressure artifacts.</p>
</div>";
                modifiedAny = true;
            }

            // 3. Fix MetaDescription
            var cleanMeta = "Buy 100% authentic Anker Soundcore Liberty 5 ANC Earbuds in BD. Adaptive ANC 3.0, Dolby Audio, LDAC, 48h battery, Bluetooth 5.4, IP55 & official warranty at JAS International.";
            if (p.MetaDescription != cleanMeta)
            {
                p.MetaDescription = cleanMeta;
                modifiedAny = true;
            }

            // 4. Fix Name if it had NC
            if (p.Name.Contains("Liberty 5 NC", StringComparison.OrdinalIgnoreCase))
            {
                p.Name = p.Name.Replace("Liberty 5 NC", "Liberty 5 ANC");
                modifiedAny = true;
            }
        }

        if (modifiedAny)
        {
            await db.SaveChangesAsync(ct);
        }
    }

        public async Task SeedBrandsAsync(CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (!await db.Brands.AnyAsync(ct))
        {
            var initialBrands = new List<Brand>
            {
                new() { Name = "Apple", Slug = "apple", IsFeatured = true, SortOrder = 1 },
                new() { Name = "Samsung", Slug = "samsung", IsFeatured = true, SortOrder = 2 },
                new() { Name = "Google Pixel", Slug = "google", IsFeatured = true, SortOrder = 3 },
                new() { Name = "Xiaomi", Slug = "xiaomi", IsFeatured = true, SortOrder = 4 },
                new() { Name = "Anker", Slug = "anker", IsFeatured = true, SortOrder = 5 },
                new() { Name = "Sony", Slug = "sony", IsFeatured = true, SortOrder = 6 },
                new() { Name = "OnePlus", Slug = "oneplus", IsFeatured = true, SortOrder = 7 },
                new() { Name = "Baseus", Slug = "baseus", IsFeatured = true, SortOrder = 8 },
                new() { Name = "JBL", Slug = "jbl", IsFeatured = true, SortOrder = 9 },
                new() { Name = "Amazfit", Slug = "amazfit", IsFeatured = true, SortOrder = 10 },
                new() { Name = "Kieslect", Slug = "kieslect", IsFeatured = true, SortOrder = 11 },
                new() { Name = "Kospet", Slug = "kospet", IsFeatured = true, SortOrder = 12 },
                new() { Name = "Haylou", Slug = "haylou", IsFeatured = true, SortOrder = 13 },
                new() { Name = "Imiki", Slug = "imiki", IsFeatured = true, SortOrder = 14 },
                new() { Name = "QCY", Slug = "qcy", IsFeatured = true, SortOrder = 15 },
                new() { Name = "oraimo", Slug = "oraimo", IsFeatured = true, SortOrder = 16 },
                new() { Name = "DJI", Slug = "dji", IsFeatured = true, SortOrder = 17 },
                new() { Name = "Hollyland", Slug = "hollyland", IsFeatured = true, SortOrder = 18 },
                new() { Name = "Boya", Slug = "boya", IsFeatured = true, SortOrder = 19 },
                new() { Name = "Xundd", Slug = "xundd", IsFeatured = false, SortOrder = 20 },
                new() { Name = "Memo", Slug = "memo", IsFeatured = false, SortOrder = 21 }
            };
            db.Brands.AddRange(initialBrands);
            await db.SaveChangesAsync(ct);
        }
        else
        {
            var gadgetBrands = new List<Brand>
            {
                new() { Name = "Amazfit", Slug = "amazfit", IsFeatured = true, SortOrder = 10 },
                new() { Name = "Kieslect", Slug = "kieslect", IsFeatured = true, SortOrder = 11 },
                new() { Name = "Kospet", Slug = "kospet", IsFeatured = true, SortOrder = 12 },
                new() { Name = "Haylou", Slug = "haylou", IsFeatured = true, SortOrder = 13 },
                new() { Name = "Imiki", Slug = "imiki", IsFeatured = true, SortOrder = 14 },
                new() { Name = "QCY", Slug = "qcy", IsFeatured = true, SortOrder = 15 },
                new() { Name = "oraimo", Slug = "oraimo", IsFeatured = true, SortOrder = 16 },
                new() { Name = "DJI", Slug = "dji", IsFeatured = true, SortOrder = 17 },
                new() { Name = "Hollyland", Slug = "hollyland", IsFeatured = true, SortOrder = 18 },
                new() { Name = "Boya", Slug = "boya", IsFeatured = true, SortOrder = 19 },
                new() { Name = "Xundd", Slug = "xundd", IsFeatured = false, SortOrder = 20 },
                new() { Name = "Memo", Slug = "memo", IsFeatured = false, SortOrder = 21 }
            };
            foreach (var gb in gadgetBrands)
            {
                if (!await db.Brands.AnyAsync(b => b.Slug == gb.Slug, ct))
                {
                    db.Brands.Add(gb);
                }
            }
            await db.SaveChangesAsync(ct);
        }

        // Clean up any test dummy brands generated during automated integration test runs
        var testBrands = await db.Brands.Where(b => b.Name.StartsWith("Nothing Technologies ") && !b.IsDeleted).ToListAsync(ct);
        if (testBrands.Count > 0)
        {
            foreach (var tb in testBrands)
            {
                tb.IsFeatured = false;
                tb.IsDeleted = true;
            }
            await db.SaveChangesAsync(ct);
        }

        // Link any unassigned products to matching brands
        var brands = await db.Brands.Where(b => !b.IsDeleted).ToListAsync(ct);
        var unlinkedProducts = await db.Products.Where(p => p.BrandId == null && !p.IsDeleted).ToListAsync(ct);
        if (unlinkedProducts.Count > 0 && brands.Count > 0)
        {
            foreach (var p in unlinkedProducts)
            {
                var lower = p.Name.ToLowerInvariant();
                Brand? matched = null;
                if (lower.Contains("iphone") || lower.Contains("macbook") || lower.Contains("airpods") || lower.Contains("apple"))
                    matched = brands.FirstOrDefault(b => b.Slug == "apple");
                else if (lower.Contains("galaxy") || lower.Contains("samsung"))
                    matched = brands.FirstOrDefault(b => b.Slug == "samsung");
                else if (lower.Contains("pixel") || lower.Contains("google"))
                    matched = brands.FirstOrDefault(b => b.Slug == "google");
                else if (lower.Contains("xiaomi") || lower.Contains("redmi") || lower.Contains("poco"))
                    matched = brands.FirstOrDefault(b => b.Slug == "xiaomi");
                else if (lower.Contains("anker") || lower.Contains("soundcore"))
                    matched = brands.FirstOrDefault(b => b.Slug == "anker");
                else if (lower.Contains("sony") || lower.Contains("wh-1000") || lower.Contains("wf-1000"))
                    matched = brands.FirstOrDefault(b => b.Slug == "sony");
                else if (lower.Contains("oneplus") || lower.Contains("nord"))
                    matched = brands.FirstOrDefault(b => b.Slug == "oneplus");
                else if (lower.Contains("baseus"))
                    matched = brands.FirstOrDefault(b => b.Slug == "baseus");
                else if (lower.Contains("jbl"))
                    matched = brands.FirstOrDefault(b => b.Slug == "jbl");
                else if (lower.Contains("amazfit"))
                    matched = brands.FirstOrDefault(b => b.Slug == "amazfit");
                else if (lower.Contains("kieslect"))
                    matched = brands.FirstOrDefault(b => b.Slug == "kieslect");
                else if (lower.Contains("kospet"))
                    matched = brands.FirstOrDefault(b => b.Slug == "kospet");
                else if (lower.Contains("haylou"))
                    matched = brands.FirstOrDefault(b => b.Slug == "haylou");
                else if (lower.Contains("imiki"))
                    matched = brands.FirstOrDefault(b => b.Slug == "imiki");
                else if (lower.Contains("qcy"))
                    matched = brands.FirstOrDefault(b => b.Slug == "qcy");
                else if (lower.Contains("oraimo"))
                    matched = brands.FirstOrDefault(b => b.Slug == "oraimo");
                else if (lower.Contains("dji"))
                    matched = brands.FirstOrDefault(b => b.Slug == "dji");
                else if (lower.Contains("hollyland"))
                    matched = brands.FirstOrDefault(b => b.Slug == "hollyland");
                else if (lower.Contains("boya"))
                    matched = brands.FirstOrDefault(b => b.Slug == "boya");
                else if (lower.Contains("xund"))
                    matched = brands.FirstOrDefault(b => b.Slug == "xundd");
                else if (lower.Contains("memo"))
                    matched = brands.FirstOrDefault(b => b.Slug == "memo");

                if (matched is not null)
                {
                    p.BrandId = matched.Id;
                }
            }
            await db.SaveChangesAsync(ct);
        }
    }

        public async Task SeedCommerceEnhancementsAsync(CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (!await db.DeliverySettings.AnyAsync(ct))
        {
            db.DeliverySettings.Add(new DeliverySettings
            {
                HubDistrict = "Khulna",
                HubCity = "Khulna Sadar",
                HubCityFee = 50m,
                OutsideFee = 150m,
                FreeDeliveryThreshold = 5000m,
                RequireAdvanceForCOD = true,
                RequireTransactionId = true,
                AdvanceAmount = 150m,
                BkashNumber = "01711465078",
                NagadNumber = "01711465078",
                BanglaQrImageUrl = "/jas-logo.png",
                PaymentInstructions = "Send ৳150 Advance Delivery Fee to our bKash/Nagad number or scan Bangla QR with the Order Reference code to instantly confirm your order.",
                SmsWebhookSecret = "jas_secret_sms_2026",
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync(ct);
        }

        if (!await db.Coupons.AnyAsync(ct))
        {
            db.Coupons.AddRange(
                new Coupon
                {
                    Code = "WELCOME200",
                    DiscountType = CouponDiscountType.FixedAmount,
                    DiscountValue = 200m,
                    MinOrderAmount = 1000m,
                    IsActive = true,
                    Description = "৳200 flat discount on orders over ৳1,000"
                },
                new Coupon
                {
                    Code = "SAVE10",
                    DiscountType = CouponDiscountType.Percentage,
                    DiscountValue = 10m,
                    MaxDiscountAmount = 500m,
                    MinOrderAmount = 500m,
                    IsActive = true,
                    Description = "10% off up to ৳500"
                },
                new Coupon
                {
                    Code = "FREESHIP",
                    DiscountType = CouponDiscountType.FreeDelivery,
                    DiscountValue = 0m,
                    MinOrderAmount = 2000m,
                    IsActive = true,
                    Description = "Free delivery on orders over ৳2,000"
                }
            );
            await db.SaveChangesAsync(ct);
        }

        if (!await db.HomepageSections.AnyAsync(ct))
        {
            db.HomepageSections.AddRange(
                new HomepageSection
                {
                    Title = "Smart Watches & Bands",
                    Eyebrow = "AMOLED & CALLING",
                    CategorySlug = "smart-wearables",
                    ViewAllHref = "/category/smart-wearables",
                    SortOrder = 1,
                    IsActive = true,
                    ItemLimit = 8
                },
                new HomepageSection
                {
                    Title = "Wireless Earbuds & Audio",
                    Eyebrow = "STUDIO ACOUSTICS",
                    CategorySlug = "audio",
                    ViewAllHref = "/category/audio",
                    SortOrder = 2,
                    IsActive = true,
                    ItemLimit = 8
                },
                new HomepageSection
                {
                    Title = "Power Banks & Chargers",
                    Eyebrow = "DAILY ESSENTIALS",
                    CategorySlug = "chargers-power-banks",
                    ViewAllHref = "/category/chargers-power-banks",
                    SortOrder = 3,
                    IsActive = true,
                    ItemLimit = 8
                },
                new HomepageSection
                {
                    Title = "Bluetooth Speakers",
                    Eyebrow = "TURN IT UP",
                    CategorySlug = "speakers",
                    ViewAllHref = "/category/speakers",
                    SortOrder = 4,
                    IsActive = true,
                    ItemLimit = 8
                },
                new HomepageSection
                {
                    Title = "Gaming Coolers & Stands",
                    Eyebrow = "PEAK PERFORMANCE",
                    CategorySlug = "coolers-stands",
                    ViewAllHref = "/category/coolers-stands",
                    SortOrder = 5,
                    IsActive = true,
                    ItemLimit = 8
                },
                new HomepageSection
                {
                    Title = "Creator Gear & Microphones",
                    Eyebrow = "STUDIO & STREAMING",
                    CategorySlug = "creator-essentials",
                    ViewAllHref = "/category/creator-essentials",
                    SortOrder = 6,
                    IsActive = true,
                    ItemLimit = 8
                }
            );
            await db.SaveChangesAsync(ct);
        }

        if (!await db.CuratedPromoCards.AnyAsync(ct))
        {
            db.CuratedPromoCards.AddRange(
                new CuratedPromoCard
                {
                    Eyebrow = "SMART WEARABLES",
                    Title = "Flagship Smartwatches",
                    Subtitle = "Amazfit, Kieslect & Kospet rugged outdoor & AMOLED watches.",
                    LinkUrl = "/category/smart-wearables",
                    LinkText = "Explore Watches",
                    Theme = "navy",
                    SortOrder = 1,
                    IsActive = true
                },
                new CuratedPromoCard
                {
                    Eyebrow = "PURE ACOUSTICS",
                    Title = "Studio ANC Earbuds",
                    Subtitle = "Soundcore Liberty 4 Pro, OnePlus Buds & QCY wireless audio.",
                    LinkUrl = "/category/audio",
                    LinkText = "Hear the Difference",
                    Theme = "amber",
                    SortOrder = 2,
                    IsActive = true
                },
                new CuratedPromoCard
                {
                    Eyebrow = "FAST CHARGE ECOSYSTEM",
                    Title = "GaN Fast Charge & Power",
                    Subtitle = "Anker Zolo 30W, Baseus 65W & high-capacity 27600mAh power banks.",
                    LinkUrl = "/category/chargers-power-banks",
                    LinkText = "Power Up Fast",
                    Theme = "indigo",
                    SortOrder = 3,
                    IsActive = true
                }
            );
            await db.SaveChangesAsync(ct);
        }

        var variantsWithoutCompare = await db.ProductVariants.Where(v => v.CompareAtPrice == null && v.SellingPrice > 0).ToListAsync(ct);
        foreach (var variant in variantsWithoutCompare)
        {
            variant.CompareAtPrice = Math.Round((variant.SellingPrice * 1.08m) / 100m) * 100m;
            if (variant.CompareAtPrice <= variant.SellingPrice) variant.CompareAtPrice = variant.SellingPrice + 500m;
        }
        if (variantsWithoutCompare.Count > 0) await db.SaveChangesAsync(ct);

        if (!await db.Tags.AnyAsync(ct))
        {
            var summerTag = new Tag
            {
                Name = "Summer Sale",
                Slug = "summer-sale",
                Description = "Special seasonal discounts on top summer tech essentials.",
                BadgeColor = "amber",
                SortOrder = 1,
                IsHidden = false
            };
            var winterTag = new Tag
            {
                Name = "Winter Fest",
                Slug = "winter-fest",
                Description = "Warm up your winter with premium audio and wearables.",
                BadgeColor = "blue",
                SortOrder = 2,
                IsHidden = false
            };
            var creatorTag = new Tag
            {
                Name = "Creator Essentials",
                Slug = "creator-essentials",
                Description = "Microphones, lights, and gear designed for content creators.",
                BadgeColor = "indigo",
                SortOrder = 3,
                IsHidden = false
            };
            var flashTag = new Tag
            {
                Name = "Flash Deal",
                Slug = "flash-deal",
                Description = "Limited time fast-selling deals with extra markdowns.",
                BadgeColor = "rose",
                SortOrder = 4,
                IsHidden = false
            };
            var b2bTag = new Tag
            {
                Name = "Clearance / B2B",
                Slug = "clearance-b2b",
                Description = "Internal wholesale & bulk inventory tag (hidden from customer store badges).",
                BadgeColor = "slate",
                SortOrder = 5,
                IsHidden = true
            };

            db.Tags.AddRange(summerTag, winterTag, creatorTag, flashTag, b2bTag);
            await db.SaveChangesAsync(ct);

            var products = await db.Products.Take(12).ToListAsync(ct);
            if (products.Count > 0)
            {
                var ptList = new List<ProductTag>();
                for (var i = 0; i < products.Count; i++)
                {
                    var p = products[i];
                    var assignedTag = (i % 4) switch
                    {
                        0 => summerTag,
                        1 => creatorTag,
                        2 => flashTag,
                        3 => winterTag,
                        _ => summerTag
                    };
                    ptList.Add(new ProductTag { ProductId = p.Id, TagId = assignedTag.Id });
                }
                db.ProductTags.AddRange(ptList);
                await db.SaveChangesAsync(ct);
            }
        }

        if (!await db.Collections.AnyAsync(ct))
        {
            var featuredProds = await db.Products.AsNoTracking()
                .Where(p => !p.IsDeleted)
                .OrderByDescending(p => p.IsFeatured)
                .ThenByDescending(p => p.CreatedAt)
                .Take(8)
                .Select(p => p.Id)
                .ToListAsync(ct);

            var featuredCollection = new Collection
            {
                Name = "Homepage Featured",
                Slug = "homepage-featured",
                InternalNotes = "Curated ordered products shown in the Featured Products section on the landing page.",
                Type = CollectionType.Manual,
                SortMode = CollectionSortOrder.ManualOrder,
                IsActive = true
            };
            db.Collections.Add(featuredCollection);
            await db.SaveChangesAsync(ct);

            for (int i = 0; i < featuredProds.Count; i++)
            {
                db.CollectionProducts.Add(new CollectionProduct
                {
                    CollectionId = featuredCollection.Id,
                    ProductId = featuredProds[i],
                    SortOrder = i
                });
            }

            if (!await db.HomepageSections.AnyAsync(s => s.CollectionId == featuredCollection.Id || s.Title == "Featured Products", ct))
            {
                db.HomepageSections.Add(new HomepageSection
                {
                    Title = "Featured Products",
                    Eyebrow = "HANDPICKED SPOTLIGHT",
                    CollectionId = featuredCollection.Id,
                    ViewAllHref = "/products",
                    SortOrder = 0,
                    IsActive = true,
                    ItemLimit = 8
                });
            }

            var summerTag = await db.Tags.FirstOrDefaultAsync(t => t.Slug == "summer-sale" && !t.IsDeleted, ct);
            var creatorCat = await db.Categories.FirstOrDefaultAsync(c => c.Slug == "creator-essentials" && !c.IsDeleted, ct);
            var audioCat = await db.Categories.FirstOrDefaultAsync(c => c.Slug == "audio" && !c.IsDeleted, ct);

            // Coupon/Internal rule-based collection (NO storefront page created)
            var ruleGroup1 = new CollectionRuleGroup
            {
                MatchOperator = CollectionRuleLogicalOp.And,
                Groups =
                [
                    new CollectionRuleGroup
                    {
                        MatchOperator = CollectionRuleLogicalOp.Or,
                        Rules =
                        [
                            new CollectionRuleCondition { Field = CollectionRuleField.Tag, Operator = CollectionRuleOperator.Equals, Value = summerTag?.Id.ToString() ?? "summer-sale" },
                            new CollectionRuleCondition { Field = CollectionRuleField.Category, Operator = CollectionRuleOperator.Equals, Value = creatorCat?.Id.ToString() ?? "creator-essentials" }
                        ]
                    }
                ],
                Rules =
                [
                    new CollectionRuleCondition { Field = CollectionRuleField.Stock, Operator = CollectionRuleOperator.GreaterThan, Value = "0" },
                    new CollectionRuleCondition { Field = CollectionRuleField.Price, Operator = CollectionRuleOperator.LessThan, Value = "3000" }
                ]
            };

            var creatorCouponCol = new Collection
            {
                Name = "Creator & Summer Picks Under ৳3,000",
                Slug = "creator-summer-under-3000",
                InternalNotes = "Dynamic rule-based group for coupons and internal promos (no storefront page).",
                Type = CollectionType.RuleBased,
                SortMode = CollectionSortOrder.PriceLowToHigh,
                RulesJson = CollectionRuleEvaluator.SerializeRules(ruleGroup1),
                IsActive = true
            };
            db.Collections.Add(creatorCouponCol);

            // Showcase collection WITH an optional Collection Page
            var audioRules = new CollectionRuleGroup
            {
                MatchOperator = CollectionRuleLogicalOp.And,
                Rules =
                [
                    new CollectionRuleCondition { Field = CollectionRuleField.Category, Operator = CollectionRuleOperator.Equals, Value = audioCat?.Id.ToString() ?? "audio" },
                    new CollectionRuleCondition { Field = CollectionRuleField.Stock, Operator = CollectionRuleOperator.GreaterThan, Value = "0" }
                ]
            };

            var audioCol = new Collection
            {
                Name = "In-Stock Studio Audio",
                Slug = "in-stock-studio-audio",
                InternalNotes = "Automated live collection paired with a public Collection Page.",
                Type = CollectionType.RuleBased,
                SortMode = CollectionSortOrder.FeaturedFirst,
                RulesJson = CollectionRuleEvaluator.SerializeRules(audioRules),
                IsActive = true
            };
            db.Collections.Add(audioCol);
            await db.SaveChangesAsync(ct);

            db.CollectionPages.Add(new CollectionPage
            {
                CollectionId = audioCol.Id,
                Title = "Studio Wireless Audio Showcase",
                Slug = "wireless-audio-showcase",
                Eyebrow = "IN STOCK · VERIFIED SOUND",
                Description = "Explore ANC wireless earbuds, neckbands, and studio headphones ready for fast dispatch across Bangladesh.",
                BannerImageUrl = "/jas-og-card.webp",
                ThemeColor = "indigo",
                IsPublished = true,
                ShowFilters = true,
                MetaTitle = "Studio Wireless Audio Showcase | JAS International",
                MetaDescription = "Shop in-stock studio audio gear, ANC TWS earbuds, and wireless headphones with official warranty."
            });

            await db.SaveChangesAsync(ct);
        }

        if (!await db.Campaigns.AnyAsync(ct))
        {
            var featuredCol = await db.Collections.FirstOrDefaultAsync(c => c.Slug == "homepage-featured" && !c.IsDeleted, ct);
            var audioCol = await db.Collections.FirstOrDefaultAsync(c => c.Slug == "in-stock-studio-audio" && !c.IsDeleted, ct);
            var under3kCol = await db.Collections.FirstOrDefaultAsync(c => c.Slug == "creator-summer-under-3000" && !c.IsDeleted, ct);

            var welcomeCoupon = await db.Coupons.FirstOrDefaultAsync(c => c.Code == "WELCOME200", ct);
            var save10Coupon = await db.Coupons.FirstOrDefaultAsync(c => c.Code == "SAVE10", ct);

            var summerTag = await db.Tags.FirstOrDefaultAsync(t => t.Slug == "summer-sale", ct);
            var creatorTag = await db.Tags.FirstOrDefaultAsync(t => t.Slug == "creator-essentials", ct);
            var flashTag = await db.Tags.FirstOrDefaultAsync(t => t.Slug == "flash-deal", ct);

            var sampleProducts = await db.Products.OrderBy(p => p.Id).Take(8).Select(p => p.Id).ToListAsync(ct);

            var mega1111 = new Campaign
            {
                Name = "11.11 Mega Tech Festival",
                Slug = "11-11-mega-festival",
                BanglaName = "১১.১১ মেগা টেক ফেস্টিভ্যাল",
                Eyebrow = "BIGGEST SALE OF THE YEAR",
                BadgeText = "11.11 DEAL",
                Description = "Flat 11% direct price markdowns plus extra flash deal overrides and stackable promo vouchers across top creator gear.",
                BannerImageUrl = "/jas-og-card.webp",
                MobileBannerImageUrl = "/jas-og-card.webp",
                StartDate = DateTimeOffset.UtcNow.AddDays(-1),
                EndDate = DateTimeOffset.UtcNow.AddDays(11),
                ShowCountdown = true,
                ThemeColor = "crimson",
                DiscountScenario = CampaignDiscountScenario.DirectAndCoupon,
                DefaultDiscountType = CampaignProductDiscountType.Percentage,
                DefaultDiscountValue = 11m,
                MaxDiscountAmount = 2500m,
                CouponId = welcomeCoupon?.Id,
                HighlightCouponCode = welcomeCoupon?.Code ?? "WELCOME200",
                CollectionId = featuredCol?.Id,
                TagId = summerTag?.Id,
                CuratedProductIds = sampleProducts.Take(6).ToList(),
                IsActive = true,
                SortOrder = 1,
                MetaTitle = "11.11 Mega Tech Festival - Jas International",
                MetaDescription = "11.11 flash deals and stackable discounts on genuine tech accessories across Bangladesh."
            };

            var creatorSale = new Campaign
            {
                Name = "Creator Audio Mega Sale",
                Slug = "creator-audio-mega-sale",
                BanglaName = "ক্রিয়েটর অডিও মেগা সেল",
                Eyebrow = "COUPON EXCLUSIVE",
                BadgeText = "AUDIO DEAL",
                Description = "Use promo coupon SAVE10 at checkout for 10% savings on studio microphones and wireless audio gear.",
                BannerImageUrl = "/jas-og-card.webp",
                MobileBannerImageUrl = "/jas-og-card.webp",
                StartDate = DateTimeOffset.UtcNow.AddDays(-3),
                EndDate = DateTimeOffset.UtcNow.AddDays(7),
                ShowCountdown = true,
                ThemeColor = "indigo",
                DiscountScenario = CampaignDiscountScenario.CouponOnly,
                CouponId = save10Coupon?.Id,
                HighlightCouponCode = save10Coupon?.Code ?? "SAVE10",
                CollectionId = audioCol?.Id,
                TagId = creatorTag?.Id,
                CuratedProductIds = sampleProducts.Skip(2).Take(6).ToList(),
                IsActive = true,
                SortOrder = 2,
                MetaTitle = "Creator Audio Mega Sale - Jas International",
                MetaDescription = "Equip your creative setup with studio-quality audio gear at unbeatable prices."
            };

            var flagshipShowcase = new Campaign
            {
                Name = "Flagship New Arrivals Showcase",
                Slug = "flagship-showcase",
                BanglaName = "ফ্ল্যাগশিপ নিউ অ্যারাইভাল",
                Eyebrow = "OFFICIAL LAUNCH SHOWCASE",
                BadgeText = "LAUNCH",
                Description = "Discover the latest official releases with 100% brand warranty and express nationwide dispatch.",
                BannerImageUrl = "/jas-og-card.webp",
                MobileBannerImageUrl = "/jas-og-card.webp",
                StartDate = DateTimeOffset.UtcNow,
                EndDate = DateTimeOffset.UtcNow.AddDays(14),
                ShowCountdown = false,
                ThemeColor = "navy",
                DiscountScenario = CampaignDiscountScenario.MarketingOnly,
                CollectionId = under3kCol?.Id,
                TagId = flashTag?.Id,
                CuratedProductIds = sampleProducts.Skip(4).Take(4).ToList(),
                IsActive = true,
                SortOrder = 3,
                MetaTitle = "Flagship New Arrivals Showcase - Jas International",
                MetaDescription = "Shop newly launched authentic smartwatches, audio gear, and creator accessories."
            };

            db.Campaigns.AddRange(mega1111, creatorSale, flagshipShowcase);
            await db.SaveChangesAsync(ct);

            if (sampleProducts.Count > 0)
            {
                db.CampaignProducts.Add(new CampaignProduct
                {
                    CampaignId = mega1111.Id,
                    ProductId = sampleProducts[0],
                    DiscountType = CampaignProductDiscountType.Percentage,
                    DiscountValue = 20m,
                    SortOrder = 1
                });
                if (sampleProducts.Count > 1)
                {
                    db.CampaignProducts.Add(new CampaignProduct
                    {
                        CampaignId = mega1111.Id,
                        ProductId = sampleProducts[1],
                        DiscountType = CampaignProductDiscountType.FixedDiscount,
                        DiscountValue = 300m,
                        SortOrder = 2
                    });
                }
                await db.SaveChangesAsync(ct);
            }
        }

        // Upgrade any existing placeholder images or outdated slides to authentic Gadget & Gear imagery
        var hasPlaceholders = await db.Products.AnyAsync(p => p.MainImageUrl != null && p.MainImageUrl.Contains("placehold.co"), ct);
        var hasOldSlides = await db.CarouselSlides.AnyAsync(s => s.Title != null && (s.Title.Contains("Your tech") || s.Title.Contains("Find your everyday") || s.Title.Contains("iPhone") || s.Title.Contains("Galaxy S25")), ct);
        if (hasPlaceholders || hasOldSlides)
        {
            var seedPath = Path.Combine(AppContext.BaseDirectory, "data", "JasTestSeedData.json");
            if (!File.Exists(seedPath))
            {
                seedPath = Path.Combine(Directory.GetCurrentDirectory(), "data", "JasTestSeedData.json");
            }
            if (File.Exists(seedPath))
            {
                var settings = new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };
                settings.Converters.Add(new JsonStringEnumConverter());
                var seedData = JsonSerializer.Deserialize<SeedData>(await File.ReadAllTextAsync(seedPath, ct), settings);
                if (seedData != null)
                {
                    if (hasPlaceholders)
                    {
                        var productMap = seedData.Products.ToDictionary(p => p.Id, p => p.MainImageUrl);
                        var productsToUpdate = await db.Products.Where(p => p.MainImageUrl.Contains("placehold.co")).ToListAsync(ct);
                        foreach (var p in productsToUpdate)
                        {
                            if (productMap.TryGetValue(p.Id, out var newUrl))
                            {
                                p.MainImageUrl = newUrl;
                            }
                        }

                        var imagesToUpdate = await db.ProductImages.Where(i => i.ImageUrl.Contains("placehold.co")).ToListAsync(ct);
                        var imgMap = seedData.ProductImages.ToDictionary(i => i.Id, i => i.ImageUrl);
                        foreach (var img in imagesToUpdate)
                        {
                            if (imgMap.TryGetValue(img.Id, out var newUrl))
                            {
                                img.ImageUrl = newUrl;
                            }
                            else if (productMap.TryGetValue(img.ProductId, out var fallbackUrl))
                            {
                                img.ImageUrl = fallbackUrl;
                            }
                        }
                    }

                    if (hasOldSlides && seedData.CarouselSlides.Count > 0)
                    {
                        var oldSlides = await db.CarouselSlides.ToListAsync(ct);
                        db.CarouselSlides.RemoveRange(oldSlides);
                        try
                    {
                        await db.SaveChangesAsync(ct);
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        // Concurrently updated by another process/test worker
                    }
                        db.CarouselSlides.AddRange(seedData.CarouselSlides);
                    }

                    try
                    {
                        await db.SaveChangesAsync(ct);
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        // Concurrently updated by another process/test worker
                    }
                }
            }
        }
    }

        public async Task MigrateLegacyPromotionsToCollectionsAsync(CancellationToken ct = default)
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var changed = false;

            if (await db.Products.AnyAsync(p => !p.IsDeleted, ct)
                && !await db.Collections.AnyAsync(c => c.Slug == "homepage-featured" && !c.IsDeleted, ct))
            {
                var featuredIds = await db.Products.AsNoTracking()
                    .Where(p => !p.IsDeleted)
                    .OrderByDescending(p => p.IsFeatured)
                    .ThenByDescending(p => p.CreatedAt)
                    .Take(8)
                    .Select(p => p.Id)
                    .ToListAsync(ct);

                var featuredCol = new Collection
                {
                    Name = "Homepage Featured",
                    Slug = "homepage-featured",
                    InternalNotes = "Curated ordered products shown on the landing page Featured Products section.",
                    Type = CollectionType.Manual,
                    SortMode = CollectionSortOrder.ManualOrder,
                    IsActive = true
                };
                db.Collections.Add(featuredCol);
                await db.SaveChangesAsync(ct);

                for (int i = 0; i < featuredIds.Count; i++)
                {
                    db.CollectionProducts.Add(new CollectionProduct
                    {
                        CollectionId = featuredCol.Id,
                        ProductId = featuredIds[i],
                        SortOrder = i
                    });
                }

                if (!await db.HomepageSections.AnyAsync(s => s.CollectionId == featuredCol.Id || s.Title == "Featured Products", ct))
                {
                    db.HomepageSections.Add(new HomepageSection
                    {
                        Title = "Featured Products",
                        Eyebrow = "HANDPICKED SPOTLIGHT",
                        CollectionId = featuredCol.Id,
                        ViewAllHref = "/products",
                        SortOrder = 0,
                        IsActive = true,
                        ItemLimit = 8
                    });
                }
                changed = true;
            }

            var legacyCoupons = await db.Coupons
                .Where(c => c.CollectionId == null)
                .ToListAsync(ct);

            foreach (var coupon in legacyCoupons)
            {
                bool hasLegacy = coupon.IncludedCategoryIds.Count > 0 ||
                                 coupon.ExcludedCategoryIds.Count > 0 ||
                                 coupon.IncludedBrandIds.Count > 0 ||
                                 coupon.ExcludedBrandIds.Count > 0 ||
                                 coupon.IncludedTagIds.Count > 0 ||
                                 coupon.ExcludedTagIds.Count > 0;
                if (!hasLegacy) continue;

                var root = new CollectionRuleGroup { MatchOperator = CollectionRuleLogicalOp.And };
                var incGroup = new CollectionRuleGroup { MatchOperator = CollectionRuleLogicalOp.Or };

                foreach (var id in coupon.IncludedCategoryIds)
                    incGroup.Rules.Add(new CollectionRuleCondition { Field = CollectionRuleField.Category, Operator = CollectionRuleOperator.Equals, Value = id.ToString() });
                foreach (var id in coupon.IncludedBrandIds)
                    incGroup.Rules.Add(new CollectionRuleCondition { Field = CollectionRuleField.Brand, Operator = CollectionRuleOperator.Equals, Value = id.ToString() });
                foreach (var id in coupon.IncludedTagIds)
                    incGroup.Rules.Add(new CollectionRuleCondition { Field = CollectionRuleField.Tag, Operator = CollectionRuleOperator.Equals, Value = id.ToString() });

                if (incGroup.Rules.Count > 0) root.Groups.Add(incGroup);

                foreach (var id in coupon.ExcludedCategoryIds)
                    root.Rules.Add(new CollectionRuleCondition { Field = CollectionRuleField.Category, Operator = CollectionRuleOperator.NotEquals, Value = id.ToString() });
                foreach (var id in coupon.ExcludedBrandIds)
                    root.Rules.Add(new CollectionRuleCondition { Field = CollectionRuleField.Brand, Operator = CollectionRuleOperator.NotEquals, Value = id.ToString() });
                foreach (var id in coupon.ExcludedTagIds)
                    root.Rules.Add(new CollectionRuleCondition { Field = CollectionRuleField.Tag, Operator = CollectionRuleOperator.NotEquals, Value = id.ToString() });

                var colSlug = SlugAndSkuGenerator.GenerateSlug($"coupon-{coupon.Code}");
                var existingCol = await db.Collections.FirstOrDefaultAsync(c => c.Slug == colSlug && !c.IsDeleted, ct);
                if (existingCol == null)
                {
                    existingCol = new Collection
                    {
                        Name = $"Coupon Target: {coupon.Code}",
                        Slug = colSlug,
                        InternalNotes = "Auto-migrated from legacy coupon rules.",
                        Type = CollectionType.RuleBased,
                        SortMode = CollectionSortOrder.Newest,
                        RulesJson = CollectionRuleEvaluator.SerializeRules(root),
                        IsActive = true
                    };
                    db.Collections.Add(existingCol);
                    await db.SaveChangesAsync(ct);
                }

                coupon.CollectionId = existingCol.Id;
                changed = true;
            }

            var legacyCampaigns = await db.Campaigns
                .Where(c => c.CollectionId == null)
                .ToListAsync(ct);

            foreach (var campaign in legacyCampaigns)
            {
                if (!campaign.TagId.HasValue && campaign.CuratedProductIds.Count == 0) continue;

                var colSlug = SlugAndSkuGenerator.GenerateSlug($"campaign-{campaign.Slug}");
                var existingCol = await db.Collections.FirstOrDefaultAsync(c => c.Slug == colSlug && !c.IsDeleted, ct);
                if (existingCol == null)
                {
                    if (campaign.TagId.HasValue && campaign.CuratedProductIds.Count == 0)
                    {
                        var rules = new CollectionRuleGroup
                        {
                            MatchOperator = CollectionRuleLogicalOp.And,
                            Rules = [new CollectionRuleCondition { Field = CollectionRuleField.Tag, Operator = CollectionRuleOperator.Equals, Value = campaign.TagId.Value.ToString() }]
                        };
                        existingCol = new Collection
                        {
                            Name = $"Campaign: {campaign.Name}",
                            Slug = colSlug,
                            Type = CollectionType.RuleBased,
                            SortMode = CollectionSortOrder.FeaturedFirst,
                            RulesJson = CollectionRuleEvaluator.SerializeRules(rules),
                            IsActive = true
                        };
                        db.Collections.Add(existingCol);
                        await db.SaveChangesAsync(ct);
                    }
                    else
                    {
                        var ids = campaign.CuratedProductIds.Distinct().ToList();
                        if (campaign.TagId.HasValue)
                        {
                            var tagged = await db.ProductTags.Where(pt => pt.TagId == campaign.TagId.Value).Select(pt => pt.ProductId).ToListAsync(ct);
                            ids = ids.Concat(tagged).Distinct().ToList();
                        }

                        existingCol = new Collection
                        {
                            Name = $"Campaign: {campaign.Name}",
                            Slug = colSlug,
                            Type = CollectionType.Manual,
                            SortMode = CollectionSortOrder.ManualOrder,
                            IsActive = true
                        };
                        db.Collections.Add(existingCol);
                        await db.SaveChangesAsync(ct);

                        for (int i = 0; i < ids.Count; i++)
                        {
                            db.CollectionProducts.Add(new CollectionProduct
                            {
                                CollectionId = existingCol.Id,
                                ProductId = ids[i],
                                SortOrder = i
                            });
                        }
                    }
                }

                campaign.CollectionId = existingCol.Id;
                changed = true;
            }

            if (changed)
            {
                await db.SaveChangesAsync(ct);
            }
        }
    }

    private sealed class SeedData
    {
        public List<AttributeDefinition> AttributeDefinitions { get; set; } = [];
        public List<AttributeOption> AttributeOptions { get; set; } = [];
        public List<Category> Categories { get; set; } = [];
        public List<CategoryPlacement> CategoryPlacements { get; set; } = [];
        public List<ProductAttributeDefinition> ProductAttributeDefinitions { get; set; } = [];
        public List<ProductAttributeOption> ProductAttributeOptions { get; set; } = [];
        public List<Product> Products { get; set; } = [];
        public List<ProductImage> ProductImages { get; set; } = [];
        public List<ProductVariant> ProductVariants { get; set; } = [];
        public List<ProductVariantOption> ProductVariantOptions { get; set; } = [];
        public List<InventoryItem> InventoryItems { get; set; } = [];
        public List<InventoryTransaction> InventoryTransactions { get; set; } = [];
        public List<SeedUser> Users { get; set; } = [];
        public List<DeliveryAddress> DeliveryAddresses { get; set; } = [];
        public List<Cart> Carts { get; set; } = [];
        public List<CartItem> CartItems { get; set; } = [];
        public List<Order> Orders { get; set; } = [];
        public List<OrderItem> OrderItems { get; set; } = [];
        public List<Payment> Payments { get; set; } = [];
        public List<CarouselSlide> CarouselSlides { get; set; } = [];
    }

    private sealed record SeedUser(int Id, string Email, string? PhoneNumber, string Password);
}
