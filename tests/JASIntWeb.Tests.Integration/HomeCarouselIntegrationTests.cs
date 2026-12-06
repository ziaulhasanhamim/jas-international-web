using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration;

public class HomeCarouselIntegrationTests : JasIntegrationTestBase
{
    [Test]
    public async Task Homepage_EditorialSlides_RenderCopyLinksAndSafeInactiveState()
    {
        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.CarouselSlides.RemoveRange(db.CarouselSlides);
            db.CarouselSlides.AddRange(
                new CarouselSlide { Title = "Your next pair of earbuds.", Eyebrow = "Audio", Copy = "Something for the daily commute.", ImageUrl = "/images/home/audio-editorial.webp", ImageAlt = "Black earbuds on a desk", LinkUrl = "/category/audio", LinkText = "Shop audio", IsActive = true, SortOrder = 0 },
                new CarouselSlide { Title = "Chargers that fit your setup.", ImageUrl = "/images/home/charging-editorial.webp", ImageAlt = "USB-C charger", LinkUrl = "/category/chargers-power-banks", IsActive = true, SortOrder = 1 });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<CatalogService>().InvalidateSlidesCacheAsync();
        }
        using var client = AnonymousClient;
        var html = await client.GetStringAsync("/");
        await html.Should().Contain("Your next pair of earbuds.");
        await html.Should().Contain("Something for the daily commute.");
        await html.Should().Contain("Shop audio");
        await html.Should().Contain("href=\"/category/audio\"");
        await html.Should().Contain("data-carousel-pause");
        await html.Should().Contain("aria-label=\"Pause slideshow\"");
        await html.Should().Contain("aria-hidden=\"true\" inert");
        await html.Should().Contain("fetchpriority=\"high\"");
        await html.Should().Contain("aria-current=\"true\"");
    }
    [Test]
    public async Task Homepage_ConfiguredFeaturedSection_AppearsBeforeNewArrivals()
    {
        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.HomepageSections.RemoveRange(db.HomepageSections);
            db.HomepageSections.AddRange(
                new HomepageSection { Title = "Featured Products", SortOrder = -5 },
                new HomepageSection { Title = "New arrivals", SortOrder = 0 });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<CatalogService>().InvalidateAllAsync();
        }
        using var client = AnonymousClient;
        var html = await client.GetStringAsync("/");
        var featured = html.IndexOf(">Featured Products</h2>", StringComparison.Ordinal);
        var arrivals = html.IndexOf(">New arrivals</h2>", StringComparison.Ordinal);
        await (featured >= 0 && arrivals > featured).Should().BeTrue();
    }

    [Test]
    public async Task Carousel_FullWidthLayout_PersistsAndRendersWithoutTextColumn()
    {
        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.CarouselSlides.RemoveRange(db.CarouselSlides);
            await db.SaveChangesAsync();
            var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
            var input = new JASIntWeb.Client.Dtos.SlideEditForm
            {
                Title = "Artwork title kept for editing", Copy = "Copy kept for switching back",
                Image = "/jas-og-card.webp", Alt = "Full campaign artwork", Link = "/products", Active = true
            };
            await admin.SaveSlideAsync(input);
            var catalog = scope.ServiceProvider.GetRequiredService<CatalogService>();
            var before = (await catalog.SlidesAsync()).Single();
            await before.IsFullWidth.Should().BeFalse();
            input.Id = before.Id;
            input.IsFullWidth = true;
            await admin.SaveSlideAsync(input);
            var after = (await catalog.SlidesAsync()).Single();
            await after.IsFullWidth.Should().BeTrue();
            await after.Title.Should().BeEqualTo(input.Title);
            db.ChangeTracker.Clear();
            await (await db.CarouselSlides.FindAsync(input.Id))!.IsFullWidth.Should().BeTrue();
        }
        using var client = AnonymousClient;
        var html = await client.GetStringAsync("/");
        await html.Should().Contain("home-carousel-banner");
        await html.Should().Contain("home-carousel-full");
        await html.Should().Contain("Full campaign artwork</a>");
        await html.Should().NotContain("home-carousel-copy");
        await html.Should().NotContain("Artwork title kept for editing</h2>");
        using var adminClient = AdminClient;
        var editor = await adminClient.GetStringAsync("/admin/carousel/new");
        await editor.Should().Contain("Full-width banner");
        await editor.Should().Contain("name=\"Input.IsFullWidth\"");
    }

}
