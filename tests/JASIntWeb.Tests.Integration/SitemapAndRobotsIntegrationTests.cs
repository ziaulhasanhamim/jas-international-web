using System.Net;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration;

public class SitemapAndRobotsIntegrationTests : JasIntegrationTestBase
{

    [Test]
    public async Task GetSitemapXml_ReturnsOkWithXmlContent()
    {
        var client = Factory.CreateClient();
        var response = await client.GetAsync("/sitemap.xml");

        await ((int)response.StatusCode).Should().BeEqualTo(200);
        await response.Content.Headers.ContentType!.MediaType.Should().BeEqualTo("application/xml");

        var content = await response.Content.ReadAsStringAsync();
        await content.Should().Contain("<sitemapindex");
        await content.Should().Contain("sitemap-products.xml");
        await content.Should().Contain("sitemap-categories.xml");

        var productsSitemapResp = await client.GetAsync("/sitemap-products.xml");
        await ((int)productsSitemapResp.StatusCode).Should().BeEqualTo(200);
        var productsContent = await productsSitemapResp.Content.ReadAsStringAsync();
        await productsContent.Should().Contain("<urlset");
        await productsContent.Should().Contain("/product/");

        var categoriesSitemapResp = await client.GetAsync("/sitemap-categories.xml");
        await ((int)categoriesSitemapResp.StatusCode).Should().BeEqualTo(200);
        var categoriesContent = await categoriesSitemapResp.Content.ReadAsStringAsync();
        await categoriesContent.Should().Contain("<urlset");
        await categoriesContent.Should().Contain("/category/");

        var guidesSitemapResp = await client.GetAsync("/sitemap-guides.xml");
        await ((int)guidesSitemapResp.StatusCode).Should().BeEqualTo(200);
        var guidesContent = await guidesSitemapResp.Content.ReadAsStringAsync();
        await guidesContent.Should().Contain("<urlset");
        await guidesContent.Should().Contain("<url>");
        await guidesContent.Should().Contain("/guides");
    }

    [Test]
    public async Task GetRobotsTxt_ReturnsOkWithDisallowAdminAndSitemap()
    {
        var client = Factory.CreateClient();
        var response = await client.GetAsync("/robots.txt");

        await ((int)response.StatusCode).Should().BeEqualTo(200);
        var content = await response.Content.ReadAsStringAsync();
        await content.Should().Contain("User-agent: *");
        await content.Should().Contain("Disallow: /admin/");
        await content.Should().Contain("Disallow: /checkout");
        await content.Should().Contain("Sitemap:");
    }

    [Test]
    public async Task GetHealth_ReturnsOkWithHealthyStatus()
    {
        var client = Factory.CreateClient();
        var response = await client.GetAsync("/health");

        await ((int)response.StatusCode).Should().BeEqualTo(200);
        var content = await response.Content.ReadAsStringAsync();
        await content.Should().Contain("\"status\":\"healthy\"");
    }

    [Test]
    public async Task HeadHealth_ReturnsOkWithoutBody()
    {
        var client = Factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Head, "/health");
        var response = await client.SendAsync(request);

        // Uptime monitors (e.g. Better Uptime, UptimeRobot, Pingdom) use HEAD by default
        await ((int)response.StatusCode).Should().BeEqualTo(200);
    }

    [Test]
    public async Task GetProductDetails_OraimoHeadPhone_ReturnsOk()
    {
        var client = Factory.CreateClient();
        var response = await client.GetAsync("/product/oraimo-boompop2-ohp-610-head-phone");
        var body = await response.Content.ReadAsStringAsync();
        await ((int)response.StatusCode).Should().BeEqualTo(200);
        await body.Should().NotContain("unhandled exception");
        await body.Should().Contain("oraimo BoomPop2");
    }

    [Test]
    public async Task GetProductsListing_ReturnsOk()
    {
        var client = Factory.CreateClient();
        var response = await client.GetAsync("/products");
        var body = await response.Content.ReadAsStringAsync();
        await ((int)response.StatusCode).Should().BeEqualTo(200);
        await body.Should().NotContain("unhandled exception");
    }

    [Test]
    public async Task GetCategoryPage_UnknownSlug_Returns404()
    {
        using var client = Factory.CreateClient();
        using var response = await client.GetAsync("/category/missing-category");
        await response.StatusCode.Should().BeEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task GetCategoryPage_KnownSlugIgnoringCase_UsesCanonicalCategoryAndShowsProducts()
    {
        using var client = Factory.CreateClient();
        using var response = await client.GetAsync("/category/AUDIO");
        var body = await response.Content.ReadAsStringAsync();

        await response.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        await body.Should().Contain("<link rel=\"canonical\" href=\"https://www.jasinternational.com.bd/category/audio\"");
        await body.Should().Contain("/product/oraimo-boompop2-ohp-610-head-phone");
    }

    [Test]
    public async Task GetProductsSitemap_OmitsProductsWithoutAnActiveVariant()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JASIntWeb.Persistence.AppDbContext>();
        db.Products.Add(new Product
        {
            Name = "Catalog item without a variant",
            Slug = "catalog-item-without-a-variant",
            Details = "",
            MainImageUrl = "/jas-logo.png",
            CategoryId = 2
        });
        await db.SaveChangesAsync();
        var outputCache = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.OutputCaching.IOutputCacheStore>();
        await outputCache.EvictByTagAsync("seo", default);

        using var client = Factory.CreateClient();
        using var response = await client.GetAsync("/sitemap-products.xml");
        var xml = await response.Content.ReadAsStringAsync();

        await response.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        await xml.Should().Contain("/product/oraimo-boompop2-ohp-610-head-phone");
        await xml.Should().NotContain("/product/catalog-item-without-a-variant");
    }

    [Test]
    public async Task GetBrandPage_Apple_ReturnsOk()
    {
        var client = Factory.CreateClient();
        var response = await client.GetAsync("/brand/apple");
        var body = await response.Content.ReadAsStringAsync();
        await ((int)response.StatusCode).Should().BeEqualTo(200);
        await body.Should().NotContain("unhandled exception");
    }

    [Test]
    public async Task GetAllStorefrontPages_ReturnOkWithoutExceptions()
    {
        var client = Factory.CreateClient();
        string[] publicRoutes =
        [
            "/",
            "/products",
            "/cart",
            "/wishlist",
            "/about",
            "/contact",
            "/faq",
            "/terms",
            "/privacy",
            "/warranty-returns",
            "/showroom",
            "/track-order",
            "/guides"
        ];

        foreach (var route in publicRoutes)
        {
            var response = await client.GetAsync(route);
            var body = await response.Content.ReadAsStringAsync();
            await ((int)response.StatusCode).Should().BeEqualTo(200);
            await body.Should().NotContain("unhandled exception");
        }
    }

    [Test]
    public async Task VisitorAnalyticsService_PostgresQueries_ExecuteWithoutErrors()
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<JASIntWeb.Persistence.AppDbContext>();
        var svc = scope.ServiceProvider.GetRequiredService<JASIntWeb.Services.Analytics.IVisitorAnalyticsService>();

        db.VisitorLogs.Add(new JASIntWeb.Persistence.Entities.VisitorLog
        {
            VisitorId = "test-vid-1",
            SessionId = "test-sid-1",
            Path = "/product/sample-1",
            Title = "Sample Product",
            City = "Khulna",
            Country = "Bangladesh",
            DeviceType = "Mobile",
            Browser = "Chrome",
            OperatingSystem = "Android",
            ReferrerDomain = "google.com",
            UtmCampaign = "spring_sale",
            UtmSource = "facebook",
            UtmMedium = "cpc",
            Timestamp = DateTimeOffset.UtcNow
        });
        db.VisitorLogs.Add(new JASIntWeb.Persistence.Entities.VisitorLog
        {
            VisitorId = "test-vid-2",
            SessionId = "test-sid-2",
            Path = "/cart",
            Title = "Shopping Cart",
            City = "Dhaka",
            Country = "Bangladesh",
            DeviceType = "Desktop",
            Browser = "Firefox",
            OperatingSystem = "Windows",
            Timestamp = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();

        // 1. Normal period
        var dataToday = await svc.GetDashboardDataAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow);
        await dataToday.Should().NotBeNull();
        await dataToday.Summary.TotalPageviews.Should().BeGreaterThanOrEqualTo(2);

        // 2. All time (DateTimeOffset.MinValue / MaxValue check)
        var dataAll = await svc.GetDashboardDataAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
        await dataAll.Should().NotBeNull();

        // 3. Live count & recent
        var live = await svc.GetLiveVisitorCountAsync();
        await live.Should().BeGreaterThanOrEqualTo(1);

        var recent = await svc.GetRecentActivityAsync(10);
        await recent.Should().NotBeEmpty();
    }

    [Test]
    public async Task HomePage_IsStaticSSR_HasNoInteractiveBlazorMarkers()
    {
        var client = Factory.CreateClient();
        var response = await client.GetAsync("/");
        var body = await response.Content.ReadAsStringAsync();

        await ((int)response.StatusCode).Should().BeEqualTo(200);
        await body.Should().NotContain("unhandled exception");
        // Verify no interactive Server/WASM blazor markers on homepage
        await body.Should().NotContain("<!--blazor:{\"type\":\"server\"");
        await body.Should().NotContain("<!--blazor:{\"type\":\"webassembly\"");
        // Verify cart badge with data-cart-count and Buy Now button
        await body.Should().Contain("data-cart-count");
        await body.Should().Contain("data-buy-now");
    }

    [Test]
    public async Task BrandPage_HasIndexableSeoMetadataAndCatalogLinksPointToBrandRoute()
    {
        var client = Factory.CreateClient();

        var brandHtml = await client.GetStringAsync("/brand/apple");
        await brandHtml.Should().Contain("name=\"robots\" content=\"index,follow\"");
        await brandHtml.Should().Contain("rel=\"canonical\" href=\"https://www.jasinternational.com.bd/brand/apple\"");
        await brandHtml.Should().Contain("Products &amp; Price in Bangladesh");

        var filteredBrandHtml = await client.GetStringAsync("/brand/apple?sort=price-low");
        await filteredBrandHtml.Should().Contain("name=\"robots\" content=\"noindex,follow\"");
        await filteredBrandHtml.Should().Contain("rel=\"canonical\" href=\"https://www.jasinternational.com.bd/brand/apple\"");

        var productsHtml = await client.GetStringAsync("/products");
        await productsHtml.Should().Contain("href=\"/brand/apple\"");
        await productsHtml.Should().NotContain("href=\"/products?brand=apple\"");
    }

    [Test]
    public async Task ProductsBrandFilter_StandaloneRedirectsPermanently_WhileCombinedFiltersStayNoindex()
    {
        var noRedirectClient = Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var standaloneResp = await noRedirectClient.GetAsync("/products?brand=apple");
        await ((int)standaloneResp.StatusCode).Should().BeEqualTo(301);
        await (standaloneResp.Headers.Location?.ToString() ?? string.Empty).Should().BeEqualTo("/brand/apple");

        var combinedResp = await noRedirectClient.GetAsync("/category/audio?brand=apple");
        await ((int)combinedResp.StatusCode).Should().BeEqualTo(200);
        var combinedHtml = await combinedResp.Content.ReadAsStringAsync();
        await combinedHtml.Should().Contain("name=\"robots\" content=\"noindex,follow\"");
    }

    [Test]
    public async Task PagesSitemap_IncludesOffers_AndUtilityPagesAreNoindex_AndProductJsonLdHasShipping()
    {
        var client = Factory.CreateClient();

        var pagesSitemap = await client.GetStringAsync("/sitemap-pages.xml");
        await pagesSitemap.Should().Contain("https://www.jasinternational.com.bd/offers");

        var productHtml = await client.GetStringAsync("/product/oraimo-boompop2-ohp-610-head-phone");
        await productHtml.Should().Contain("\"shippingDetails\"");

        foreach (var path in new[] { "/cart", "/wishlist", "/track-order" })
        {
            var html = await client.GetStringAsync(path);
            await html.Should().Contain("noindex,nofollow");
        }
    }
}
