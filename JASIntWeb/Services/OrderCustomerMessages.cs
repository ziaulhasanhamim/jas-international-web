using System.ComponentModel.DataAnnotations;

namespace JASIntWeb.Services;

public sealed class OrderAddressEdit
{
    [Required, StringLength(120)] public string CustomerName { get; set; } = "";
    [Required, StringLength(20)] public string PhoneNumber { get; set; } = "";
    [EmailAddress, StringLength(254)] public string? Email { get; set; }
    [Required, StringLength(60)] public string Division { get; set; } = "";
    [Required, StringLength(60)] public string District { get; set; } = "";
    [Required, StringLength(100)] public string Thana { get; set; } = "";
    [Required, StringLength(600, MinimumLength = 5)] public string FullAddress { get; set; } = "";
}

public sealed class OrderCustomerEmail
{
    public string Template { get; set; } = "order-update";
    [Required, EmailAddress] public string ExpectedRecipient { get; set; } = "";
    [Required, StringLength(180)] public string Subject { get; set; } = "";
    [Required, StringLength(4000)] public string Message { get; set; } = "";
}

public static class OrderCustomerMessages
{
    public static string PublicUrl(Order order, string baseUrl) => $"{baseUrl.TrimEnd('/')}/order/{order.PublicToken}";

    public static OrderCustomerEmail Create(Order order, string baseUrl, string template = "order-update")
    {
        var opening = template switch
        {
            "payment-reminder" => "Please review the payment instructions on your order receipt. If you have already paid, please reply with your receipt so we can check it. Do not pay again.",
            "delivery-update" => $"Here is the latest delivery update for your order. Current fulfillment status: {order.Status}.",
            _ => "Here is an update on your order with JAS International."
        };
        return new()
        {
            Template = template,
            ExpectedRecipient = order.DeliveryAddress?.Email ?? order.User?.Email ?? "",
            Subject = $"JAS International — Order #{order.Id} update",
            Message = $"Hello {order.DeliveryAddress?.CustomerName ?? "there"},\n\n{opening}\n\nOrder #{order.Id}\nOrder total: ৳{order.Total:N2}\nPayment: {OrderPaymentState.Label(order)}\nFulfillment: {order.Status}\n\nView your order: {PublicUrl(order, baseUrl)}\n\nReply to this email if you need help.\nJAS International"
        };
    }
}
