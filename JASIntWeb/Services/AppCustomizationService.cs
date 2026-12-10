using Microsoft.Extensions.Caching.Hybrid;

namespace JASIntWeb.Services;

public sealed record ResolvedAppCustomization(
    string StoreName,
    string StoreShortName,
    string EstablishedText,
    string StoreTagline,
    string StoreLogoUrl,
    string PublicWebsiteUrl,
    string SupportHotline,
    string SupportEmail,
    string WhatsAppNumber,
    string MessengerPageId,
    string FacebookPageUrl,
    string ShowroomAddressLine1,
    string ShowroomAddressLine2,
    string ShowroomHours,
    bool ShowPaymentBreakdownInBill,
    string? InvoiceHeaderSubtitle,
    string InvoiceFooterNote,
    bool ShowSignaturesOnA4Bill,
    bool AnnouncementBarEnabled,
    string? AnnouncementBarText,
    string? AnnouncementBarHref,
    string? GoogleSiteVerification,
    string? FacebookDomainVerification,
    string? FacebookAppId,
    string DefaultOgImageUrl,
    int VisitorRetentionDays,
    string MailDisplayName,
    string MailReplyToEmail)
{
    public string WebsiteHost =>
        Uri.TryCreate(PublicWebsiteUrl, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host)
            ? uri.Host
            : "www.jasinternational.com.bd";

    public string InvoiceSubtitle =>
        !string.IsNullOrWhiteSpace(InvoiceHeaderSubtitle) ? InvoiceHeaderSubtitle : WebsiteHost;

    public string WhatsAppDigits
    {
        get
        {
            var digits = new string(WhatsAppNumber.Where(char.IsDigit).ToArray());
            if (digits.StartsWith("01", StringComparison.Ordinal)) return "88" + digits;
            return digits.Length > 0 ? digits : "8801711465078";
        }
    }

    public string HotlineHref
    {
        get
        {
            var digits = new string(SupportHotline.Where(char.IsDigit).ToArray());
            return digits.Length > 0 ? $"tel:{digits}" : $"tel:{SupportHotline}";
        }
    }
}

public sealed class AppCustomizationService(
    IDbContextFactory<AppDbContext> dbFactory,
    HybridCache cache,
    IConfiguration configuration)
{
    public const string DefaultStoreName = "JAS International";
    public const string DefaultStoreShortName = "JAS";
    public const string DefaultEstablishedText = "SINCE 2005";
    public const string DefaultStoreTagline = "One Stop Tech Shop";
    public const string DefaultStoreLogoUrl = "/jas-logo.png";
    public const string DefaultPublicWebsiteUrl = "https://www.jasinternational.com.bd";
    public const string DefaultSupportHotline = "01711465078";
    public const string DefaultSupportEmail = "info@jasinternational.com.bd";
    public const string DefaultWhatsAppNumber = "8801711465078";
    public const string DefaultMessengerPageId = "international.jas";
    public const string DefaultFacebookPageUrl = "https://facebook.com/international.jas";
    public const string DefaultShowroomAddressLine1 = "Khulna Shopping Complex, 3rd Floor, Dakbangla";
    public const string DefaultShowroomAddressLine2 = "Khulna 9100, Bangladesh";
    public const string DefaultShowroomHours = "10 AM – 9 PM";
    public const string DefaultInvoiceFooterNote = "7-day replacement & official brand warranty support.";
    public const string DefaultOgImageUrlValue = "/jas-og-card.png";
    public const int DefaultVisitorRetentionDays = 90;

    public async Task<ResolvedAppCustomization> GetAsync(CancellationToken ct = default)
    {
        var settings = await cache.GetOrCreateAsync(
            DeliverySettingsService.CacheKey,
            async token =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(token);
                return await db.DeliverySettings.AsNoTracking().FirstOrDefaultAsync(token) ?? new DeliverySettings();
            },
            new HybridCacheEntryOptions
            {
                Expiration = TimeSpan.FromMinutes(5),
                LocalCacheExpiration = TimeSpan.FromMinutes(5)
            },
            cancellationToken: ct);

        return Resolve(settings, configuration);
    }

    public static ResolvedAppCustomization Resolve(DeliverySettings? settings, IConfiguration config)
    {
        var c = settings?.Customization ?? new AppCustomization();

        var storeName = FirstNonEmpty(c.StoreName, config["Seo:SiteName"], DefaultStoreName)!;
        var storeShortName = FirstNonEmpty(c.StoreShortName, DefaultStoreShortName)!;
        var establishedText = FirstNonEmpty(c.EstablishedText, DefaultEstablishedText)!;
        var storeTagline = FirstNonEmpty(c.StoreTagline, DefaultStoreTagline)!;
        var storeLogoUrl = FirstNonEmpty(c.StoreLogoUrl, DefaultStoreLogoUrl)!;
        var publicWebsiteUrl = FirstNonEmpty(c.PublicWebsiteUrl, config["PublicBaseUrl"], DefaultPublicWebsiteUrl)!.TrimEnd('/');

        var supportHotline = FirstNonEmpty(c.SupportHotline, config["Contact:Hotline"], DefaultSupportHotline)!;
        var supportEmail = FirstNonEmpty(c.SupportEmail, config["Contact:Email"], DefaultSupportEmail)!;
        var whatsAppNumber = FirstNonEmpty(c.WhatsAppNumber, config["Contact:WhatsAppNumber"], settings?.WhatsAppNumber, DefaultWhatsAppNumber)!;
        var messengerPageId = FirstNonEmpty(c.MessengerPageId, config["Contact:MessengerPageId"], settings?.MessengerPageId, DefaultMessengerPageId)!;
        var facebookPageUrl = FirstNonEmpty(c.FacebookPageUrl, DefaultFacebookPageUrl)!;
        var address1 = FirstNonEmpty(c.ShowroomAddressLine1, DefaultShowroomAddressLine1)!;
        var address2 = FirstNonEmpty(c.ShowroomAddressLine2, DefaultShowroomAddressLine2)!;
        var showroomHours = FirstNonEmpty(c.ShowroomHours, DefaultShowroomHours)!;

        var invoiceSubtitle = FirstNonEmpty(c.InvoiceHeaderSubtitle);
        var invoiceFooterNote = FirstNonEmpty(c.InvoiceFooterNote, DefaultInvoiceFooterNote)!;

        var announcementText = FirstNonEmpty(c.AnnouncementBarText);
        var announcementHref = FirstNonEmpty(c.AnnouncementBarHref);

        var gsc = FirstNonEmpty(settings?.GoogleSearchConsoleVerification, config["Seo:GoogleSiteVerification"]);
        var fbDomain = FirstNonEmpty(settings?.FacebookDomainVerification, config["Seo:FacebookDomainVerification"]);
        var fbAppId = FirstNonEmpty(c.FacebookAppId, config["Seo:FbAppId"]);
        var defaultOgImage = FirstNonEmpty(c.DefaultOgImageUrl, DefaultOgImageUrlValue)!;

        var envRetention = config.GetValue("Analytics:RetentionDays", DefaultVisitorRetentionDays);
        var retentionDays = Math.Clamp(c.VisitorRetentionDays ?? envRetention, 7, 365);

        var mailDisplayName = FirstNonEmpty(
            c.MailDisplayName,
            config["Mail:Brevo:DisplayName"],
            config["BREVO_DISPLAY_NAME"],
            config["Mail:DisplayName"],
            config["MAIL_DISPLAY_NAME"],
            storeName)!;
        var mailReplyTo = FirstNonEmpty(
            c.MailReplyToEmail,
            config["Mail:Brevo:ReplyTo:Email"],
            config["Mail:Brevo:ReplyTo"],
            config["Mail:ReplyTo:Email"],
            config["Mail:ReplyTo"],
            supportEmail)!;

        return new ResolvedAppCustomization(
            StoreName: storeName,
            StoreShortName: storeShortName,
            EstablishedText: establishedText,
            StoreTagline: storeTagline,
            StoreLogoUrl: storeLogoUrl,
            PublicWebsiteUrl: publicWebsiteUrl,
            SupportHotline: supportHotline,
            SupportEmail: supportEmail,
            WhatsAppNumber: whatsAppNumber,
            MessengerPageId: messengerPageId,
            FacebookPageUrl: facebookPageUrl,
            ShowroomAddressLine1: address1,
            ShowroomAddressLine2: address2,
            ShowroomHours: showroomHours,
            ShowPaymentBreakdownInBill: c.ShowPaymentBreakdownInBill,
            InvoiceHeaderSubtitle: invoiceSubtitle,
            InvoiceFooterNote: invoiceFooterNote,
            ShowSignaturesOnA4Bill: c.ShowSignaturesOnA4Bill,
            AnnouncementBarEnabled: c.AnnouncementBarEnabled,
            AnnouncementBarText: announcementText,
            AnnouncementBarHref: announcementHref,
            GoogleSiteVerification: gsc,
            FacebookDomainVerification: fbDomain,
            FacebookAppId: fbAppId,
            DefaultOgImageUrl: defaultOgImage,
            VisitorRetentionDays: retentionDays,
            MailDisplayName: mailDisplayName,
            MailReplyToEmail: mailReplyTo);
    }

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var value in candidates)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }
        return null;
    }
}
