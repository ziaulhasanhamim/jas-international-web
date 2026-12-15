using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using JASIntWeb.Client.Dtos;
using JASIntWeb.Helpers;
using JASIntWeb.Persistence;
using JASIntWeb.Services;
using JASIntWeb.Tests.Integration.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JASIntWeb.Tests.Integration;

public class CheckoutSsrIntegrationTests : JasIntegrationTestBase
{
    [Test]
    [Arguments("COD", "/order/")]
    [Arguments("FullPayment", "/payment-verification")]
    public async Task CheckoutPost_UsesServerCartAndRetriesOneOrder(string method, string receiptPath)
    {
        var cartToken = Guid.NewGuid();
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var cart = (await shop.ChangeAsync(cartToken, null, new(1, 1), add: true)).Unwrap();
        var settings = await scope.ServiceProvider.GetRequiredService<DeliverySettingsService>().GetSettingsAsync();
        var total = cart.Subtotal + OrderAdvancePolicy.DeliveryCharge(settings, "Dhaka", "Dhanmondi", cart.Subtotal);

        using var factory = new RealAntiforgeryFactory();
        using var client = Anonymous(factory);
        client.DefaultRequestHeaders.Add("Cookie", $"jas_cart_id={cartToken}");
        var attempt = Guid.NewGuid();
        var checkout = await client.GetStringAsync("/checkout");
        await checkout.Should().Contain("id=\"checkout-place-order\" method=\"post\" data-enhance");
        var fields = ReadFields(checkout);
        fields["Submission.AttemptId"] = attempt.ToString();
        fields["Submission.CustomerName"] = "SSR customer";
        fields["Submission.PhoneNumber"] = "01712345678";
        fields["Submission.Address"] = "Test address, Dhaka";
        fields["Submission.Division"] = "Dhaka";
        fields["Submission.District"] = "Dhaka";
        fields["Submission.Thana"] = "Dhanmondi";
        fields["Submission.PaymentMethod"] = method;
        fields["Submission.ReferenceCode"] = "JASSSR";
        fields["Submission.ExpectedTotal"] = (total + 1m).ToString(CultureInfo.InvariantCulture);
        if (method == "FullPayment")
        {
            fields["Submission.SenderPhoneNumber"] = "01712345678";
            fields["Submission.TransactionId"] = "SSR123456";
        }

        using var stale = await client.PostAsync("/checkout", new FormUrlEncodedContent(fields));
        await stale.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var retry = await stale.Content.ReadAsStringAsync();
        await retry.Should().Contain("Review your order again before placing it.");
        await retry.Should().Contain("form=\"checkout-place-order\"");
        var refreshed = ReadFields(retry);
        await refreshed["Submission.AttemptId"].Should().BeEqualTo(attempt.ToString());
        await refreshed["Submission.CustomerName"].Should().BeEqualTo("SSR customer");
        fields["Submission.ExpectedTotal"] = refreshed["Submission.ExpectedTotal"];

        using var placed = await client.PostAsync("/checkout", new FormUrlEncodedContent(fields));
        await placed.StatusCode.Should().BeEqualTo(HttpStatusCode.Redirect);
        await new Uri(client.BaseAddress!, placed.Headers.Location!).PathAndQuery.Should().StartWith(receiptPath);
        using var replay = await client.PostAsync("/checkout", new FormUrlEncodedContent(fields));
        await replay.Headers.Location.Should().BeEqualTo(placed.Headers.Location);

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var order = await db.Orders.AsNoTracking().Include(o => o.Items).Include(o => o.Payments)
            .SingleAsync(o => o.CheckoutToken == attempt);
        await order.Total.Should().BeEqualTo(total);
        if (method == "FullPayment")
        {
            var review = await client.GetStringAsync($"/payment/{order.PublicToken}");
            await ReadFields(review)["Confirmation.Method"].Should().BeEqualTo("FullPayment");
            await review.Contains("Confirm Cash on Delivery").Should().BeFalse();
            await (await shop.ConfirmPaymentAsync(order.PublicToken, new("COD", null, null, null))).IsFailure.Should().BeTrue();
        }
        await order.Items.Single().ProductVariantId.Should().BeEqualTo(1);
        await order.Payments.Single().Method.Should().BeEqualTo(method == "COD" ? PaymentMethod.CashOnDelivery : PaymentMethod.Bkash);
    }

    [Test]
    public async Task PaymentPost_RendersValidationAndConfirmsWithoutCircuit()
    {
        await using var scope = CreateScope();
        var shop = scope.ServiceProvider.GetRequiredService<ShoppingService>();
        var order = (await shop.CheckoutAsync(null, new CheckoutRequest
        {
            RequestId = Guid.NewGuid(),
            CustomerName = "SSR customer",
            PhoneNumber = "01712345678",
            Address = "Test address, Dhaka",
            District = "Dhaka",
            City = "Dhanmondi",
            Items = [new(1, 1)]
        })).Unwrap();

        using var factory = new RealAntiforgeryFactory();
        using var client = Anonymous(factory);
        var path = $"/checkout/payment/{order.PublicToken}?method=FullPayment";
        var html = await client.GetStringAsync(path);
        await html.Should().Contain("method=\"post\" data-enhance");
        var fields = ReadFields(html);
        await fields["_handler"].Should().BeEqualTo("confirm-payment");
        await fields["Confirmation.Method"].Should().BeEqualTo("FullPayment");
        fields["Confirmation.SenderPhoneNumber"] = "invalid";
        fields["Confirmation.TransactionId"] = "SSR123456";

        using var invalid = await client.PostAsync(path, new FormUrlEncodedContent(fields));
        await invalid.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var retry = await invalid.Content.ReadAsStringAsync();
        await retry.Should().Contain("Please enter a valid 11-digit sender bKash number");
        await ReadFields(retry)["Confirmation.TransactionId"].Should().BeEqualTo("SSR123456");

        fields["Confirmation.SenderPhoneNumber"] = "01712345678";
        using var confirmed = await client.PostAsync(path, new FormUrlEncodedContent(fields));
        await confirmed.StatusCode.Should().BeEqualTo(HttpStatusCode.Redirect);
        await new Uri(client.BaseAddress!, confirmed.Headers.Location!).PathAndQuery.Should().BeEqualTo($"/payment-verification?token={order.PublicToken}");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var payment = await db.Payments.AsNoTracking().SingleAsync(p => p.OrderId == order.OrderId && p.Method == PaymentMethod.Bkash);
        await payment.ExternalReference.Should().BeEqualTo("SSR123456");
        await payment.Amount.Should().BeEqualTo(order.Total);
    }

    private static HttpClient Anonymous(JasWebApplicationFactory factory)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Test-Anonymous", "true");
        return client;
    }

    private static Dictionary<string, string> ReadFields(string html) => Regex.Matches(html, @"<input\b[^>]*>")
        .Select(input => (
            Name: Regex.Match(input.Value, "name=\"([^\"]+)\"").Groups[1].Value,
            Value: WebUtility.HtmlDecode(Regex.Match(input.Value, "value=\"([^\"]*)\"").Groups[1].Value)))
        .Where(field => field.Name is "_handler" or "__RequestVerificationToken"
            || field.Name.StartsWith("Submission.", StringComparison.Ordinal) || field.Name.StartsWith("Confirmation.", StringComparison.Ordinal))
        .GroupBy(field => field.Name)
        .ToDictionary(group => group.Key, group => group.First().Value);

    private sealed class RealAntiforgeryFactory : JasWebApplicationFactory
    {
        protected override bool UseRealAntiforgery => true;
    }
}
