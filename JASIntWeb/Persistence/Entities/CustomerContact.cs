using System.ComponentModel.DataAnnotations;

namespace JASIntWeb.Persistence.Entities;

public enum CustomerInquiryType
{
    OutOfStockRequest,
    ProductInquiry,
    PreOrder,
    FollowUp,
    WarrantyOrSupport
}

public enum CustomerInquiryStatus
{
    WaitingForStock,
    ReadyToNotify,
    Contacted,
    ConvertedToOrder,
    Closed
}

public sealed class CustomerContact : AuditableEntity
{
    [MaxLength(120)]
    public required string FullName { get; set; }

    [MaxLength(30)]
    public required string PhoneNumber { get; set; }

    [MaxLength(20)]
    public required string NormalizedPhone { get; set; }

    [MaxLength(30)]
    public string? AlternatePhone { get; set; }

    [MaxLength(30)]
    public string? WhatsAppNumber { get; set; }

    [MaxLength(120)]
    public string? MessengerHandle { get; set; }

    [MaxLength(254)]
    public string? Email { get; set; }

    [MaxLength(160)]
    public string? CompanyOrShopName { get; set; }

    [MaxLength(40)]
    public string SourceChannel { get; set; } = "whatsapp";

    public bool IsVip { get; set; }

    [MaxLength(300)]
    public string? Tags { get; set; }

    [MaxLength(60)]
    public string? Division { get; set; }

    [MaxLength(60)]
    public string? District { get; set; }

    [MaxLength(80)]
    public string? Thana { get; set; }

    [MaxLength(400)]
    public string? FullAddress { get; set; }

    [MaxLength(2000)]
    public string? Notes { get; set; }

    public DateTimeOffset? LastContactedAt { get; set; }

    public int? UserId { get; set; }

    public ICollection<CustomerInquiry> Inquiries { get; set; } = [];
}

public sealed class CustomerInquiry : AuditableEntity
{
    public int CustomerContactId { get; set; }
    public CustomerContact? CustomerContact { get; set; }

    public int? ProductId { get; set; }
    public Product? Product { get; set; }

    public int? ProductVariantId { get; set; }
    public ProductVariant? ProductVariant { get; set; }

    [MaxLength(200)]
    public required string RequestedProductName { get; set; }

    public int DesiredQuantity { get; set; } = 1;

    public decimal? TargetPrice { get; set; }

    [MaxLength(40)]
    public string Channel { get; set; } = "whatsapp";

    public CustomerInquiryType Type { get; set; } = CustomerInquiryType.OutOfStockRequest;

    public CustomerInquiryStatus Status { get; set; } = CustomerInquiryStatus.WaitingForStock;

    [MaxLength(1000)]
    public string? Notes { get; set; }

    public DateOnly? FollowUpDate { get; set; }

    public DateTimeOffset? NotifiedAt { get; set; }

    public int? ConvertedOrderId { get; set; }
}
