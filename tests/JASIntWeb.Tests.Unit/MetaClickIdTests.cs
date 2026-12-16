using JASIntWeb.Client.Dtos;
using JASIntWeb.Middleware;
using JASIntWeb.Services.Meta;
using Microsoft.AspNetCore.Http;

namespace JASIntWeb.Tests.Unit;

public class MetaClickIdTests
{
    private const string Click = "IwAR_MixedCASE-123.WithSuffix";
    private const string Fbc = "fb.1.1796400451596." + Click;

    [Test]
    [Arguments("")]
    [Arguments("?fbclid=IwAR_MixedCASE-123.WithSuffix")]
    public async Task CampaignTags_SurviveInternalNavigationAndRepeatedClick(string query)
    {
        var landing = await CaptureLanding();
        var context = new DefaultHttpContext();
        context.Request.Path = "/checkout";
        context.Request.QueryString = new QueryString(query);
        context.Request.Headers.Cookie = landing.Cookies;
        await new MetaAttributionMiddleware(_ => Task.CompletedTask).InvokeAsync(context);
        var attr = (MetaAttributionDto)context.Items[MetaAttributionMiddleware.AttributionItemKey]!;
        await attr.UtmCampaign.Should().BeEqualTo("eq34_690");
        await attr.UtmContent.Should().BeEqualTo("offer_sale");
        await attr.UtmTerm.Should().BeEqualTo("jas_hoco_eq34");
        await attr.LandingPath.Should().BeEqualTo(landing.Attribution.LandingPath);
        await attr.Fbc.Should().BeEqualTo(landing.Attribution.Fbc);
        await context.Response.Headers.SetCookie.Any(x => x!.StartsWith("jas_attribution=")).Should().BeFalse();
    }

    [Test]
    public async Task NewClickWithoutTags_DoesNotInheritPreviousCampaign()
    {
        var landing = await CaptureLanding();
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString("?fbclid=DifferentClick");
        context.Request.Headers.Cookie = landing.Cookies;
        await new MetaAttributionMiddleware(_ => Task.CompletedTask).InvokeAsync(context);
        var attr = (MetaAttributionDto)context.Items[MetaAttributionMiddleware.AttributionItemKey]!;
        await attr.Fbclid.Should().BeEqualTo("DifferentClick");
        await attr.UtmSource.Should().BeEqualTo("meta_ads");
        await attr.UtmCampaign.Should().BeNull();
        await attr.UtmContent.Should().BeNull();
        await attr.UtmTerm.Should().BeNull();
    }

    private static async Task<(string Cookies, MetaAttributionDto Attribution)> CaptureLanding()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/product/hoco-eq34-plus";
        context.Request.QueryString = new QueryString("?fbclid=" + Click + "&utm_source=meta_ads&utm_medium=paid_social&utm_campaign=eq34_690&utm_content=offer_sale&utm_term=jas_hoco_eq34");
        await new MetaAttributionMiddleware(_ => Task.CompletedTask).InvokeAsync(context);
        var cookies = string.Join("; ", context.Response.Headers.SetCookie.Select(x => x!.Split(';', 2)[0]));
        return (cookies, (MetaAttributionDto)context.Items[MetaAttributionMiddleware.AttributionItemKey]!);
    }

    [Test]
    public async Task ClickIds_PreserveCaseSuffixAndOriginalTimestamp()
    {
        await MetaClickId.Extract(Fbc).Should().BeEqualTo(Click);
        await MetaClickId.Resolve(Fbc, Click, DateTimeOffset.UtcNow).Should().BeEqualTo(Fbc);
        var payload = MetaConversionsApiService.FormatUserDataInternal(new MetaUserData { Fbc = Fbc });
        await payload["fbc"]!.ToString().Should().BeEqualTo(Fbc);
    }

    [Test]
    [Arguments("fbclid")]
    [Arguments("TEST_FBCLID_123")]
    [Arguments("test_fbclid_123")]
    [Arguments("{{fbclid}}")]
    [Arguments(" IwAR_MixedCASE")]
    [Arguments("IwAR_Mixed CASE")]
    [Arguments("undefined")]
    public async Task InvalidClickIds_AreNeverBuiltOrSent(string click)
    {
        await MetaClickId.Build(click).Should().BeNull();
        var payload = MetaConversionsApiService.FormatUserDataInternal(new MetaUserData { Fbc = "fb.1.1796400451596." + click });
        await payload.ContainsKey("fbc").Should().BeFalse();
    }

    [Test]
    [Arguments("fb.1.1600000000.IwAR123")]
    [Arguments("fb.1.invalid.IwAR123")]
    [Arguments("fb.1.1796400451596.")]
    public async Task InvalidFbc_IsOmitted(string fbc)
    {
        await MetaClickId.ValidateFbc(fbc).Should().BeNull();
        await MetaConversionsApiService.FormatUserDataInternal(new MetaUserData { Fbc = fbc }).ContainsKey("fbc").Should().BeFalse();
    }

    [Test]
    public async Task Middleware_SameClickDoesNotRewriteFbc()
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString("?fbclid=" + Click);
        context.Request.Headers.Cookie = "_fbc=" + Fbc;
        await new MetaAttributionMiddleware(_ => Task.CompletedTask).InvokeAsync(context);
        var attr = (MetaAttributionDto)context.Items[MetaAttributionMiddleware.AttributionItemKey]!;
        await attr.Fbc.Should().BeEqualTo(Fbc);
        await attr.Fbclid.Should().BeEqualTo(Click);
        await context.Response.Headers.SetCookie.Any(x => x!.StartsWith("_fbc=")).Should().BeFalse();
    }

    [Test]
    public async Task Middleware_NewClickReplacesCookieWithoutChangingId()
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString("?fbclid=" + Click);
        context.Request.Headers.Cookie = "_fbc=fb.1.1796400451596.OldClick";
        await new MetaAttributionMiddleware(_ => Task.CompletedTask).InvokeAsync(context);
        var attr = (MetaAttributionDto)context.Items[MetaAttributionMiddleware.AttributionItemKey]!;
        await MetaClickId.Extract(attr.Fbc).Should().BeEqualTo(Click);
        await context.Response.Headers.SetCookie.Any(x => x!.StartsWith("_fbc=")).Should().BeTrue();
    }

    [Test]
    public async Task Middleware_RejectsOldFakeCookieAndPreviewQuery()
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString("?fbclid=fbclid");
        context.Request.Headers.Cookie = "_fbc=fb.1.1796400451596.TEST_FBCLID_123";
        await new MetaAttributionMiddleware(_ => Task.CompletedTask).InvokeAsync(context);
        var attr = (MetaAttributionDto)context.Items[MetaAttributionMiddleware.AttributionItemKey]!;
        await attr.Fbc.Should().BeNull();
        await attr.Fbclid.Should().BeNull();
        await context.Response.Headers.SetCookie.Any(x => x!.StartsWith("_fbc=;")).Should().BeTrue();
        var user = MetaConversionsApiService.ExtractUserDataInternal(context);
        await user.Fbc.Should().BeNull();
    }

    [Test]
    public async Task RequestResolver_NewQueryWinsOverOldCookie()
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString("?fbclid=" + Click);
        context.Request.Headers.Cookie = "_fbc=fb.1.1796400451596.OldClick";
        var (_, fbc, fbclid) = MetaConversionsApiService.ResolveAttributionIdentifiers(context);
        await fbclid.Should().BeEqualTo(Click);
        await MetaClickId.Extract(fbc).Should().BeEqualTo(Click);
    }

    [Test]
    [Arguments("?fbclid=fbclid")]
    [Arguments("?fbclid=OriginalClick&fbclid=DifferentClick")]
    public async Task InvalidOrDuplicateLandingDoesNotSendAnEarlierClick(string query)
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString(query);
        context.Request.Headers.Cookie = "_fbc=" + Fbc;
        await new MetaAttributionMiddleware(_ => Task.CompletedTask).InvokeAsync(context);

        var data = MetaConversionsApiService.ExtractUserDataInternal(context);
        await data.Fbc.Should().BeNull();
        await context.Response.Headers.SetCookie.Any(cookie => cookie!.StartsWith("_fbc=")).Should().BeFalse();
    }

    [Test]
    public async Task LegacyRawClickWithoutItsTimestampIsNotSent()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.Cookie = "jas_attribution=" +
            Uri.EscapeDataString(System.Text.Json.JsonSerializer.Serialize(new { fbclid = Click }));
        var data = MetaConversionsApiService.ExtractUserDataInternal(context);
        await data.Fbc.Should().BeNull();
    }
}
