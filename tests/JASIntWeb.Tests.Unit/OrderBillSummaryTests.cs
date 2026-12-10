using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;

namespace JASIntWeb.Tests.Unit;

public class OrderBillSummaryTests
{
    private static Order CreateOrder(
        OrderStatus status = OrderStatus.Processing,
        decimal subtotal = 3000m,
        decimal delivery = 150m,
        decimal discount = 0m,
        decimal paidAmount = 0m,
        Payment[]? payments = null)
    {
        return new Order
        {
            Id = 10,
            Status = status,
            DeliveryAddressId = 1,
            Subtotal = subtotal,
            DeliveryCharge = delivery,
            DiscountAmount = discount,
            Total = Math.Max(0m, subtotal + delivery - discount),
            PaidAmount = paidAmount,
            PaymentReferenceCode = "JAS1234",
            DeliveryAddress = new DeliveryAddress
            {
                CustomerName = "Tariqul Islam",
                PhoneNumber = "01812121212",
                FullAddress = "House 14, Road 2",
                Thana = "Khulna Sadar",
                City = "Khulna",
                District = "Khulna"
            },
            Items =
            [
                new OrderItem
                {
                    ProductVariantId = 1,
                    ProductName = "Hoco EQ34 Plus",
                    VariantName = "Black",
                    UnitPrice = subtotal,
                    Quantity = 1,
                    LineTotal = subtotal
                }
            ],
            Payments = payments ?? []
        };
    }

    [Test]
    public async Task FromOrder_CodWithVerifiedAdvanceBkash_ComputesRemainingCollectAmountAndRegion()
    {
        var order = CreateOrder(
            subtotal: 3000m,
            delivery: 150m,
            paidAmount: 150m,
            payments:
            [
                new Payment { OrderId = 10, Method = PaymentMethod.Bkash, Status = PaymentStatus.Completed, Amount = 150m }
            ]);
        order.TransactionId = "TRX999111";

        var bill = OrderBillSummary.FromOrder(order);

        await bill.SubTotal.Should().BeEqualTo(3000m);
        await bill.DeliveryCharge.Should().BeEqualTo(150m);
        await bill.GrandTotal.Should().BeEqualTo(3150m);
        await bill.TotalPaid.Should().BeEqualTo(150m);
        await bill.CollectAmount.Should().BeEqualTo(3000m);
        await bill.BalanceStatusLabel.Should().BeEqualTo("CASH ON DELIVERY, COLLECT");
        await bill.PaymentLines.Count.Should().BeEqualTo(1);
        await bill.PaymentLines[0].Label.Should().Contain("TRX999111");
        await bill.RegionLine.Should().BeEqualTo("Khulna Sadar, Khulna");
    }

    [Test]
    public async Task FromOrder_DeliveredAndFullyPaid_ReportsPaidInFull()
    {
        var order = CreateOrder(
            status: OrderStatus.Delivered,
            subtotal: 1200m,
            delivery: 80m,
            paidAmount: 0m,
            payments:
            [
                new Payment { OrderId = 10, Method = PaymentMethod.CashOnDelivery, Status = PaymentStatus.Completed, Amount = 1280m }
            ]);

        var bill = OrderBillSummary.FromOrder(order);

        await bill.TotalPaid.Should().BeEqualTo(1280m);
        await bill.CollectAmount.Should().BeEqualTo(0m);
        await bill.BalanceStatusLabel.Should().BeEqualTo("PAID IN FULL");
    }

    [Test]
    public async Task FromOrder_Cancelled_ZeroesCollectAmount()
    {
        var order = CreateOrder(status: OrderStatus.Cancelled, subtotal: 900m, delivery: 130m);

        var bill = OrderBillSummary.FromOrder(order);

        await bill.CollectAmount.Should().BeEqualTo(0m);
        await bill.BalanceStatusLabel.Should().BeEqualTo("ORDER CANCELLED");
    }

    [Test]
    public async Task Code128Barcode_RenderSvg_GeneratesDeterministicSvg()
    {
        var svg1 = Code128Barcode.RenderSvg("JAS 42");
        var svg2 = Code128Barcode.RenderSvg("JAS 42");

        await svg1.Should().Contain("<svg");
        await svg1.Should().Contain("barcode-code128");
        await svg1.Should().Contain("<rect");
        await svg1.Should().BeEqualTo(svg2);
    }

    [Test]
    public async Task Code128Barcode_RenderSvg_ReturnsEmptyForBlankInput()
    {
        await Code128Barcode.RenderSvg("").Should().BeEqualTo(string.Empty);
        await Code128Barcode.RenderSvg("   ").Should().BeEqualTo(string.Empty);
    }

    [Test]
    public async Task FromOrder_BankTransferCardAndOnlineAdvances_ItemizeAndReduceCollectAmount()
    {
        var bankOrder = CreateOrder(
            subtotal: 5000m,
            delivery: 150m,
            paidAmount: 2000m,
            payments:
            [
                new Payment { OrderId = 10, Method = PaymentMethod.BankTransfer, Status = PaymentStatus.Completed, Amount = 2000m, ExternalReference = "DBBL-1122" }
            ]);

        var bankBill = OrderBillSummary.FromOrder(bankOrder);
        await bankBill.TotalPaid.Should().BeEqualTo(2000m);
        await bankBill.CollectAmount.Should().BeEqualTo(3150m);
        await bankBill.PaymentLines.Count.Should().BeEqualTo(1);
        await bankBill.PaymentLines[0].Label.Should().BeEqualTo("Paid via Bank Transfer (DBBL-1122)");
        await OrderPaymentState.Label(bankOrder).Should().BeEqualTo("Advance received");

        var cardOrder = CreateOrder(
            subtotal: 5000m,
            delivery: 150m,
            paidAmount: 5150m,
            payments:
            [
                new Payment { OrderId = 10, Method = PaymentMethod.Card, Status = PaymentStatus.Completed, Amount = 5150m, ExternalReference = "VISA-4242" }
            ]);

        var cardBill = OrderBillSummary.FromOrder(cardOrder);
        await cardBill.TotalPaid.Should().BeEqualTo(5150m);
        await cardBill.CollectAmount.Should().BeEqualTo(0m);
        await cardBill.PaymentLines[0].Label.Should().BeEqualTo("Paid via Card (VISA-4242)");
        await cardBill.BalanceStatusLabel.Should().BeEqualTo("PAID IN FULL");
    }

    [Test]
    public async Task FromOrder_CombinedAdvancePayments_SumAllCompletedMethods()
    {
        var order = CreateOrder(
            subtotal: 4000m,
            delivery: 100m,
            paidAmount: 2500m,
            payments:
            [
                new Payment { Id = 1, OrderId = 10, Method = PaymentMethod.BankTransfer, Status = PaymentStatus.Completed, Amount = 1500m, ExternalReference = "EBL-101" },
                new Payment { Id = 2, OrderId = 10, Method = PaymentMethod.Online, Status = PaymentStatus.Completed, Amount = 1000m, ExternalReference = "PGW-202" }
            ]);

        var bill = OrderBillSummary.FromOrder(order);

        await bill.TotalPaid.Should().BeEqualTo(2500m);
        await bill.CollectAmount.Should().BeEqualTo(1600m);
        await bill.RemainingDue.Should().BeEqualTo(1600m);
        await bill.PaymentLines.Count.Should().BeEqualTo(2);
        await bill.PaymentLines[0].Label.Should().BeEqualTo("Paid via Bank Transfer (EBL-101)");
        await bill.PaymentLines[1].Label.Should().BeEqualTo("Paid via Online Payment (PGW-202)");
    }

    [Test]
    public async Task FromOrder_PartiallyPaidCancelledOrder_KeepsRemainingDueForPrintableBill()
    {
        var order = CreateOrder(
            status: OrderStatus.Cancelled,
            subtotal: 1429m,
            delivery: 130m,
            paidAmount: 150m,
            payments:
            [
                new Payment { OrderId = 10, Method = PaymentMethod.Bkash, Status = PaymentStatus.Completed, Amount = 150m }
            ]);

        var bill = OrderBillSummary.FromOrder(order);

        await bill.GrandTotal.Should().BeEqualTo(1559m);
        await bill.TotalPaid.Should().BeEqualTo(150m);
        await bill.RemainingDue.Should().BeEqualTo(1409m);
    }
}
