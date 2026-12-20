using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using JASIntWeb.Endpoints;
using JASIntWeb.Helpers;
using JASIntWeb.Client.Dtos;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration;

public class OrderEndpointsIntegrationTests : JasIntegrationTestBase
{
    [Test]
    public async Task PendingPayment_OrderHistoryAndReceiptRemainAvailableBeforeDetails()
    {
        var placed = await PlaceOrderAsync("BkashAdvance");
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var order = await db.Orders.Include(o => o.Payments).SingleAsync(o => o.Id == placed.OrderId);
        order.SenderPhoneNumber = null;
        order.TransactionId = null;
        order.Payments.Single().Amount = 0m;
        await db.SaveChangesAsync();

        using var client = AnonymousClient;
        var response = await client.PostAsJsonAsync("/api/orders/device-status", new DeviceOrdersQuery([placed.PublicToken]));
        var history = await response.Content.ReadFromJsonAsync<List<DeviceOrderDto>>();
        await history!.Count.Should().BeEqualTo(1);
        await history[0].IsVerified.Should().BeFalse();
        await history[0].PaymentLabel.Should().BeEqualTo("Payment pending");
        var receipt = await client.GetStringAsync($"/order/{placed.PublicToken}");
        await receipt.Should().Contain("Payment pending");
        await receipt.Should().Contain("Your order is saved.");
        await receipt.Contains("Payment verified").Should().BeFalse();
        var waiting = await client.GetStringAsync($"/payment-verification?token={placed.PublicToken}");
        await waiting.Should().Contain("Waiting to receive your payment");
        await waiting.Should().Contain("payment-wait-spinner");
        await waiting.Should().Contain("data-record-order-token");
    }

    [Test]
    public async Task PaymentSse_EmitsVerificationThenReceiptShowsVerified()
    {
        var placed = await PlaceOrderAsync("BkashAdvance");
        using var client = AnonymousClient;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var response = await client.GetAsync($"/api/orders/payment-sse?token={placed.PublicToken}", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        async Task<OrderPaymentSseDto> NextUpdate()
        {
            while (await reader.ReadLineAsync(timeout.Token) is { } line)
                if (line.StartsWith("data: ", StringComparison.Ordinal))
                    return JsonSerializer.Deserialize<OrderPaymentSseDto>(line[6..], new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            throw new InvalidOperationException("Payment stream ended before verification.");
        }
        await (await NextUpdate()).IsPaymentVerified.Should().BeFalse();
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        await (await shop.VerifyPaymentAsync(placed.OrderId)).IsSuccess.Should().BeTrue();
        await (await NextUpdate()).IsPaymentVerified.Should().BeTrue();
        var receipt = await client.GetStringAsync($"/order/{placed.PublicToken}");
        await receipt.Should().Contain("Payment verified");
        await WebUtility.HtmlDecode(receipt).Should().Contain("We’ve received and verified");
        await receipt.Contains("Payment pending").Should().BeFalse();
        var history = await (await client.PostAsJsonAsync("/api/orders/device-status", new DeviceOrdersQuery([placed.PublicToken])))
            .Content.ReadFromJsonAsync<List<DeviceOrderDto>>();
        await history![0].IsVerified.Should().BeTrue();
        await history[0].PaymentLabel!.Should().Contain("Payment verified");
    }

    [Test]
    public async Task CodReceiptAndHistory_DoNotClaimOnlinePaymentPending()
    {
        var placed = await PlaceOrderAsync("COD");
        using var client = AnonymousClient;
        var receipt = await client.GetStringAsync($"/order/{placed.PublicToken}");
        await receipt.Should().Contain("Cash on delivery");
        await receipt.Contains("Payment pending").Should().BeFalse();
        var history = await (await client.PostAsJsonAsync("/api/orders/device-status", new DeviceOrdersQuery([placed.PublicToken])))
            .Content.ReadFromJsonAsync<List<DeviceOrderDto>>();
        await history![0].PaymentLabel.Should().BeEqualTo("Cash on delivery");
    }

    [Test]
    public async Task GetOrderStatus_ForNonExistentOrder_Returns404NotFound()
    {
        var client = Factory.CreateClient();
        var response = await client.GetAsync("/api/orders/999999/status");

        await ((int)response.StatusCode).Should().BeEqualTo(404);
    }

    [Test]
    public async Task AdminOrderPage_CanViewAndSwitchStatusFromPendingToProcessing()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var admin = scope.ServiceProvider.GetRequiredService<AdminService>();

        var order = await db.Orders.FirstOrDefaultAsync(o => o.Status == OrderStatus.Pending);
        if (order == null)
        {
            var address = new DeliveryAddress
            {
                CustomerName = "Test Customer",
                PhoneNumber = "01711000000",
                FullAddress = "Test Address",
                City = "Khulna",
                District = "Khulna"
            };
            db.DeliveryAddresses.Add(address);
            await db.SaveChangesAsync();

            order = new Order
            {
                Status = OrderStatus.Pending,
                DeliveryAddressId = address.Id,
                Subtotal = 1000,
                DeliveryCharge = 80,
                Total = 1080
            };
            db.Orders.Add(order);
            await db.SaveChangesAsync();
        }

        // Verify GET /admin/orders/{id} returns OK and does NOT render "was not found" (no flash)
        var getResponse = await AdminClient.GetAsync($"/admin/orders/{order.Id}");
        await getResponse.IsSuccessStatusCode.Should().BeTrue();
        var html = await getResponse.Content.ReadAsStringAsync();
        await html.Contains($"Order #{order.Id}").Should().BeTrue();
        await html.Contains($"Order #{order.Id} was not found.").Should().BeFalse();

        // Switch status from Pending to Processing
        var editForm = new OrderEditForm
        {
            Id = order.Id,
            Status = "Processing",
            CourierName = "Steadfast Courier",
            CourierTrackingId = "ST-123456",
            AdminNotes = "Packaged with fragile sticker"
        };
        await admin.ChangeOrderAsync(editForm);

        // Verify database state
        var updated = await db.Orders.Include(o => o.TimelineEvents).AsNoTracking().SingleAsync(o => o.Id == order.Id);
        await updated.Status.Should().BeEqualTo(OrderStatus.Processing);
        await updated.CourierName.Should().BeEqualTo("Steadfast Courier");
        await updated.CourierTrackingId.Should().BeEqualTo("ST-123456");
        await updated.AdminNotes.Should().BeEqualTo("Packaged with fragile sticker");
        await updated.TimelineEvents.Any(e => e.Title.Contains("Processing")).Should().BeTrue();
    }

    [Test]
    public async Task AdminPaymentForm_WithRealAntiforgery_ReturnsVerifiedReceiptToReview()
    {
        var order = await PlaceOrderAsync("BkashAdvance");
        using var factory = new RealAntiforgeryFactory();
        using var client = factory.CreateAdminClient();
        var path = $"/admin/orders/{order.OrderId}";

        await SubmitPaymentAction("verify", "bKash receipt verified.");
        await SubmitPaymentAction("unverify", "bKash receipt returned to verification.");

        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var updated = await db.Orders.AsNoTracking().Include(o => o.Payments).Include(o => o.TimelineEvents)
            .SingleAsync(o => o.Id == order.OrderId);
        await updated.Status.Should().BeEqualTo(OrderStatus.Pending);
        await updated.PaidAmount.Should().BeEqualTo(0m);
        await updated.CodAmountToCollect.Should().BeEqualTo(updated.Total);
        var payment = updated.Payments.Single();
        await payment.Status.Should().BeEqualTo(PaymentStatus.Pending);
        await (payment.Amount > 0m).Should().BeTrue();
        await payment.ExternalReference.Should().BeEqualTo("VERIFY12345");
        await updated.TimelineEvents.Count(e => e.Title == "Payment Marked Unverified").Should().BeEqualTo(1);

        async Task SubmitPaymentAction(string action, string notice)
        {
            var html = await client.GetStringAsync(path);
            var form = Regex.Matches(html, @"<form\b[\s\S]*?</form>")
                .Single(match => match.Value.Contains("value=\"order-payment-action\"")).Value;
            var fields = Regex.Matches(form, @"<input\b[^>]*>")
                .Select(input => (
                    Name: Regex.Match(input.Value, "name=\"([^\"]+)\"").Groups[1].Value,
                    Value: WebUtility.HtmlDecode(Regex.Match(input.Value, "value=\"([^\"]*)\"").Groups[1].Value)))
                .Where(field => field.Name.Length > 0)
                .ToDictionary(field => field.Name, field => field.Value);
            fields["PaymentAction"] = action;
            using var response = await client.PostAsync(path, new FormUrlEncodedContent(fields));
            await response.IsSuccessStatusCode.Should().BeTrue();
            await (await response.Content.ReadAsStringAsync()).Should().Contain(notice);
        }
    }

    [Test]
    public async Task FullCod_SkipsVerificationAndRecordsCashWhenDelivered()
    {
        var order = await PlaceOrderAsync("COD");
        using var client = AdminClient;
        var html = await client.GetStringAsync($"/admin/orders/{order.OrderId}");
        await html.Should().Contain("Collect on delivery");
        await html.Contains("Verify bKash receipt").Should().BeFalse();
        await html.Contains("Mark as Unverified").Should().BeFalse();

        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        await (await shop.VerifyPaymentAsync(order.OrderId)).IsFailure.Should().BeTrue();
        var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
        await admin.ChangeOrderAsync(new OrderEditForm { Id = order.OrderId, Status = "InTransit" });
        await admin.ChangeOrderAsync(new OrderEditForm { Id = order.OrderId, Status = "Delivered" });

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var delivered = await db.Orders.AsNoTracking().Include(o => o.Payments).SingleAsync(o => o.Id == order.OrderId);
        await delivered.PaidAmount.Should().BeEqualTo(0m);
        var collection = delivered.Payments.Single();
        await collection.Method.Should().BeEqualTo(PaymentMethod.CashOnDelivery);
        await collection.Status.Should().BeEqualTo(PaymentStatus.Completed);
        await collection.Amount.Should().BeEqualTo(delivered.Total);
        using var customer = AnonymousClient;
        await (await customer.GetStringAsync($"/order/{order.PublicToken}")).Should().Contain("COD collected at delivery");
    }

    [Test]
    public async Task VerifiedAdvance_TrackingStreamsDispatchAndDeliveryAndRecordsRemainingCash()
    {
        var order = await PlaceOrderAsync("BkashAdvance");
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var verified = (await shop.VerifyPaymentAsync(order.OrderId)).Unwrap();
        var advance = verified.PaidAmount;

        using var client = AnonymousClient;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var response = await client.GetAsync($"/api/orders/{order.PublicToken}/sse", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        async Task<OrderPaymentSseDto> NextUpdate()
        {
            while (await reader.ReadLineAsync(timeout.Token) is { } line)
            {
                if (line.StartsWith("data: ", StringComparison.Ordinal))
                    return JsonSerializer.Deserialize<OrderPaymentSseDto>(line[6..], jsonOptions)!;
            }
            throw new InvalidOperationException("The order stream closed before the update arrived.");
        }

        var initial = await NextUpdate();
        await initial.IsPaymentVerified.Should().BeTrue();
        await initial.Status.Should().BeEqualTo("Pending");

        var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
        var dispatch = new OrderEditForm
        {
            Id = order.OrderId, Status = "InTransit", CourierName = "Steadfast Courier",
            CourierTrackingId = "ST-12345", CourierTrackingUrl = "https://steadfast.com.bd/t/ST-12345"
        };
        await admin.ChangeOrderAsync(dispatch);
        await (await NextUpdate()).Status.Should().BeEqualTo("InTransit");
        await (await client.GetStringAsync($"/order/{order.PublicToken}")).Should().Contain("Track with courier");

        dispatch.Status = "Delivered";
        await admin.ChangeOrderAsync(dispatch);
        await (await NextUpdate()).Status.Should().BeEqualTo("Delivered");

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var delivered = await db.Orders.AsNoTracking().Include(o => o.Payments).SingleAsync(o => o.Id == order.OrderId);
        await delivered.PaidAmount.Should().BeEqualTo(advance);
        await OrderPaymentState.RecordedCodCollection(delivered).Should().BeEqualTo(delivered.Total - advance);
        await (await shop.UnverifyPaymentAsync(order.OrderId)).IsFailure.Should().BeTrue();
    }

    [Test]
    [Arguments(OrderStatus.Delivered)]
    [Arguments(OrderStatus.Cancelled)]
    public async Task VerifiedFullPayment_KeepsBkashReceiptAndHasNoCashToCollect(OrderStatus finalStatus)
    {
        var order = await PlaceOrderAsync("FullPayment");
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var verified = (await shop.VerifyPaymentAsync(order.OrderId)).Unwrap();
        await verified.PaidAmount.Should().BeEqualTo(order.Total);

        var admin = scope.ServiceProvider.GetRequiredService<AdminService>();
        await admin.ChangeOrderAsync(new OrderEditForm { Id = order.OrderId, Status = "Processing" });
        await admin.ChangeOrderAsync(new OrderEditForm { Id = order.OrderId, Status = finalStatus.ToString() });

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var closed = await db.Orders.AsNoTracking().Include(o => o.Payments).SingleAsync(o => o.Id == order.OrderId);
        await closed.Status.Should().BeEqualTo(finalStatus);
        await closed.CodAmountToCollect.Should().BeEqualTo(0m);
        await closed.PaidAmount.Should().BeEqualTo(order.Total);
        var receipt = closed.Payments.Single();
        await receipt.Method.Should().BeEqualTo(PaymentMethod.Bkash);
        await receipt.Status.Should().BeEqualTo(PaymentStatus.Completed);
    }

    [Test]
    public async Task AdminInvoice_RequiresAdmin_AndRendersA4AndThermalFormats()
    {
        var order = await PlaceOrderAsync("COD");

        using var anon = Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        var anonRes = await anon.GetAsync($"/admin/orders/{order.OrderId}/invoice");
        await (anonRes.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden).Should().BeTrue();

        using var admin = AdminClient;
        var orderDetailsHtml = await admin.GetStringAsync($"/admin/orders/{order.OrderId}");
        await orderDetailsHtml.Should().Contain($"/admin/orders/{order.OrderId}/label");
        await orderDetailsHtml.Should().Contain("Courier Label");

        var a4Html = await admin.GetStringAsync($"/admin/orders/{order.OrderId}/invoice?format=a4");
        await a4Html.Should().Contain($"INVOICE : {order.OrderId}");
        await a4Html.Should().Contain("JAS International");
        await a4Html.Should().Contain("www.jasinternational.com.bd");
        await a4Html.Should().NotContain("Authentic Tech &amp; Gadgets");
        await a4Html.Should().NotContain("Store Management");
        await a4Html.Should().NotContain("PAYMENT STATUS");
        await a4Html.Should().Contain("/jas-logo.png");
        await a4Html.Should().Contain("info@jasinternational.com.bd");
        await a4Html.Should().Contain("TOTAL QNTY");
        await a4Html.Should().Contain("Mini Invoice");
        await a4Html.Should().Contain("barcode-code128");
        await a4Html.Should().Contain($"JAS {order.OrderId}");
        await a4Html.Should().Contain("data-view-mode=\"a4\"");
        await a4Html.Should().Contain("data-view-mode=\"thermal\"");
        await a4Html.Should().Contain("id=\"invoice-a4-sheet\" class=\"invoice-sheet w-full min-w-0 max-w-full rounded-xl p-4 sm:p-10 print:p-10 border border-slate-200 relative block\"");
        await a4Html.Should().Contain("id=\"invoice-thermal-sheet\" class=\"thermal-sheet w-full max-w-full rounded-xl p-4 sm:p-5 border border-slate-200 relative hidden\"");
        await a4Html.Should().Contain("size: A4 portrait");

        var thermalHtml = await admin.GetStringAsync($"/admin/orders/{order.OrderId}/invoice?format=thermal");
        await thermalHtml.Should().Contain("www.jasinternational.com.bd");
        await thermalHtml.Should().NotContain("Payment Status");
        await thermalHtml.Should().Contain("id=\"invoice-a4-sheet\" class=\"invoice-sheet w-full min-w-0 max-w-full rounded-xl p-4 sm:p-10 print:p-10 border border-slate-200 relative hidden\"");
        await thermalHtml.Should().Contain("id=\"invoice-thermal-sheet\" class=\"thermal-sheet w-full max-w-full rounded-xl p-4 sm:p-5 border border-slate-200 relative block\"");
        await thermalHtml.Should().Contain("size: 80mm auto");

        var anonLabelRes = await anon.GetAsync($"/admin/orders/{order.OrderId}/label");
        await (anonLabelRes.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden).Should().BeTrue();

        await using (var labelScope = CreateScope())
        {
            var adminSvc = labelScope.ServiceProvider.GetRequiredService<AdminService>();
            var scopeDb = labelScope.ServiceProvider.GetRequiredService<AppDbContext>();
            await adminSvc.SaveCourierFraudSettingsAsync(new CourierFraudSettingsInput
            {
                SteadfastMerchantId = "WLUJXQWU"
            });
            await scopeDb.Orders.Where(o => o.Id == order.OrderId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.CourierName, "Steadfast Courier")
                    .SetProperty(o => o.ConsignmentId, "334804064")
                    .SetProperty(o => o.CourierTrackingId, "SFR261217TEST"));
        }

        var labelHtml = await admin.GetStringAsync($"/admin/orders/{order.OrderId}/label");
        await labelHtml.Should().Contain("id=\"parcel-label-sheet\"");
        await labelHtml.Should().Contain("parcel-label-header");
        await labelHtml.Should().Contain("parcel-label-footer");
        await labelHtml.Should().Contain("334804064");
        await labelHtml.Should().Contain("Consignment ID");
        await labelHtml.Should().Contain("barcode-code128");
        await labelHtml.Should().Contain("barcode-qr");
        await labelHtml.Should().Contain("Merchant ID:");
        await labelHtml.Should().Contain("WLUJXQWU");
        await labelHtml.Should().Contain($"JAS-{order.OrderId}");
        await labelHtml.Should().Contain("CASH ON DELIVERY");
        await labelHtml.Should().Contain("size: auto; margin: 0;");
        await labelHtml.Should().Contain("data-label-active-mode=\"sticker\"");
        await labelHtml.Should().Contain("data-label-mode=\"2x3\"");

        var compactLabelHtml = await admin.GetStringAsync($"/admin/orders/{order.OrderId}/label?mode=2x3");
        await compactLabelHtml.Should().Contain("data-label-active-mode=\"2x3\"");
        await compactLabelHtml.Should().Contain("size: auto; margin: 0;");
        await compactLabelHtml.Should().Contain("id=\"parcel-label-warning\"");
        await compactLabelHtml.Should().Contain("barcode-code128");
        await compactLabelHtml.Should().Contain("barcode-qr");
        await compactLabelHtml.Should().Contain("CASH ON DELIVERY");

        var longLabelHtml = await admin.GetStringAsync($"/admin/orders/{order.OrderId}/label?mode=long");
        await longLabelHtml.Should().Contain("data-label-active-mode=\"long\"");
        await longLabelHtml.Should().Contain("size: auto; margin: 0;");

        var a4LabelHtml = await admin.GetStringAsync($"/admin/orders/{order.OrderId}/label?mode=a4");
        await a4LabelHtml.Should().Contain("data-label-active-mode=\"a4\"");
        await a4LabelHtml.Should().Contain("size: A4 portrait");

        var thermalLabelHtml = await admin.GetStringAsync($"/admin/orders/{order.OrderId}/label?mode=thermal");
        await thermalLabelHtml.Should().Contain("size: auto; margin: 0;");
        await thermalLabelHtml.Should().Contain("data-label-active-mode=\"thermal\"");
    }

    [Test]
    public async Task AdminInvoice_ShowsRecordedBankTransferAndOnlineAdvancePayments()
    {
        var order = await PlaceOrderAsync("COD");

        await using (var scope = CreateScope())
        {
            var adminService = scope.ServiceProvider.GetRequiredService<AdminService>();
            await adminService.RecordAdvancePaymentAsync(order.OrderId, PaymentMethod.BankTransfer, 1000m, "EBL-99881");
            await adminService.RecordAdvancePaymentAsync(order.OrderId, PaymentMethod.Online, 500m, "SSL-7721");
        }

        decimal expectedCollect;
        await using (var verifyScope = CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var updated = await db.Orders.SingleAsync(o => o.Id == order.OrderId);
            expectedCollect = Math.Max(0m, updated.Total - 1500m);
        }

        using var admin = AdminClient;
        var a4DefaultHtml = await admin.GetStringAsync($"/admin/orders/{order.OrderId}/invoice?format=a4");
        await a4DefaultHtml.Should().Contain("PAYMENT");
        await a4DefaultHtml.Should().Contain("1,500.00");
        await a4DefaultHtml.Should().Contain("CASH ON DELIVERY, COLLECT");
        await a4DefaultHtml.Should().Contain(expectedCollect.ToString("N2"));
        await a4DefaultHtml.Should().NotContain("PAID IN FULL");
        await a4DefaultHtml.Should().NotContain("Paid via Bank Transfer (EBL-99881)");

        var thermalDefaultHtml = await admin.GetStringAsync($"/admin/orders/{order.OrderId}/invoice?format=thermal");
        await thermalDefaultHtml.Should().Contain("1,500.00");
        await thermalDefaultHtml.Should().Contain(expectedCollect.ToString("N2"));
        await thermalDefaultHtml.Should().NotContain("Paid in Full");
        await thermalDefaultHtml.Should().NotContain("Paid via Bank Transfer (EBL-99881)");

        try
        {
            await using (var customScope = CreateScope())
            {
                var adminService = customScope.ServiceProvider.GetRequiredService<AdminService>();
                await adminService.SaveAppCustomizationAsync(new AppCustomization
                {
                    ShowPaymentBreakdownInBill = true,
                    SupportHotline = "01999887766",
                    InvoiceHeaderSubtitle = "Official Sales Bill",
                    InvoiceFooterNote = "12-month official warranty.",
                    ShowSignaturesOnA4Bill = true
                }, null, null);
            }

            var a4Html = await admin.GetStringAsync($"/admin/orders/{order.OrderId}/invoice?format=a4");
            await a4Html.Should().Contain("PAYMENT");
            await a4Html.Should().Contain("Paid via Bank Transfer (EBL-99881)");
            await a4Html.Should().Contain("Paid via Online Payment (SSL-7721)");
            await (a4Html.IndexOf(">PAYMENT<", StringComparison.Ordinal) < a4Html.IndexOf("Paid via Bank Transfer (EBL-99881)", StringComparison.Ordinal)).Should().BeTrue();
            await a4Html.Should().Contain("01999887766");
            await a4Html.Should().Contain("Official Sales Bill");
            await a4Html.Should().Contain("12-month official warranty.");
            await a4Html.Should().Contain("1,500.00");
            await a4Html.Should().Contain("CASH ON DELIVERY, COLLECT");
            await a4Html.Should().Contain(expectedCollect.ToString("N2"));
            await a4Html.Should().NotContain("PAID IN FULL");

            var thermalHtml = await admin.GetStringAsync($"/admin/orders/{order.OrderId}/invoice?format=thermal");
            var thermalStart = thermalHtml.IndexOf("id=\"invoice-thermal-sheet\"", StringComparison.Ordinal);
            await thermalStart.Should().BeGreaterThan(0);
            await thermalHtml.Should().Contain("Paid via Bank Transfer (EBL-99881)");
            await thermalHtml.Should().Contain("Paid via Online Payment (SSL-7721)");
            await (thermalHtml.IndexOf("<span>Paid</span>", thermalStart, StringComparison.Ordinal)
                < thermalHtml.IndexOf("Paid via Bank Transfer (EBL-99881)", thermalStart, StringComparison.Ordinal)).Should().BeTrue();
            await thermalHtml.Should().Contain("1,500.00");
            await thermalHtml.Should().Contain(expectedCollect.ToString("N2"));
            await thermalHtml.Should().NotContain("Paid in Full");

            // Even if order status is Cancelled or Pending review, partially paid bill must show COD balance, never PAID IN FULL
            await using (var cancelScope = CreateScope())
            {
                var db = cancelScope.ServiceProvider.GetRequiredService<AppDbContext>();
                var entity = await db.Orders.SingleAsync(o => o.Id == order.OrderId);
                entity.Status = OrderStatus.Cancelled;
                await db.SaveChangesAsync();
            }
            var cancelledHtml = await admin.GetStringAsync($"/admin/orders/{order.OrderId}/invoice?format=a4");
            await cancelledHtml.Should().Contain("CASH ON DELIVERY, COLLECT");
            await cancelledHtml.Should().Contain(expectedCollect.ToString("N2"));
            await cancelledHtml.Should().NotContain("PAID IN FULL");
        }
        finally
        {
            await using var resetScope = CreateScope();
            var adminService = resetScope.ServiceProvider.GetRequiredService<AdminService>();
            await adminService.SaveAppCustomizationAsync(new AppCustomization(), null, null);
        }
    }

    [Test]
    public async Task AppCustomizationAdmin_RequiresAdmin_AndRendersSettingsPage()
    {
        using var anon = Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        var anonRes = await anon.GetAsync("/admin/settings/customization");
        await (anonRes.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden).Should().BeTrue();

        using var admin = AdminClient;
        var html = await admin.GetStringAsync("/admin/settings/customization");
        await html.Should().Contain("App Settings &amp; Customization");
        await html.Should().Contain("ShowPaymentBreakdownInBill");
        await html.Should().Contain("JAS International");
        await html.Should().Contain("01711465078");
        await html.Should().Contain("info@jasinternational.com.bd");
        await html.Should().Contain("Khulna Shopping Complex, 3rd Floor, Dakbangla");
        await html.Should().Contain("8801711465078");
        await html.Should().Contain("www.jasinternational.com.bd");
    }

    [Test]
    public async Task AppCustomizationAdmin_RealAntiforgeryPost_SavesSettingsAndHasSingleToken()
    {
        using var factory = new RealAntiforgeryFactory();
        using var admin = factory.CreateAdminClient();

        try
        {
            var html = await admin.GetStringAsync("/admin/settings/customization");
            var formHtml = Regex.Matches(html, @"<form\b[\s\S]*?</form>")
                .Single(match => match.Value.Contains("value=\"app-customization\"")).Value;

            // Ensure Blazor SSR did not emit a duplicate __RequestVerificationToken input (which triggers HTTP 400)
            var tokenCount = Regex.Matches(formHtml, "name=\"__RequestVerificationToken\"").Count;
            await tokenCount.Should().BeEqualTo(1);

            var fields = Regex.Matches(formHtml, @"<input\b[^>]*>")
                .Select(input => (
                    Name: Regex.Match(input.Value, "name=\"([^\"]+)\"").Groups[1].Value,
                    Value: WebUtility.HtmlDecode(Regex.Match(input.Value, "value=\"([^\"]*)\"").Groups[1].Value),
                    Type: Regex.Match(input.Value, "type=\"([^\"]*)\"").Groups[1].Value,
                    Checked: Regex.IsMatch(input.Value, @"\schecked(\b|=)")))
                .Where(field => field.Name.Length > 0 && (field.Type != "checkbox" || field.Checked))
                .GroupBy(field => field.Name)
                .ToDictionary(group => group.Key, group => group.First().Value);

            fields["form.ShowPaymentBreakdownInBill"] = "true";
            fields["form.StoreName"] = "JAS International";

            using var response = await admin.PostAsync("/admin/settings/customization", new FormUrlEncodedContent(fields));
            await response.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
            var responseHtml = await response.Content.ReadAsStringAsync();
            await responseHtml.Should().Contain("Customization Saved!");

            await using var scope = CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var saved = await db.DeliverySettings.AsNoTracking().SingleAsync();
            await saved.Customization.ShowPaymentBreakdownInBill.Should().BeTrue();
            await saved.Customization.StoreName.Should().BeEqualTo("JAS International");
        }
        finally
        {
            await using var resetScope = CreateScope();
            var adminService = resetScope.ServiceProvider.GetRequiredService<AdminService>();
            await adminService.SaveAppCustomizationAsync(new AppCustomization(), null, null);
        }
    }

    [Test]
    public async Task PaymentSse_TrailingSlashWithNumericId_Returns404ForAnonymous()
    {
        var order = await PlaceOrderAsync("COD");

        using var anon = AnonymousClient;
        var numericTrailing = await anon.GetAsync($"/api/orders/payment-sse/?orderid={order.OrderId}");
        await numericTrailing.StatusCode.Should().BeEqualTo(HttpStatusCode.NotFound);

        using var tokenReq = new HttpRequestMessage(HttpMethod.Get, $"/api/orders/payment-sse/?token={order.PublicToken}");
        var tokenRes = await anon.SendAsync(tokenReq, HttpCompletionOption.ResponseHeadersRead);
        await tokenRes.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task OrderStatusAndPaymentStatus_RecognizeBankTransferAdvanceAsVerified()
    {
        var order = await PlaceOrderAsync("COD");

        await using (var scope = CreateScope())
        {
            var adminService = scope.ServiceProvider.GetRequiredService<AdminService>();
            await adminService.RecordAdvancePaymentAsync(order.OrderId, PaymentMethod.BankTransfer, 1000m, "EBL-5544");
        }

        using var anon = AnonymousClient;
        var anonPaymentStatus = await anon.GetAsync($"/api/orders/{order.OrderId}/payment-status");
        await anonPaymentStatus.StatusCode.Should().BeEqualTo(HttpStatusCode.NotFound);

        var statusJson = await anon.GetFromJsonAsync<JsonElement>($"/api/orders/{order.PublicToken}/status");
        await statusJson.GetProperty("isPaymentVerified").GetBoolean().Should().BeTrue();
        await statusJson.GetProperty("paidAmount").GetDecimal().Should().BeEqualTo(1000m);

        using var admin = AdminClient;
        var adminPaymentStatus = await admin.GetFromJsonAsync<JsonElement>($"/api/orders/{order.OrderId}/payment-status");
        await adminPaymentStatus.GetProperty("isPaid").GetBoolean().Should().BeTrue();
        await adminPaymentStatus.GetProperty("paidAmount").GetDecimal().Should().BeEqualTo(1000m);
    }

    [Test]
    public async Task SalesMetricsService_SubtractsOrderDiscountFromSalesAndRevenue()
    {
        var order = await PlaceOrderAsync("COD");
        decimal expectedNetSales;

        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var entity = await db.Orders.SingleAsync(o => o.Id == order.OrderId);
            entity.DiscountAmount = 250m;
            entity.Total = Math.Max(0m, entity.Subtotal + entity.DeliveryCharge - 250m);
            entity.Status = OrderStatus.Delivered;
            entity.DeliveredAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();

            expectedNetSales = entity.Subtotal - 250m;

            var metrics = scope.ServiceProvider.GetRequiredService<SalesMetricsService>();
            var summary = await metrics.GetSummaryAsync(DateTimeOffset.UtcNow.AddMinutes(1));
            var allTime = summary.Select("all-time");
            await allTime.Totals.Sales.Should().BeEqualTo(expectedNetSales);
            await allTime.Totals.Revenue.Should().BeEqualTo(expectedNetSales + entity.DeliveryCharge);
        }
    }

    private async Task<CheckoutResult> PlaceOrderAsync(string paymentMethod)
    {
        var usesBkash = paymentMethod != "COD";
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        return (await shop.CheckoutAsync(null, new CheckoutRequest
        {
            RequestId = Guid.NewGuid(),
            CustomerName = "Test Customer",
            PhoneNumber = "01712345678",
            District = "Khulna",
            City = "Khulna",
            Address = "Test address, Khulna",
            PaymentMethod = paymentMethod,
            SenderPhoneNumber = usesBkash ? "01712345678" : null,
            TransactionId = usesBkash ? "VERIFY12345" : null,
            Items = [new(1, 1)]
        })).Unwrap();
    }

    private sealed class RealAntiforgeryFactory : JasWebApplicationFactory
    {
        protected override bool UseRealAntiforgery => true;
    }
}
