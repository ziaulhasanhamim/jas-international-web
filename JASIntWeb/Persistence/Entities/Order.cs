namespace JASIntWeb.Persistence.Entities;

public enum OrderStatus
{
    Pending,
    Processing,
    InTransit,
    Delivered,
    Cancelled
}

public class Order : AuditableEntity
{
    public Guid PublicToken { get; set; } = Guid.NewGuid();
    public Guid CheckoutToken { get; set; } = Guid.NewGuid();
    public int? UserId { get; set; }
    public User? User { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool? TrackingAllowed { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    [System.ComponentModel.DataAnnotations.MaxLength(100)]
    public string? TrackingVisitorId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    [System.ComponentModel.DataAnnotations.MaxLength(100)]
    public string? TrackingSessionId { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int? TrackingCartId { get; set; }
    public required OrderStatus Status { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public required int DeliveryAddressId { get; set; }
    public DeliveryAddress? DeliveryAddress { get; set; }
    public required decimal Subtotal { get; init; }
    public required decimal DeliveryCharge { get; init; }
    public decimal DiscountAmount { get; set; }
    public string? CouponCode { get; set; }
    public required decimal Total { get; set; }
    public string? PaymentReferenceCode { get; set; }
    public string? SenderPhoneNumber { get; set; }
    public string? TransactionId { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal? RequiredAdvanceAmount { get; set; }
    public bool RequiresProductAdvanceForCOD { get; set; }
    public string? CourierName { get; set; }
    public string? CourierTrackingId { get; set; }
    public string? CourierTrackingUrl { get; set; }
    public string? AdminNotes { get; set; }
    public string? ConsignmentId { get; set; }
    public decimal CodAmountToCollect { get; set; }
    public string? Fbclid { get; set; }
    public string? Fbp { get; set; }
    public string? Fbc { get; set; }
    public string? UtmSource { get; set; }
    public string? UtmMedium { get; set; }
    public string? UtmCampaign { get; set; }
    public string? UtmContent { get; set; }
    public string? UtmTerm { get; set; }
    public string? FirstTouchSource { get; set; }
    public string? LastTouchSource { get; set; }
    public string? CampaignId { get; set; }
    public string? AdSetId { get; set; }
    public string? AdId { get; set; }
    public string? LandingPath { get; set; }
    public bool MarketingConsent { get; set; }
    public bool MetaPurchaseSent { get; set; }
    public string? MetaEventId { get; set; }
    public string? ClientIpAddress { get; set; }
    public string? ClientUserAgent { get; set; }
    public ICollection<OrderItem> Items { get; set; } = [];
    public ICollection<Payment> Payments { get; set; } = [];
    public ICollection<OrderTimelineEvent> TimelineEvents { get; set; } = [];
}

public class OrderItem : AuditableEntity
{
    public int OrderId { get; init; }
    public Order? Order { get; init; }
    public int ProductVariantId { get; init; }
    public ProductVariant? ProductVariant { get; init; }
    public required string ProductName { get; init; }
    public required string VariantName { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal UnitCost { get; init; }
    public bool CostIsEstimated { get; init; }
    public int Quantity { get; set; }
    public decimal LineTotal { get; set; }
}

public enum PaymentMethod
{
    Card,
    Bkash,
    CashOnDelivery,
    BankTransfer,
    Online
}

public enum PaymentStatus
{
    Pending,
    Completed,
    Failed,
    Refunded
}

public class Payment : AuditableEntity
{
    public required int OrderId { get; init; }
    public Order? Order { get; init; }
    public decimal Amount { get; set; }
    public PaymentMethod Method { get; set; }
    public required PaymentStatus Status { get; set; }
    public string? ExternalReference { get; set; }
}
