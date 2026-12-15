namespace JASIntWeb.Components.Pages;

public sealed class CheckoutForm
{
    public Guid AttemptId { get; set; }
    public string CustomerName { get; set; } = "";
    public string PhoneNumber { get; set; } = "";
    public string? Email { get; set; }
    public string Address { get; set; } = "";
    public string Division { get; set; } = "";
    public string District { get; set; } = "";
    public string Thana { get; set; } = "";
    public string? CouponCode { get; set; }
    public string PaymentMethod { get; set; } = "COD";
    public string? ReferenceCode { get; set; }
    public string? SenderPhoneNumber { get; set; }
    public string? TransactionId { get; set; }
    public decimal? ExpectedTotal { get; set; }
    public decimal? ExpectedAdvance { get; set; }
}
