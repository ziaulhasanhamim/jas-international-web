using System.Net;
using System.Text.RegularExpressions;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration;

public class CarouselOrderIntegrationTests : JasIntegrationTestBase
{
    [Test]
    public async Task CarouselAdmin_ReorderingSlides_UpdatesSortOrderAndShowsNonEmptyLabels()
    {
        int slideAId;
        int slideBId;
        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var existing = await db.CarouselSlides.ToListAsync();
            db.CarouselSlides.RemoveRange(existing);
            await db.SaveChangesAsync();

            var a = new CarouselSlide
            {
                Title = "",
                ImageUrl = "/jas-og-card.webp",
                ImageAlt = "",
                LinkUrl = "/offers",
                IsActive = true,
                SortOrder = 0
            };
            var b = new CarouselSlide
            {
                Title = "Second Banner",
                ImageUrl = "/jas-logo.png",
                ImageAlt = "Second Banner Alt",
                LinkUrl = "/products",
                IsActive = true,
                SortOrder = 1
            };
            db.CarouselSlides.AddRange(a, b);
            await db.SaveChangesAsync();
            slideAId = a.Id;
            slideBId = b.Id;
        }

        using var client = AdminClient;
        var html = await client.GetStringAsync("/admin/carousel");

        // Extract the order-editor form fields + MoveAction down button for slideA
        var formMatch = Regex.Matches(html, "<form\\b[\\s\\S]*?</form>")
            .FirstOrDefault(m => m.Value.Contains("value=\"order-editor\""));
        await formMatch.Should().NotBeNull();

        var fields = new Dictionary<string, string>();
        foreach (Match input in Regex.Matches(formMatch!.Value, "<input[^>]*>"))
        {
            var name = Regex.Match(input.Value, "name=\"([^\"]+)\"").Groups[1].Value;
            var value = Regex.Match(input.Value, "value=\"([^\"]*)\"").Groups[1].Value;
            if (name.Length > 0) fields[name] = WebUtility.HtmlDecode(value);
        }

        await fields.ContainsKey("X-CSRF-TOKEN").Should().BeTrue();
        await fields["_handler"].Should().BeEqualTo("order-editor");
        fields["MoveAction"] = $"{slideAId}:1";

        var postRes = await client.PostAsync("/admin/carousel", new FormUrlEncodedContent(fields));
        var postBody = await postRes.Content.ReadAsStringAsync();
        await postRes.IsSuccessStatusCode.Should().BeTrue();
        await postBody.Should().Contain("Display order updated.");
        await postBody.Should().Contain($"Slide #{slideAId}");
        await postBody.Should().Contain("Second Banner");

        // Check DB order after POST
        await using (var verify = CreateScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<AppDbContext>();
            var ordered = await db.CarouselSlides.AsNoTracking().OrderBy(s => s.SortOrder).ThenBy(s => s.Id).ToListAsync();
            await ordered[0].Id.Should().BeEqualTo(slideBId);
            await ordered[1].Id.Should().BeEqualTo(slideAId);
        }

        // Verify persisted labels and thumbnails remain visible on reload even with table sorted differently
        var reloadedHtml = await client.GetStringAsync("/admin/carousel?sort=Title&dir=desc");
        await reloadedHtml.Should().Contain($"Slide #{slideAId}");
        await reloadedHtml.Should().Contain("Second Banner");
        await reloadedHtml.Should().Contain("/jas-og-card.webp");

        // Moving slideA back up also works when table sort param is active
        var reverseForm = Regex.Matches(reloadedHtml, "<form\\b[\\s\\S]*?</form>")
            .FirstOrDefault(m => m.Value.Contains("value=\"order-editor\""));
        await reverseForm.Should().NotBeNull();
        var reverseFields = new Dictionary<string, string>();
        foreach (Match input in Regex.Matches(reverseForm!.Value, "<input[^>]*>"))
        {
            var name = Regex.Match(input.Value, "name=\"([^\"]+)\"").Groups[1].Value;
            var value = Regex.Match(input.Value, "value=\"([^\"]*)\"").Groups[1].Value;
            if (name.Length > 0) reverseFields[name] = WebUtility.HtmlDecode(value);
        }
        reverseFields["MoveAction"] = $"{slideAId}:-1";

        var upRes = await client.PostAsync("/admin/carousel?sort=Title&dir=desc", new FormUrlEncodedContent(reverseFields));
        await upRes.IsSuccessStatusCode.Should().BeTrue();

        await using (var verifyBack = CreateScope())
        {
            var db = verifyBack.ServiceProvider.GetRequiredService<AppDbContext>();
            var ordered = await db.CarouselSlides.AsNoTracking().OrderBy(s => s.SortOrder).ThenBy(s => s.Id).ToListAsync();
            await ordered[0].Id.Should().BeEqualTo(slideAId);
            await ordered[1].Id.Should().BeEqualTo(slideBId);
        }
    }
}
