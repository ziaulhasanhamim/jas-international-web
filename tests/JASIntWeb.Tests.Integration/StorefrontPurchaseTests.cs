using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using JASIntWeb.Client.Dtos;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
namespace JASIntWeb.Tests.Integration;

public class StorefrontPurchaseTests : JasIntegrationTestBase
{
    [Test]
    public async Task ConfiguredProductCard_BuysDefaultVariantAndRedirectsToCart()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var attribute = new AttributeDefinition { Name = "Color", Code = "color" };
        db.AttributeDefinitions.Add(attribute); await db.SaveChangesAsync();
        db.ProductAttributeDefinitions.Add(new() { ProductId = 1, AttributeDefinitionId = attribute.Id, IsRequired = false });
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<CatalogService>().InvalidateAllAsync();
        using var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var html = await client.GetStringAsync("/products");
        var card = Regex.Matches(html, "<article\\b[\\s\\S]*?</article>").Single(match => match.Value.Contains("data-wishlist-toggle=\"1\"")).Value;
        await card.Contains("data-buy-now").Should().BeTrue();
        await card.Contains("data-scroll-top").Should().BeTrue();
        await card.Contains("data-variant-id=\"1\"").Should().BeTrue();
        await card.Contains("Choose options").Should().BeFalse();
        await card.Contains("action=\"/cart/buy-now\"").Should().BeFalse();

        var formMatch = Regex.Match(card, "<form\\b[\\s\\S]*?</form>");
        await formMatch.Success.Should().BeTrue();

        var fields = new Dictionary<string, string>();
        foreach (Match input in Regex.Matches(formMatch.Value, "<input[^>]*>"))
        {
            var fieldName = Regex.Match(input.Value, "name=\"([^\"]+)\"").Groups[1].Value;
            var value = Regex.Match(input.Value, "value=\"([^\"]*)\"").Groups[1].Value;
            if (fieldName.Length > 0) fields[fieldName] = WebUtility.HtmlDecode(value);
        }
        await fields.ContainsKey("_handler").Should().BeTrue();
        await fields["_handler"].Should().StartWith("buy-now-");

        var ssrPost = await client.PostAsync("/products", new FormUrlEncodedContent(fields));
        await ssrPost.StatusCode.Should().BeEqualTo(HttpStatusCode.Redirect);
        var redirectPath = ssrPost.Headers.Location!.IsAbsoluteUri
            ? ssrPost.Headers.Location.AbsolutePath
            : ssrPost.Headers.Location.ToString();
        await redirectPath.Should().BeEqualTo("/cart");
        var cart = (await client.GetFromJsonAsync<CartDto>("/api/cart"))!;
        await cart.Items.Single().VariantId.Should().BeEqualTo(1);
        await cart.Items.Single().Quantity.Should().BeEqualTo(1);

        var cartHtml = await client.GetStringAsync("/cart");
        await cartHtml.Should().Contain("data-cart-qty=\"inc\"");
        await cartHtml.Should().Contain("data-variant-id=\"1\"");
        await cartHtml.Should().Contain("data-no-nav-indicator");
        await cartHtml.Should().Contain("form-submit-spinner");
        await cartHtml.Should().NotContain("Your cart is empty");

        // Increment quantity via Cart page SSR stepper form handler -> PRG redirect to /cart
        var qtyFormMatch = Regex.Matches(cartHtml, "<form\\b[\\s\\S]*?</form>")
            .FirstOrDefault(m => m.Value.Contains("value=\"cart-qty-1\""));
        await (qtyFormMatch is not null).Should().BeTrue();
        var qtyFields = new Dictionary<string, string>();
        foreach (Match input in Regex.Matches(qtyFormMatch!.Value, "<input[^>]*>"))
        {
            var fieldName = Regex.Match(input.Value, "name=\"([^\"]+)\"").Groups[1].Value;
            var value = Regex.Match(input.Value, "value=\"([^\"]*)\"").Groups[1].Value;
            if (fieldName.Length > 0) qtyFields[fieldName] = WebUtility.HtmlDecode(value);
        }
        qtyFields["targetQuantity"] = "2";
        var incRes = await client.PostAsync("/cart", new FormUrlEncodedContent(qtyFields));
        await incRes.StatusCode.Should().BeEqualTo(HttpStatusCode.Redirect);

        var updatedCartHtml = await client.GetStringAsync("/cart");
        await updatedCartHtml.Should().Contain("2 items");
        var cartAfterInc = (await client.GetFromJsonAsync<CartDto>("/api/cart"))!;
        await cartAfterInc.Items.Single().Quantity.Should().BeEqualTo(2);

        // Remove item via Cart page SSR remove form handler -> PRG redirect to empty /cart
        var removeFormMatch = Regex.Matches(updatedCartHtml, "<form\\b[\\s\\S]*?</form>")
            .FirstOrDefault(m => m.Value.Contains("value=\"cart-remove-1\""));
        await (removeFormMatch is not null).Should().BeTrue();
        var removeFields = new Dictionary<string, string>();
        foreach (Match input in Regex.Matches(removeFormMatch!.Value, "<input[^>]*>"))
        {
            var fieldName = Regex.Match(input.Value, "name=\"([^\"]+)\"").Groups[1].Value;
            var value = Regex.Match(input.Value, "value=\"([^\"]*)\"").Groups[1].Value;
            if (fieldName.Length > 0) removeFields[fieldName] = WebUtility.HtmlDecode(value);
        }
        var removeRes = await client.PostAsync("/cart", new FormUrlEncodedContent(removeFields));
        await removeRes.StatusCode.Should().BeEqualTo(HttpStatusCode.Redirect);

        var emptyCartHtml = await client.GetStringAsync("/cart");
        await emptyCartHtml.Should().Contain("Your cart is empty");
    }

    [Test]
    public async Task RelatedProducts_ExcludeCurrentBeforeLimitAndRenderBesideSpecifications()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var current = await db.Products.Include(p => p.Category).SingleAsync(p => p.Id == 1);
        var other = await db.Products.SingleAsync(p => p.Id == 2);
        other.CategoryId = current.CategoryId;
        for (var i = 0; i < 5; i++)
        {
            db.Products.Add(new() { Name = "Related " + i, Slug = "related-" + i, CategoryId = current.CategoryId, Details = "Related fixture", MainImageUrl = "/jas-logo.png",
                ProductVariants = [new() { SKU = "RELATED-" + i, SellingPrice = 100 + i, IsActive = true, IsDefault = true }] });
        }
        db.Products.Add(new() { Name = "Hidden related", Slug = "hidden-related", CategoryId = current.CategoryId, Details = "Hidden", MainImageUrl = "/jas-logo.png", IsDeleted = true,
            ProductVariants = [new() { SKU = "HIDDEN-RELATED", SellingPrice = 100, IsActive = true }] });
        await db.SaveChangesAsync();
        var catalog = scope.ServiceProvider.GetRequiredService<CatalogService>();
        await catalog.InvalidateAllAsync();
        var related = await catalog.RelatedProductsAsync(current.Category!.Slug, current.Id);
        await related.Count.Should().BeEqualTo(4);
        await related.Any(p => p.Id == current.Id || p.Slug == "hidden-related").Should().BeFalse();
        await related.All(p => p.Category == current.Category!.Name).Should().BeTrue();
        var first = related[0];
        var variant = await db.ProductVariants.SingleAsync(v => v.Id == first.DefaultVariantId);
        variant.SellingPrice = 750;
        variant.CompareAtPrice = 900;
        await db.SaveChangesAsync();
        var updatedCard = (await catalog.RelatedProductsAsync(current.Category!.Slug, current.Id)).Single(p => p.Id == first.Id);
        await updatedCard.Price.Should().BeEqualTo(750m);
        await updatedCard.OriginalPrice.Should().BeEqualTo(900m);
        using var client = AnonymousClient;
        var html = await client.GetStringAsync("/product/" + current.Slug);
        var details = html.IndexOf("Detailed Specifications", StringComparison.Ordinal);
        var recommendations = html.IndexOf("id=\"related-products-title\"", StringComparison.Ordinal);
        var reviews = html.IndexOf("Customer Ratings", StringComparison.Ordinal);
        await (details >= 0 && recommendations > details && reviews > recommendations).Should().BeTrue();
        await Regex.Matches(html, "id=\"related-products-title\"").Count.Should().BeEqualTo(1);
        await html[recommendations..reviews].Contains($"href=\"/category/{current.Category!.Slug}\"").Should().BeTrue();
    }
}
