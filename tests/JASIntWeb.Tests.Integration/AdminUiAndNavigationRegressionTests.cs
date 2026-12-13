using System.Text.RegularExpressions;
using JASIntWeb.Client.Dtos;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration;

public class AdminUiAndNavigationRegressionTests : JasIntegrationTestBase
{
    [Test]
    public async Task AdminShell_PreservesStickyHeaders_AndProductEditorFitsVariantColumns()
    {
        using var admin = AdminClient;
        var html = await admin.GetStringAsync("/admin/products/1/edit");

        await html.Contains("overflow-x-clip").Should().BeTrue();
        await html.Contains("overflow-x-hidden font-sans").Should().BeFalse();
        await html.Contains("sticky top-16 sm:top-[4.5rem]").Should().BeTrue();
        await html.Contains("data-submit-pending-fallback").Should().BeFalse();
    }

    [Test]
    public async Task AdminGuidesAndCampaigns_DoNotDisableEnhancedNavigation()
    {
        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (!await db.Guides.AnyAsync())
            {
                db.Guides.Add(new Guide
                {
                    Title = "Test Smartwatch Guide",
                    Slug = "test-smartwatch-guide",
                    Summary = "Guide summary",
                    ContentHtml = "<p>Guide body</p>",
                    Author = "JAS Admin",
                    IsPublished = true,
                    PublishedAt = DateTimeOffset.UtcNow
                });
                await db.SaveChangesAsync();
            }
        }

        using var admin = AdminClient;
        var guidesHtml = await admin.GetStringAsync("/admin/guides");
        var campaignsHtml = await admin.GetStringAsync("/admin/campaigns");

        await guidesHtml.Contains("/admin/guides/new").Should().BeTrue();
        await Regex.IsMatch(guidesHtml, "href=\"/admin/guides[^\"]*\"[^>]*data-enhance(-nav)?=\"false\"").Should().BeFalse();

        await campaignsHtml.Contains("/admin/campaigns/new").Should().BeTrue();
        await Regex.IsMatch(campaignsHtml, "href=\"/admin/(campaigns|collections)[^\"]*\"[^>]*data-enhance(-nav)?=\"false\"").Should().BeFalse();
    }

    [Test]
    public async Task DeliverySettings_AddLocationRule_WorksEvenWhenOtherFieldsFailValidation()
    {
        using var admin = AdminClient;
        await admin.GetStringAsync("/admin/settings/delivery");

        var form = new Dictionary<string, string>
        {
            ["_handler"] = "delivery-settings",
            ["RuleAction"] = "add",
            ["settings.HubDistrict"] = "",
            ["settings.HubCityFee"] = "50",
            ["settings.OutsideFee"] = "150",
            ["settings.FreeDeliveryThreshold"] = "5000",
            ["settings.AdvanceAmount"] = "150",
            ["settings.BkashNumber"] = "01711465078",
            ["settings.NagadNumber"] = "01711465078"
        };

        var response = await admin.PostAsync("/admin/settings/delivery", new FormUrlEncodedContent(form));
        var html = await response.Content.ReadAsStringAsync();

        await response.IsSuccessStatusCode.Should().BeTrue();
        await html.Contains("Remove rule 1").Should().BeTrue();
    }

    [Test]
    public async Task OrderCustomerEmail_LoadTemplate_WorksEvenWhenMessageFieldsAreBlank()
    {
        int orderId;
        await using (var scope = CreateScope())
        {
            var placed = (await scope.ServiceProvider.GetRequiredService<ShoppingService>().CheckoutAsync(null, new CheckoutRequest
            {
                RequestId = Guid.NewGuid(),
                CustomerName = "Template Customer",
                PhoneNumber = "01712345679",
                Email = "buyer@example.test",
                District = "Khulna",
                City = "Khulna",
                Address = "Test road",
                PaymentMethod = "COD",
                Items = [new(1, 1)]
            })).Unwrap();
            orderId = placed.OrderId;
        }

        using var admin = AdminClient;
        var form = new Dictionary<string, string>
        {
            ["_handler"] = "order-customer-email",
            ["MailAction"] = "template",
            ["Email.ExpectedRecipient"] = "buyer@example.test",
            ["Email.Template"] = "payment-reminder",
            ["Email.Subject"] = "",
            ["Email.Message"] = ""
        };

        var response = await admin.PostAsync($"/admin/orders/{orderId}", new FormUrlEncodedContent(form));
        var html = await response.Content.ReadAsStringAsync();

        await response.IsSuccessStatusCode.Should().BeTrue();
        await html.Contains("payment-reminder").Should().BeTrue();
        await html.Contains("Do not pay again.").Should().BeTrue();
    }

    [Test]
    public async Task ReviewsAdmin_ModalReplyPost_SavesReplyAndClearsReplyQueryParam()
    {
        int reviewId;
        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var review = new ProductReview
            {
                ProductId = 1,
                CustomerName = "Test Reviewer",
                Rating = 5,
                Title = "Great build",
                Comment = "Battery lasts a week.",
                IsApproved = true
            };
            db.ProductReviews.Add(review);
            await db.SaveChangesAsync();
            reviewId = review.Id;
        }

        using var admin = AdminClient;
        var response = await admin.PostAsync($"/admin/reviews?reply={reviewId}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "review-reply-modal",
            ["ModalReplyId"] = reviewId.ToString(),
            ["StaffReply"] = "Thanks for choosing JAS International!"
        }));

        await ((int)response.StatusCode).Should().BeEqualTo(200);
        var finalUrl = response.RequestMessage?.RequestUri?.PathAndQuery ?? "";
        var finalHtml = await response.Content.ReadAsStringAsync();
        await finalUrl.Contains("reply=").Should().BeFalse();
        await finalUrl.Contains("toast=reply").Should().BeTrue();
        await finalHtml.Contains("Official response saved.").Should().BeTrue();

        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var updated = await db.ProductReviews.AsNoTracking().SingleAsync(r => r.Id == reviewId);
            await updated.StaffReply.Should().BeEqualTo("Thanks for choosing JAS International!");
        }
    }

    [Test]
    public async Task NavigationAndEditorScripts_ProtectValidationAndInteractiveForms()
    {
        using var client = AnonymousClient;
        var navigationJs = await client.GetStringAsync("/js/modules/navigation.js");
        var adminEditorJs = await client.GetStringAsync("/js/modules/admin-editor.js");

        await navigationJs.Contains("form.checkValidity()").Should().BeTrue();
        await navigationJs.Contains("event.defaultPrevented && !isEnhanced").Should().BeTrue();
        await navigationJs.Contains("setTimeout(restorePendingForm, 15000)").Should().BeTrue();

        await adminEditorJs.Contains("/admin/coupons").Should().BeFalse();
        await adminEditorJs.Contains("debounceInput.isConnected && debounceInput.form?.isConnected").Should().BeTrue();
    }
}
