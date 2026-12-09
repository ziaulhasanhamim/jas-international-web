namespace JASIntWeb.Services;

public static class OrderPaymentState
{
    public static bool IsAdvanceMethod(PaymentMethod method) =>
        method is PaymentMethod.Bkash or PaymentMethod.BankTransfer or PaymentMethod.Card or PaymentMethod.Online;

    public static string MethodLabel(PaymentMethod method) => method switch
    {
        PaymentMethod.Bkash => "bKash",
        PaymentMethod.BankTransfer => "Bank Transfer",
        PaymentMethod.Card => "Card",
        PaymentMethod.Online => "Online Payment",
        PaymentMethod.CashOnDelivery => "Cash on Delivery",
        _ => method.ToString()
    };

    public static IEnumerable<Payment> CompletedAdvancePayments(Order order) =>
        order.Payments
            .Where(p => p.Status == PaymentStatus.Completed && IsAdvanceMethod(p.Method))
            .OrderBy(p => p.CreatedAt)
            .ThenBy(p => p.Id);

    public static Payment? VerifiedBkash(Order order) =>
        order.Payments.FirstOrDefault(payment => payment.Method == PaymentMethod.Bkash && payment.Status == PaymentStatus.Completed);

    public static decimal TotalAdvancePaid(Order order)
    {
        decimal total = 0m;
        foreach (var payment in CompletedAdvancePayments(order))
        {
            var amount = payment.Amount > 0m
                ? payment.Amount
                : (payment.Method == PaymentMethod.Bkash && order.PaidAmount > 0m ? order.PaidAmount : 0m);
            total += amount;
        }
        return total;
    }

    public static bool IsVerified(Order order) => TotalAdvancePaid(order) > 0m;

    public static bool IsAwaitingVerification(Order order) =>
        order.Status is not (OrderStatus.Cancelled or OrderStatus.Delivered) && !IsVerified(order)
        && order.Payments.Any(payment => payment.Method == PaymentMethod.Bkash && payment.Status == PaymentStatus.Pending
            && (payment.Amount > 0m || !string.IsNullOrWhiteSpace(order.SenderPhoneNumber) || !string.IsNullOrWhiteSpace(order.TransactionId)));

    public static bool RequiresPaymentBeforeDispatch(Order order) =>
        IsAwaitingVerification(order)
        || order.RequiredAdvanceAmount.GetValueOrDefault() > TotalAdvancePaid(order);

    public static decimal BalanceAfterBkash(Order order) =>
        Math.Max(0m, order.Total - TotalAdvancePaid(order));

    public static decimal RecordedCodCollection(Order order) =>
        order.Payments.Where(payment => payment.Method == PaymentMethod.CashOnDelivery && payment.Status == PaymentStatus.Completed)
            .Sum(payment => payment.Amount);

    public static string Label(Order order)
    {
        var advances = CompletedAdvancePayments(order).ToList();
        var verified = TotalAdvancePaid(order) > 0m;
        var hasBkashOnly = advances.Count > 0 && advances.All(p => p.Method == PaymentMethod.Bkash);

        if (order.Status == OrderStatus.Cancelled)
            return verified ? (hasBkashOnly ? "Cancelled · bKash received" : "Cancelled · advance received") : "Order cancelled";
        if (order.Status == OrderStatus.Delivered && BalanceAfterBkash(order) > 0m)
            return RecordedCodCollection(order) > 0m ? "COD collected at delivery" : "Delivered · COD amount not recorded";
        if (IsAwaitingVerification(order)) return "Payment pending";
        if (verified)
        {
            if (BalanceAfterBkash(order) == 0m) return "Payment verified · paid in full";
            return hasBkashOnly ? "Payment verified · bKash advance" : "Advance received";
        }
        if (order.Total <= 0m) return "No payment due";
        if (order.Payments.Any(payment => payment.Method == PaymentMethod.Bkash && payment.Status == PaymentStatus.Pending))
            return "Payment pending";
        return "Cash on delivery";
    }
}
