using System.Security.Cryptography;
using System.Text;
using JASIntWeb.Endpoints;
using JASIntWeb.Helpers;
using JASIntWeb.Persistence.Entities;
using JASIntWeb.Services;

namespace JASIntWeb.Tests.Unit;

public class SteadfastCourierTests
{
    [Test]
    public async Task BuildRecipientAddress_DeduplicatesAdjacentSegmentsAndBoundsLength()
    {
        var addr = new DeliveryAddress
        {
            CustomerName = "Nafis Rahman",
            PhoneNumber = "01711465078",
            Division = "Khulna",
            District = "Khulna",
            Thana = "Khulna Sadar",
            City = "Khulna Sadar",
            FullAddress = "House 12, Dakbangla, Khulna Sadar"
        };

        var formatted = SteadfastCourierService.BuildRecipientAddress(addr);

        await formatted.Should().BeEqualTo("House 12, Dakbangla, Khulna Sadar, Khulna");
        await (formatted.Length <= 250).Should().BeTrue();
    }

    [Test]
    public async Task ParseCreateOrderResponse_ExtractsConsignmentTrackingAndUrl()
    {
        var logistics = new CourierLogisticsService();
        var successJson = """
            {
              "status": 200,
              "message": "Consignment has been created successfully.",
              "consignment": {
                "consignment_id": 1424107,
                "invoice": "JAS-42",
                "tracking_code": "15BAEB8A",
                "status": "in_review"
              }
            }
            """;

        var result = SteadfastCourierService.ParseCreateOrderResponse(successJson, logistics);

        await result.Succeeded.Should().BeTrue();
        await result.ConsignmentId.Should().BeEqualTo("1424107");
        await result.TrackingCode.Should().BeEqualTo("15BAEB8A");
        await result.TrackingUrl.Should().BeEqualTo("https://steadfast.com.bd/t/15BAEB8A");
        await result.SteadfastStatus.Should().BeEqualTo("in_review");
    }

    [Test]
    public async Task ParseCreateOrderResponse_ExtractsValidationErrors()
    {
        var errorJson = """
            {
              "status": 400,
              "message": "Validation failed",
              "errors": {
                "invoice": ["The invoice has already been taken."]
              }
            }
            """;

        var result = SteadfastCourierService.ParseCreateOrderResponse(errorJson);

        await result.Succeeded.Should().BeFalse();
        await result.Message.Contains("already been taken").Should().BeTrue();
    }

    [Test]
    public async Task TryParseWebhookJson_ExtractsDeliveryStatusAndTrackingFields()
    {
        var json = """
            {
              "notification_type": "delivery_status",
              "consignment_id": 14960742,
              "invoice": "JAS-105",
              "cod_amount": 2450.00,
              "status": "Delivered",
              "delivery_charge": 110.00,
              "tracking_message": "Your package has been delivered successfully.",
              "updated_at": "2026-12-17 11:30:00"
            }
            """;

        var ok = SteadfastCourierService.TryParseWebhookJson(json, out var notification, out var error);

        await ok.Should().BeTrue();
        await error.Should().BeEqualTo("");
        await notification!.ConsignmentId.Should().BeEqualTo("14960742");
        await notification.Invoice.Should().BeEqualTo("JAS-105");
        await notification.NormalizedStatus.Should().BeEqualTo("delivered");
        await notification.CodAmount.Should().BeEqualTo(2450m);
        await notification.DeliveryCharge.Should().BeEqualTo(110m);
        await notification.TrackingMessage.Should().BeEqualTo("Your package has been delivered successfully.");
        await SteadfastCourierService.ParseOrderIdFromInvoice(notification.Invoice).Should().BeEqualTo(105);

        var mapped = SteadfastCourierService.MapWebhookStatus(notification.NormalizedStatus, notification.NotificationType);
        await mapped.TargetStatus.Should().BeEqualTo(OrderStatus.Delivered);
        await mapped.BadgeColor.Should().BeEqualTo("emerald");
    }

    [Test]
    public async Task TryParseWebhookJson_RejectsMissingIdentifierAndMapsSpecialStatuses()
    {
        var invalidOk = SteadfastCourierService.TryParseWebhookJson("""{"status":"delivered"}""", out _, out var invalidErr);
        await invalidOk.Should().BeFalse();
        await invalidErr.Contains("consignment_id").Should().BeTrue();

        var partial = SteadfastCourierService.MapWebhookStatus("Partial Delivered", "delivery_status");
        await partial.TargetStatus.Should().BeEqualTo(OrderStatus.InTransit);
        await partial.BadgeColor.Should().BeEqualTo("amber");

        var cancelled = SteadfastCourierService.MapWebhookStatus("cancelled", "delivery_status");
        await cancelled.TargetStatus.Should().BeEqualTo(OrderStatus.Cancelled);
        await cancelled.BadgeColor.Should().BeEqualTo("rose");

        var pendingApproval = SteadfastCourierService.MapWebhookStatus("delivered_approval_pending", "delivery_status");
        await pendingApproval.TargetStatus.Should().BeEqualTo(OrderStatus.InTransit);

        var steadfastPending = SteadfastCourierService.MapWebhookStatus("pending", "delivery_status");
        await steadfastPending.TargetStatus.Should().BeEqualTo(OrderStatus.InTransit);

        var trackingUpdate = SteadfastCourierService.MapWebhookStatus("", "tracking_update");
        await trackingUpdate.TargetStatus.Should().BeEqualTo(OrderStatus.InTransit);

        var inReview = SteadfastCourierService.MapWebhookStatus("in_review", "delivery_status");
        await inReview.TargetStatus.Should().BeEqualTo(OrderStatus.Processing);
    }

    [Test]
    [Arguments("Unassigned")]
    [Arguments("pending / unassigned")]
    [Arguments("PENDING_UNASSIGNED")]
    [Arguments("Pending (Un-assigned)")]
    [Arguments("pending-unassigned")]
    public async Task PendingParcelLabels_MapToDispatch(string status)
    {
        var mapping = SteadfastCourierService.MapWebhookStatus(status, "delivery_status");
        await mapping.TargetStatus.Should().BeEqualTo(OrderStatus.InTransit);
    }

    [Test]
    public async Task DeliveryStatus_TakesPriorityOverEnvelopeAndMessage()
    {
        var ok = SteadfastCourierService.TryParseWebhookJson("""
            {"status":"success","consignment":{"invoice":"JAS-42","delivery_status":"Pending / Unassigned"}}
            """, out var parcel, out _);
        await ok.Should().BeTrue();
        await parcel!.NormalizedStatus.Should().BeEqualTo("pending_unassigned");

        var form = new Microsoft.AspNetCore.Http.FormCollection(new()
        {
            ["invoice"] = "JAS-42",
            ["status"] = "200",
            ["delivery_status"] = "in_review",
            ["tracking_message"] = "Pending / Unassigned"
        });
        await SteadfastCourierService.TryParseWebhookForm(form, out var review, out _).Should().BeTrue();
        await review!.NormalizedStatus.Should().BeEqualTo("in_review");
    }

    [Test]
    public async Task ConsignmentMessage_OnlyRecognizesExactDispatchStages()
    {
        foreach (var message in new[] { "Pending / Unassigned", "Delivery approval pending", "Delivered" })
        {
            var json = $$"""{"notification_type":"consignment_update","invoice":"JAS-42","tracking_message":"{{message}}"}""";
            await SteadfastCourierService.TryParseWebhookJson(json, out var update, out _).Should().BeTrue();
            var status = SteadfastCourierService.MapWebhookStatus(update!.NormalizedStatus, update.NotificationType).TargetStatus;
            await status.Should().BeEqualTo(message == "Pending / Unassigned" ? OrderStatus.InTransit : (OrderStatus?)null);
        }
    }

    [Test]
    [Arguments("cancel_request")]
    [Arguments("return_request")]
    [Arguments("payment_request")]
    [Arguments("pickup_request")]
    public async Task PendingRequests_DoNotDispatchParcels(string type)
    {
        var mapping = SteadfastCourierService.MapWebhookStatus("pending", type);
        await mapping.TargetStatus.HasValue.Should().BeFalse();
    }

    [Test]
    public async Task PaymentInputValidation_AcceptsFormattedBangladeshPhonesAndNormalizesToLocal()
    {
        await PaymentInputValidation.IsBangladeshMobileNumber("+880 1712-345678").Should().BeTrue();
        await PaymentInputValidation.IsBangladeshMobileNumber("01712 345 678").Should().BeTrue();
        await PaymentInputValidation.ToBangladeshLocalPhone("+880 1712-345678").Should().BeEqualTo("01712345678");
        await PaymentInputValidation.ToBangladeshLocalPhone("8801811223344").Should().BeEqualTo("01811223344");
        await PaymentInputValidation.IsBangladeshMobileNumber("01234567890").Should().BeFalse();
    }

    [Test]
    public async Task QrCodeSvg_GeneratesValidDeterministicSvgWithFinderPatterns()
    {
        var svg1 = QrCodeSvg.RenderSvg("334804064");
        var svg2 = QrCodeSvg.RenderSvg("334804064");

        await svg1.Should().BeEqualTo(svg2);
        await svg1.Should().Contain("<svg class=\"barcode-qr\"");
        await svg1.Should().Contain("viewBox=\"0 0 25 25\""); // Version 1 (21) + 2*2 quiet zone
        await QrCodeSvg.RenderSvg("").Should().BeEqualTo(string.Empty);

        var v2 = QrCodeSvg.RenderSvg("https://steadfast.com.bd/t/SFR261217ST49258F1BD");
        await v2.Should().Contain("<path fill=\"#000000\"");
    }

    [Test]
    public async Task SteadfastWebhookAuth_AcceptsValidBearerOrSupportedSignatureFormats()
    {
        const string secret = "test-webhook-secret-123";
        var body = Encoding.UTF8.GetBytes("""{"notification_type":"delivery_status","consignment_id":123,"status":"delivered"}""");
        var macBytes = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body);
        var hexSig = Convert.ToHexStringLower(macBytes);
        var base64Sig = Convert.ToBase64String(macBytes);

        // Valid Bearer alone
        var bearerOnly = SteadfastWebhookEndpoints.EvaluateAuth(secret, $"Bearer {secret}", null, body);
        await bearerOnly.Authorized.Should().BeTrue();
        await bearerOnly.BearerMatched.Should().BeTrue();

        // Valid raw token (no Bearer prefix)
        var rawToken = SteadfastWebhookEndpoints.EvaluateAuth(secret, secret, null, body);
        await rawToken.Authorized.Should().BeTrue();

        // Valid raw hex, sha256= prefixed hex, hmac-sha256= prefixed hex, and Base64 X-Signature alone
        await SteadfastWebhookEndpoints.EvaluateAuth(secret, null, hexSig, body).Authorized.Should().BeTrue();
        await SteadfastWebhookEndpoints.EvaluateAuth(secret, null, $"sha256={hexSig}", body).Authorized.Should().BeTrue();
        await SteadfastWebhookEndpoints.EvaluateAuth(secret, null, $"hmac-sha256={hexSig.ToUpperInvariant()}", body).Authorized.Should().BeTrue();
        await SteadfastWebhookEndpoints.EvaluateAuth(secret, null, base64Sig, body).Authorized.Should().BeTrue();

        // Valid Bearer succeeds even if X-Signature does not match
        var bearerWithBadSig = SteadfastWebhookEndpoints.EvaluateAuth(secret, $"Bearer {secret}", "deadbeef", body);
        await bearerWithBadSig.Authorized.Should().BeTrue();
        await bearerWithBadSig.BearerMatched.Should().BeTrue();
        await bearerWithBadSig.SignatureMatched.Should().BeFalse();

        // Reject missing or wrong credentials
        await SteadfastWebhookEndpoints.EvaluateAuth(secret, null, null, body).Authorized.Should().BeFalse();
        await SteadfastWebhookEndpoints.EvaluateAuth(secret, "Bearer wrong-token", null, body).Authorized.Should().BeFalse();
        await SteadfastWebhookEndpoints.EvaluateAuth(secret, null, "deadbeef", body).Authorized.Should().BeFalse();
        await SteadfastWebhookEndpoints.EvaluateAuth(secret, "Bearer wrong-token", "deadbeef", body).Authorized.Should().BeFalse();
        await SteadfastWebhookEndpoints.ExtractBearerToken("Basic abcdef").Should().BeNull();
    }
}
