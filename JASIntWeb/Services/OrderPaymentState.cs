namespace JASIntWeb.Services;

public static class OrderPaymentState
{
    public static Payment? VerifiedBkash(Order order) =>
        order.Payments.FirstOrDefault(payment => payment.Method == PaymentMethod.Bkash && payment.Status == PaymentStatus.Completed);

    public static bool IsVerified(Order order) => order.PaidAmount > 0 && VerifiedBkash(order) is not null;

    public static bool IsAwaitingVerification(Order order) =>
        order.Status is not (OrderStatus.Cancelled or OrderStatus.Delivered) && !IsVerified(order)
        && order.Payments.Any(payment => payment.Method == PaymentMethod.Bkash && payment.Status == PaymentStatus.Pending
            && (payment.Amount > 0m || !string.IsNullOrWhiteSpace(order.SenderPhoneNumber) || !string.IsNullOrWhiteSpace(order.TransactionId)));

    public static bool RequiresPaymentBeforeDispatch(Order order) =>
        IsAwaitingVerification(order)
        || order.RequiredAdvanceAmount.GetValueOrDefault() > (IsVerified(order) ? order.PaidAmount : 0m);

    public static decimal BalanceAfterBkash(Order order) =>
        Math.Max(0m, order.Total - (IsVerified(order) ? order.PaidAmount : 0m));

    public static decimal RecordedCodCollection(Order order) =>
        order.Payments.Where(payment => payment.Method == PaymentMethod.CashOnDelivery && payment.Status == PaymentStatus.Completed)
            .Sum(payment => payment.Amount);

    public static string Label(Order order)
    {
        var verified = IsVerified(order);
        if (order.Status == OrderStatus.Cancelled)
            return verified ? "Cancelled · bKash received" : "Order cancelled";
        if (order.Status == OrderStatus.Delivered && BalanceAfterBkash(order) > 0m)
            return RecordedCodCollection(order) > 0m ? "COD collected at delivery" : "Delivered · COD amount not recorded";
        if (IsAwaitingVerification(order)) return "Payment pending";
        if (verified) return BalanceAfterBkash(order) == 0m ? "Payment verified · paid in full" : "Payment verified · bKash advance";
        if (order.Total <= 0m) return "No payment due";
        if (order.Payments.Any(payment => payment.Method == PaymentMethod.Bkash && payment.Status == PaymentStatus.Pending))
            return "Payment pending";
        return "Cash on delivery";
    }
}
