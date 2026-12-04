namespace JASIntWeb.Services;

public static class OrderPaymentState
{
    public static bool IsVerified(Order order) =>
        order.PaidAmount > 0 && order.Payments.Any(payment => payment.Status == PaymentStatus.Completed);

    public static bool IsAwaitingVerification(Order order) =>
        order.Status != OrderStatus.Cancelled && !IsVerified(order)
        && order.Payments.Any(payment => payment.Method == PaymentMethod.Bkash && payment.Status == PaymentStatus.Pending)
        && (!string.IsNullOrWhiteSpace(order.SenderPhoneNumber) || !string.IsNullOrWhiteSpace(order.TransactionId));
}
