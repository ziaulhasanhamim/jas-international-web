using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration;

public class CampaignIntegrationTests : JasIntegrationTestBase
{
    [Test]
    public async Task CampaignService_AndStorefrontHub_ReturnsActiveCampaigns()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var campaignSvc = scope.ServiceProvider.GetRequiredService<CampaignService>();

        // 1. Create a Tag
        var tag = new Tag
        {
            Name = "Winter Fest Deals",
            Slug = "winter-fest-deals",
            BadgeColor = "emerald",
            IsHidden = false
        };
        db.Tags.Add(tag);
        await db.SaveChangesAsync();

        // 2. Create Category and Product
        var cat = new Category { Name = "Campaign Category", Slug = "campaign-cat" };
        db.Categories.Add(cat);
        await db.SaveChangesAsync();

        var prod = new Product { Name = "Winter Special Camera", Slug = "winter-special-camera", Details = "", CategoryId = cat.Id, MainImageUrl = "" };
        var variant = new ProductVariant { SKU = "WTR-CAM-01", SellingPrice = 5000m, IsDefault = true, Product = prod };
        prod.ProductVariants.Add(variant);
        db.Products.Add(prod);
        await db.SaveChangesAsync();

        // Tag the product
        db.ProductTags.Add(new ProductTag { ProductId = prod.Id, TagId = tag.Id });

        // 3. Create Campaign
        var campaign = new Campaign
        {
            Name = "Winter Mega Sale 2026",
            Slug = "winter-mega-sale-2026",
            BanglaName = "শীতকালীন মেগা সেল",
            Eyebrow = "FESTIVAL SALE · UP TO 40% OFF",
            Description = "Exclusive discounts on winter gadgets and creator equipment.",
            StartDate = DateTimeOffset.UtcNow.AddDays(-1),
            EndDate = DateTimeOffset.UtcNow.AddDays(7),
            ShowCountdown = true,
            ThemeColor = "emerald",
            HighlightCouponCode = "WINTER26",
            TagId = tag.Id,
            IsActive = true
        };
        db.Campaigns.Add(campaign);
        await db.SaveChangesAsync();

        await campaignSvc.InvalidateCacheAsync(campaign.Slug);

        // 4. Test Service queries
        var active = await campaignSvc.GetActiveCampaignsAsync();
        await active.Any(c => c.Slug == "winter-mega-sale-2026").Should().BeTrue();

        var details = await campaignSvc.GetCampaignBySlugAsync("winter-mega-sale-2026");
        await details.Should().NotBeNull();
        await details!.Name.Should().BeEqualTo("Winter Mega Sale 2026");
        await details.HighlightCouponCode.Should().BeEqualTo("WINTER26");
        await details.Products.Count.Should().BeGreaterThanOrEqualTo(1);
        await details.Products.Any(p => p.Id == prod.Id).Should().BeTrue();

        // 5. Test HTTP GET /offers
        var hubHtml = await AnonymousClient.GetStringAsync("/offers");
        await hubHtml.Contains("Winter Mega Sale 2026").Should().BeTrue();
        await hubHtml.Contains("WINTER26").Should().BeTrue();

        // 6. Test HTTP GET /campaigns/{slug}
        var pageHtml = await AnonymousClient.GetStringAsync($"/campaigns/{campaign.Slug}");
        await pageHtml.Contains("Winter Mega Sale 2026").Should().BeTrue();
        await pageHtml.Contains("Winter Special Camera").Should().BeTrue();
    }

    [Test]
    public async Task CampaignsAdmin_ToggleAndDeleteActionsWorkViaEnhancedSsrForm()
    {
        int campaignId;
        int secondCampaignId;
        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var campaign = new Campaign
            {
                Name = "Admin Action Campaign",
                Slug = "admin-action-campaign",
                ThemeColor = "indigo",
                SortOrder = 20,
                IsActive = true
            };
            var secondCampaign = new Campaign
            {
                Name = "Second Action Campaign",
                Slug = "second-action-campaign",
                ThemeColor = "emerald",
                SortOrder = 1,
                IsActive = true
            };
            db.Campaigns.AddRange(campaign, secondCampaign);
            await db.SaveChangesAsync();
            campaignId = campaign.Id;
            secondCampaignId = secondCampaign.Id;
        }

        using var client = AdminClient;
        var html = await client.GetStringAsync("/admin/campaigns");
        await html.Contains("Admin Action Campaign").Should().BeTrue();
        await html.Contains("Second Action Campaign").Should().BeTrue();
        await (campaignId < secondCampaignId).Should().BeTrue();
        await (html.IndexOf("Admin Action Campaign", StringComparison.Ordinal) < html.IndexOf("Second Action Campaign", StringComparison.Ordinal)).Should().BeTrue();
        await html.Contains($"value=\"toggle:{campaignId}\"").Should().BeTrue();
        await html.Contains($"value=\"delete:{campaignId}\"").Should().BeTrue();
        await html.Contains("M18 13v6a2 2 0 0 1-2 2H5").Should().BeTrue();

        static Dictionary<string, string> ExtractCampaignFormFields(string pageHtml)
        {
            var formMatch = System.Text.RegularExpressions.Regex.Matches(pageHtml, "<form\\b[\\s\\S]*?</form>")
                .FirstOrDefault(m => m.Value.Contains("value=\"campaigns-table-action\""));
            var fields = new Dictionary<string, string>();
            if (formMatch is null) return fields;
            foreach (System.Text.RegularExpressions.Match input in System.Text.RegularExpressions.Regex.Matches(formMatch.Value, "<input[^>]*>"))
            {
                var fieldName = System.Text.RegularExpressions.Regex.Match(input.Value, "name=\"([^\"]+)\"").Groups[1].Value;
                var value = System.Text.RegularExpressions.Regex.Match(input.Value, "value=\"([^\"]*)\"").Groups[1].Value;
                if (fieldName.Length > 0) fields[fieldName] = System.Net.WebUtility.HtmlDecode(value);
            }
            return fields;
        }

        var fields = ExtractCampaignFormFields(html);
        await fields.ContainsKey("X-CSRF-TOKEN").Should().BeTrue();
        await fields["_handler"].Should().BeEqualTo("campaigns-table-action");
        fields["Action"] = $"toggle:{campaignId}";

        var toggleRes = await client.PostAsync("/admin/campaigns", new FormUrlEncodedContent(fields));
        await toggleRes.IsSuccessStatusCode.Should().BeTrue();

        await using (var verifyToggle = CreateScope())
        {
            var toggled = await verifyToggle.ServiceProvider.GetRequiredService<AppDbContext>().Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaignId);
            await toggled.IsActive.Should().BeFalse();
        }

        var refreshedHtml = await client.GetStringAsync("/admin/campaigns");
        var deleteFields = ExtractCampaignFormFields(refreshedHtml);
        deleteFields["Action"] = $"delete:{campaignId}";

        var deleteRes = await client.PostAsync("/admin/campaigns", new FormUrlEncodedContent(deleteFields));
        await deleteRes.IsSuccessStatusCode.Should().BeTrue();

        await using (var verifyDelete = CreateScope())
        {
            var exists = await verifyDelete.ServiceProvider.GetRequiredService<AppDbContext>().Campaigns.AsNoTracking().AnyAsync(c => c.Id == campaignId);
            await exists.Should().BeFalse();
        }
    }
}
