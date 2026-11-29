using JASIntWeb.Tests.Integration.Infrastructure;

namespace JASIntWeb.Tests.Integration;

public class AdminPaginationIntegrationTests : JasIntegrationTestBase
{
    [Test]
    public async Task GetAdminPages_WithPaginationParams_AllReturnSuccess()
    {
        var endpoints = new[]
        {
            "/admin/categories?page=2",
            "/admin/products?page=2",
            "/admin/orders?page=2",
            "/admin/reviews?page=2",
            "/admin/featured-products?page=2",
            "/admin/brands?page=2",
            "/admin/inventory?page=2",
            "/admin/users?page=2",
            "/admin/coupons?page=2",
            "/admin/attributes?page=2",
            "/admin/marketing/abandoned-carts?page=2",
            "/admin/carousel"
        };

        foreach (var endpoint in endpoints)
        {
            var response = await AdminClient.GetAsync(endpoint);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                throw new Exception($"Endpoint {endpoint} failed with HTTP {(int)response.StatusCode}: {body}");
            }
            await response.IsSuccessStatusCode.Should().BeTrue();
        }
    }

    [Test]
    public async Task GetAdminProducts_SortsByIdAscendingByDefault()
    {
        var html = await AdminClient.GetStringAsync("/admin/products");
        await html.Should().Contain("data-debounce-submit=\"350\"");
        await html.Should().Contain("data-permanent");
        var idMatches = System.Text.RegularExpressions.Regex.Matches(html, @"<td[^>]*>#(\d+)</td>");
        var ids = idMatches.Select(m => int.Parse(m.Groups[1].Value)).ToList();
        await (ids.Count >= 2).Should().BeTrue();
        await ids.SequenceEqual(ids.OrderBy(id => id)).Should().BeTrue();

        var productsHtml = await AnonymousClient.GetStringAsync("/products");
        await productsHtml.Should().Contain("class=\"grid grid-cols-2");
    }
}
