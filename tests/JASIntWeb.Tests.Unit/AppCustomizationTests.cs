using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using Microsoft.Extensions.Configuration;

namespace JASIntWeb.Tests.Unit;

public class AppCustomizationTests
{
    private static IConfiguration BuildConfig(Dictionary<string, string?>? values = null)
        => new ConfigurationBuilder().AddInMemoryCollection(values ?? []).Build();

    [Test]
    public async Task Resolve_Defaults_ArePopulatedAndBreakdownDisabledByDefault()
    {
        var resolved = AppCustomizationService.Resolve(null, BuildConfig());

        await resolved.StoreName.Should().BeEqualTo("JAS International");
        await resolved.StoreShortName.Should().BeEqualTo("JAS");
        await resolved.PublicWebsiteUrl.Should().BeEqualTo("https://www.jasinternational.com.bd");
        await resolved.WebsiteHost.Should().BeEqualTo("www.jasinternational.com.bd");
        await resolved.InvoiceSubtitle.Should().BeEqualTo("www.jasinternational.com.bd");
        await resolved.SupportHotline.Should().BeEqualTo("01711465078");
        await resolved.SupportEmail.Should().BeEqualTo("info@jasinternational.com.bd");
        await resolved.ShowPaymentBreakdownInBill.Should().BeFalse();
        await resolved.ShowSignaturesOnA4Bill.Should().BeTrue();
        await resolved.VisitorRetentionDays.Should().BeEqualTo(90);
    }

    [Test]
    public async Task Resolve_Precedence_AdminOverridesEnvVar_AndBlankAdminFallsBackToEnv()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["Seo:SiteName"] = "Env Store Name",
            ["PublicBaseUrl"] = "https://env.example.com/",
            ["Contact:Hotline"] = "01800000000",
            ["Contact:WhatsAppNumber"] = "+880 1800-000000",
            ["Seo:GoogleSiteVerification"] = "env-gsc",
            ["Analytics:RetentionDays"] = "180"
        });

        // Blank DB values fall back to env vars
        var emptySettings = new DeliverySettings { Customization = new AppCustomization() };
        var fromEnv = AppCustomizationService.Resolve(emptySettings, config);
        await fromEnv.StoreName.Should().BeEqualTo("Env Store Name");
        await fromEnv.PublicWebsiteUrl.Should().BeEqualTo("https://env.example.com");
        await fromEnv.WebsiteHost.Should().BeEqualTo("env.example.com");
        await fromEnv.SupportHotline.Should().BeEqualTo("01800000000");
        await fromEnv.WhatsAppDigits.Should().BeEqualTo("8801800000000");
        await fromEnv.GoogleSiteVerification.Should().BeEqualTo("env-gsc");
        await fromEnv.VisitorRetentionDays.Should().BeEqualTo(180);

        // Admin DB values override env vars
        var customSettings = new DeliverySettings
        {
            GoogleSearchConsoleVerification = "admin-gsc",
            Customization = new AppCustomization
            {
                StoreName = "Custom Store BD",
                PublicWebsiteUrl = "https://shop.custom.bd/",
                SupportHotline = "01911223344",
                InvoiceHeaderSubtitle = "Official Sales Invoice",
                ShowPaymentBreakdownInBill = true,
                VisitorRetentionDays = 500 // clamped to 365
            }
        };
        var fromAdmin = AppCustomizationService.Resolve(customSettings, config);
        await fromAdmin.StoreName.Should().BeEqualTo("Custom Store BD");
        await fromAdmin.WebsiteHost.Should().BeEqualTo("shop.custom.bd");
        await fromAdmin.InvoiceSubtitle.Should().BeEqualTo("Official Sales Invoice");
        await fromAdmin.SupportHotline.Should().BeEqualTo("01911223344");
        await fromAdmin.GoogleSiteVerification.Should().BeEqualTo("admin-gsc");
        await fromAdmin.ShowPaymentBreakdownInBill.Should().BeTrue();
        await fromAdmin.VisitorRetentionDays.Should().BeEqualTo(365);
    }

    [Test]
    public async Task Resolve_ClampsRetentionDaysMinimumToSeven()
    {
        var settings = new DeliverySettings
        {
            Customization = new AppCustomization { VisitorRetentionDays = 2 }
        };

        var resolved = AppCustomizationService.Resolve(settings, BuildConfig());

        await resolved.VisitorRetentionDays.Should().BeEqualTo(7);
    }
}
