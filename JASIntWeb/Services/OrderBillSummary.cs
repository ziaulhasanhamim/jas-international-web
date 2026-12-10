namespace JASIntWeb.Services;

public sealed record OrderBillPaymentLine(string Label, decimal Amount);

public sealed record OrderBillSummary(
    int OrderId,
    DateTimeOffset CreatedAtBdt,
    string CustomerName,
    string CustomerPhone,
    string? CustomerEmail,
    string StreetAddress,
    string RegionLine,
    int TotalQuantity,
    decimal SubTotal,
    decimal DiscountAmount,
    string? CouponCode,
    decimal DeliveryCharge,
    decimal GrandTotal,
    IReadOnlyList<OrderBillPaymentLine> PaymentLines,
    decimal TotalPaid,
    decimal CollectAmount,
    bool IsCancelled,
    bool IsDelivered,
    bool IsAwaitingVerification,
    string BalanceStatusLabel,
    string PaymentStatusLabel,
    string? CourierName,
    string? CourierTrackingId,
    string? ConsignmentId,
    string? PaymentReferenceCode,
    string ShortToken)
{
    public string InvoiceDateText => CreatedAtBdt.ToString("dd/MM/yyyy");
    public string InvoiceTimeText => CreatedAtBdt.ToString("hh:mm:ss tt");
    public string ThermalDateTimeText => CreatedAtBdt.ToString("dd.MM.yyyy hh:mm:ss tt");
    public string BarcodeLabel => $"JAS {OrderId}";
    public decimal RemainingDue => Math.Max(0m, GrandTotal - TotalPaid);

    public static OrderBillSummary FromOrder(Order order)
    {
        var itemsSubtotal = order.Items.Count > 0
            ? order.Items.Sum(i => i.LineTotal)
            : order.Subtotal;
        var totalQty = order.Items.Sum(i => i.Quantity);

        var codCollected = OrderPaymentState.RecordedCodCollection(order);

        var paymentLines = new List<OrderBillPaymentLine>();
        foreach (var payment in OrderPaymentState.CompletedAdvancePayments(order))
        {
            var amount = payment.Amount > 0m
                ? payment.Amount
                : (payment.Method == PaymentMethod.Bkash ? order.PaidAmount : 0m);
            if (amount <= 0m) continue;

            var reference = !string.IsNullOrWhiteSpace(payment.ExternalReference)
                ? payment.ExternalReference.Trim()
                : (payment.Method == PaymentMethod.Bkash && !string.IsNullOrWhiteSpace(order.TransactionId)
                    ? order.TransactionId.Trim()
                    : null);
            var methodName = OrderPaymentState.MethodLabel(payment.Method);
            var label = reference is not null ? $"Paid via {methodName} ({reference})" : $"Paid via {methodName}";
            paymentLines.Add(new OrderBillPaymentLine(label, amount));
        }

        if (paymentLines.Count == 0 && order.PaidAmount > 0m)
        {
            paymentLines.Add(new OrderBillPaymentLine("Paid in Advance", order.PaidAmount));
        }

        if (codCollected > 0m)
        {
            paymentLines.Add(new OrderBillPaymentLine("Paid via Cash on Delivery", codCollected));
        }

        var totalPaid = paymentLines.Sum(l => l.Amount);
        var isCancelled = order.Status == OrderStatus.Cancelled;
        var isDelivered = order.Status == OrderStatus.Delivered;
        var isAwaiting = OrderPaymentState.IsAwaitingVerification(order);
        var collectAmount = isCancelled ? 0m : Math.Max(0m, order.Total - totalPaid);

        string balanceStatusLabel;
        if (isCancelled)
        {
            balanceStatusLabel = "ORDER CANCELLED";
        }
        else if (isAwaiting)
        {
            balanceStatusLabel = "PENDING BKASH REVIEW";
        }
        else if (collectAmount > 0m)
        {
            balanceStatusLabel = "CASH ON DELIVERY, COLLECT";
        }
        else
        {
            balanceStatusLabel = "PAID IN FULL";
        }

        var addr = order.DeliveryAddress;
        var regionParts = new List<string>();
        foreach (var part in new[] { addr?.Thana, addr?.City, addr?.District })
        {
            if (!string.IsNullOrWhiteSpace(part))
            {
                var trimmed = part.Trim();
                if (!regionParts.Any(p => string.Equals(p, trimmed, StringComparison.OrdinalIgnoreCase)))
                {
                    regionParts.Add(trimmed);
                }
            }
        }

        return new OrderBillSummary(
            OrderId: order.Id,
            CreatedAtBdt: order.CreatedAt.ToOffset(TimeSpan.FromHours(6)),
            CustomerName: string.IsNullOrWhiteSpace(addr?.CustomerName) ? "Customer" : addr.CustomerName.Trim(),
            CustomerPhone: string.IsNullOrWhiteSpace(addr?.PhoneNumber) ? "-" : addr.PhoneNumber.Trim(),
            CustomerEmail: string.IsNullOrWhiteSpace(addr?.Email) ? null : addr.Email.Trim(),
            StreetAddress: string.IsNullOrWhiteSpace(addr?.FullAddress) ? "-" : addr.FullAddress.Trim(),
            RegionLine: string.Join(", ", regionParts),
            TotalQuantity: totalQty,
            SubTotal: itemsSubtotal,
            DiscountAmount: order.DiscountAmount,
            CouponCode: string.IsNullOrWhiteSpace(order.CouponCode) ? null : order.CouponCode.Trim(),
            DeliveryCharge: order.DeliveryCharge,
            GrandTotal: order.Total,
            PaymentLines: paymentLines,
            TotalPaid: totalPaid,
            CollectAmount: collectAmount,
            IsCancelled: isCancelled,
            IsDelivered: isDelivered,
            IsAwaitingVerification: isAwaiting,
            BalanceStatusLabel: balanceStatusLabel,
            PaymentStatusLabel: OrderPaymentState.Label(order),
            CourierName: string.IsNullOrWhiteSpace(order.CourierName) ? null : order.CourierName.Trim(),
            CourierTrackingId: string.IsNullOrWhiteSpace(order.CourierTrackingId) ? null : order.CourierTrackingId.Trim(),
            ConsignmentId: string.IsNullOrWhiteSpace(order.ConsignmentId) ? null : order.ConsignmentId.Trim(),
            PaymentReferenceCode: string.IsNullOrWhiteSpace(order.PaymentReferenceCode) ? null : order.PaymentReferenceCode.Trim(),
            ShortToken: order.PublicToken.ToString()[..8].ToUpperInvariant());
    }
}
