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
}
