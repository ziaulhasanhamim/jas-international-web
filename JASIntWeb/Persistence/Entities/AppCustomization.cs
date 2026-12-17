namespace JASIntWeb.Persistence.Entities;

/// <summary>
/// Admin-managed store identity, contact, bill/invoice, storefront, SEO, and mail display customizations.
/// Blank string values fall back to environment variables / appsettings.json and then safe built-in defaults.
/// </summary>
public sealed class AppCustomization
{
    // Store Branding & Identity
    public string? StoreName { get; set; }
    public string? StoreShortName { get; set; }
    public string? EstablishedText { get; set; }
    public string? StoreTagline { get; set; }
    public string? StoreLogoUrl { get; set; }
    public string? PublicWebsiteUrl { get; set; }

    // Contact & Showroom
    public string? SupportHotline { get; set; }
    public string? SupportEmail { get; set; }
    public string? WhatsAppNumber { get; set; }
    public string? MessengerPageId { get; set; }
    public string? FacebookPageUrl { get; set; }
    public string? ShowroomAddressLine1 { get; set; }
    public string? ShowroomAddressLine2 { get; set; }
    public string? ShowroomHours { get; set; }

    // Bill & Invoice Customization
    public bool ShowPaymentBreakdownInBill { get; set; }
    public string? InvoiceHeaderSubtitle { get; set; }
    public string? InvoiceFooterNote { get; set; }
    public bool ShowSignaturesOnA4Bill { get; set; } = true;

    // Storefront Announcement Bar
    public bool AnnouncementBarEnabled { get; set; }
    public string? AnnouncementBarText { get; set; }
    public string? AnnouncementBarHref { get; set; }

    // SEO, Social & Analytics (admin override over env vars)
    public string? FacebookAppId { get; set; }
    public string? DefaultOgImageUrl { get; set; }
    public int? VisitorRetentionDays { get; set; }

    // Email Display Customization (non-secret)
    public string? MailDisplayName { get; set; }
    public string? MailReplyToEmail { get; set; }

    // Direct Courier Fraud Checking & Dispatch API Settings
    public string? SteadfastApiKey { get; set; }
    public string? SteadfastSecretKey { get; set; }
    public string? SteadfastWebhookToken { get; set; }
    public string? SteadfastMerchantId { get; set; }
    public bool SteadfastAutoCreateOnProcessing { get; set; } = true;
    public string? PathaoEmail { get; set; }
    public string? PathaoPassword { get; set; }
    public string? PathaoAccessToken { get; set; }
    public string? RedxAccessToken { get; set; }
}
