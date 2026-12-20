using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JASIntWeb.Services;

public sealed record SteadfastCreateOrderResult(
    bool Succeeded,
    bool AlreadyExisted,
    string? ConsignmentId,
    string? TrackingCode,
    string? TrackingUrl,
    string? SteadfastStatus,
    string Message);

public sealed record SteadfastWebhookNotification(
    string? NotificationType,
    string? ConsignmentId,
    string? Invoice,
    string? TrackingCode,
    string? RawStatus,
    string NormalizedStatus,
    string? TrackingMessage,
    decimal? CodAmount,
    decimal? DeliveryCharge,
    string? UpdatedAt);

public sealed record SteadfastWebhookStatusMapping(
    OrderStatus? TargetStatus,
    string TimelineTitle,
    string BadgeColor);

public sealed record SteadfastWebhookApplyResult(
    bool Matched,
    bool Applied,
    bool Duplicate,
    int? OrderId,
    string? Status,
    string? ConsignmentId,
    string Message);

public sealed class SteadfastCourierService(
    HttpClient http,
    CourierLogisticsService logistics,
    ILogger<SteadfastCourierService> logger)
{
    public const string CreateOrderUrl = "https://portal.packzy.com/api/v1/create_order";
    public const string StatusByInvoicePrefix = "https://portal.packzy.com/api/v1/status_by_invoice/";

    private sealed record SteadfastCreateOrderRequest(
        [property: JsonPropertyName("invoice")] string Invoice,
        [property: JsonPropertyName("recipient_name")] string RecipientName,
        [property: JsonPropertyName("recipient_phone")] string RecipientPhone,
        [property: JsonPropertyName("recipient_address")] string RecipientAddress,
        [property: JsonPropertyName("cod_amount")] decimal CodAmount,
        [property: JsonPropertyName("note")] string? Note,
        [property: JsonPropertyName("item_description")] string? ItemDescription,
        [property: JsonPropertyName("item_quantity")] int ItemQuantity,
        [property: JsonPropertyName("recipient_email")] string? RecipientEmail,
        [property: JsonPropertyName("delivery_type")] int DeliveryType);

    public async Task<SteadfastCreateOrderResult> CreateConsignmentAsync(
        Order order,
        string apiKey,
        string secretKey,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(order);

        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(secretKey))
        {
            return new(false, false, null, null, null, null,
                "Steadfast API Key and Secret Key are not configured in Courier & Fraud APIs settings.");
        }

        var addr = order.DeliveryAddress;
        if (addr is null)
        {
            return new(false, false, null, null, null, null,
                $"Order #{order.Id} is missing a delivery address.");
        }

        var phone = CourierFraudCheckService.NormalizeBangladeshPhone(addr.PhoneNumber);
        if (phone is null)
        {
            return new(false, false, null, null, null, null,
                $"Customer phone '{addr.PhoneNumber}' is not a valid 11-digit Bangladeshi mobile number starting with 01.");
        }

        var recipientName = Truncate(string.IsNullOrWhiteSpace(addr.CustomerName) ? "Customer" : addr.CustomerName.Trim(), 100);
        var recipientAddress = BuildRecipientAddress(addr);
        if (string.IsNullOrWhiteSpace(recipientAddress))
        {
            return new(false, false, null, null, null, null,
                $"Order #{order.Id} has an empty delivery address.");
        }

        var invoice = $"JAS-{order.Id}";
        var codAmount = Math.Max(0m, decimal.Round(OrderPaymentState.BalanceAfterBkash(order), 2));
        var itemQty = Math.Max(1, order.Items.Sum(i => i.Quantity));
        var itemDesc = BuildItemDescription(order.Items);
        var note = Truncate(
            !string.IsNullOrWhiteSpace(order.AdminNotes)
                ? order.AdminNotes.Trim()
                : $"JAS International Order #{order.Id}",
            480);

        var payload = new SteadfastCreateOrderRequest(
            Invoice: invoice,
            RecipientName: recipientName,
            RecipientPhone: phone,
            RecipientAddress: recipientAddress,
            CodAmount: codAmount,
            Note: note,
            ItemDescription: itemDesc,
            ItemQuantity: itemQty,
            RecipientEmail: string.IsNullOrWhiteSpace(addr.Email) ? null : addr.Email.Trim(),
            DeliveryType: 0);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, CreateOrderUrl)
            {
                Content = JsonContent.Create(payload)
            };
            req.Headers.TryAddWithoutValidation("Api-Key", apiKey.Trim());
            req.Headers.TryAddWithoutValidation("Secret-Key", secretKey.Trim());
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var res = await http.SendAsync(req, ct);
            var body = await res.Content.ReadAsStringAsync(ct);

            var parsed = ParseCreateOrderResponse(body, logistics);
            if (parsed.Succeeded)
            {
                return parsed;
            }

            if (IsDuplicateInvoiceError(body))
            {
                var recovered = await TryFetchExistingByInvoiceAsync(invoice, apiKey, secretKey, ct);
                if (recovered is not null && recovered.Succeeded)
                {
                    return recovered;
                }
            }

            if (!res.IsSuccessStatusCode && string.IsNullOrWhiteSpace(parsed.Message))
            {
                return parsed with { Message = $"Steadfast API returned HTTP {(int)res.StatusCode}." };
            }

            return parsed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Steadfast create_order failed for Order #{OrderId}", order.Id);
            return new(false, false, null, null, null, null,
                $"Steadfast request failed: {ex.Message}");
        }
    }

    private async Task<SteadfastCreateOrderResult?> TryFetchExistingByInvoiceAsync(
        string invoice,
        string apiKey,
        string secretKey,
        CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, StatusByInvoicePrefix + Uri.EscapeDataString(invoice));
            req.Headers.TryAddWithoutValidation("Api-Key", apiKey.Trim());
            req.Headers.TryAddWithoutValidation("Secret-Key", secretKey.Trim());
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var res = await http.SendAsync(req, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode) return null;

            var parsed = ParseCreateOrderResponse(body, logistics);
            return parsed.Succeeded ? parsed with { AlreadyExisted = true } : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Steadfast status_by_invoice lookup failed for {Invoice}", invoice);
            return null;
        }
    }

    public static SteadfastCreateOrderResult ParseCreateOrderResponse(string json, CourierLogisticsService? logistics = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new(false, false, null, null, null, null, "Steadfast returned an empty response.");
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var statusCode = ReadInt(root, "status") ?? 200;
            var message = ReadString(root, "message") ?? "";

            JsonElement consignmentNode = default;
            var hasConsignment = root.TryGetProperty("consignment", out consignmentNode)
                && consignmentNode.ValueKind == JsonValueKind.Object;

            var source = hasConsignment ? consignmentNode : root;
            var consignmentId = ReadStringOrNumber(source, "consignment_id");
            var trackingCode = ReadStringOrNumber(source, "tracking_code");
            var parcelStatus = ReadString(source, "status") ?? ReadString(root, "delivery_status");

            if (statusCode is >= 200 and < 300 && (!string.IsNullOrWhiteSpace(consignmentId) || !string.IsNullOrWhiteSpace(trackingCode)))
            {
                var trackingUrl = !string.IsNullOrWhiteSpace(trackingCode)
                    ? (logistics?.GetTrackingUrl("Steadfast Courier", trackingCode) ?? $"https://steadfast.com.bd/t/{Uri.EscapeDataString(trackingCode)}")
                    : null;

                return new(
                    Succeeded: true,
                    AlreadyExisted: false,
                    ConsignmentId: consignmentId,
                    TrackingCode: trackingCode,
                    TrackingUrl: string.IsNullOrWhiteSpace(trackingUrl) ? null : trackingUrl,
                    SteadfastStatus: parcelStatus,
                    Message: string.IsNullOrWhiteSpace(message) ? "Steadfast parcel created." : message);
            }

            var errorDetail = ExtractErrors(root);
            var fullMsg = !string.IsNullOrWhiteSpace(errorDetail)
                ? errorDetail
                : (!string.IsNullOrWhiteSpace(message) ? message : "Steadfast rejected the consignment request.");
            return new(false, false, null, null, null, null, fullMsg);
        }
        catch (JsonException)
        {
            return new(false, false, null, null, null, null, "Steadfast returned an invalid JSON response.");
        }
    }

    public static string BuildRecipientAddress(DeliveryAddress addr)
    {
        List<string> parts = [];
        HashSet<string> seenSegments = new(StringComparer.OrdinalIgnoreCase);
        void AppendUnique(string? segment)
        {
            if (string.IsNullOrWhiteSpace(segment)) return;
            var trimmed = segment.Trim();
            if (seenSegments.Contains(trimmed)) return;
            parts.Add(trimmed);
            foreach (var token in trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                seenSegments.Add(token);
            }
            seenSegments.Add(trimmed);
        }

        AppendUnique(addr.FullAddress);
        AppendUnique(addr.Thana);
        if (!string.Equals(addr.City, addr.Thana, StringComparison.OrdinalIgnoreCase))
        {
            AppendUnique(addr.City);
        }
        AppendUnique(addr.District);

        return Truncate(string.Join(", ", parts), 250);
    }

    private static string? BuildItemDescription(IEnumerable<OrderItem> items)
    {
        var summary = string.Join(", ", items.Select(i =>
            string.IsNullOrWhiteSpace(i.VariantName)
                ? $"{i.ProductName} x{i.Quantity}"
                : $"{i.ProductName} ({i.VariantName}) x{i.Quantity}"));
        return string.IsNullOrWhiteSpace(summary) ? null : Truncate(summary, 250);
    }

    private static bool IsDuplicateInvoiceError(string body) =>
        body.Contains("already been taken", StringComparison.OrdinalIgnoreCase)
        || body.Contains("duplicate", StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private static int? ReadInt(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return null;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val)) return val;
        if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out var parsed)) return parsed;
        return null;
    }

    private static string? ReadString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String) return null;
        var v = prop.GetString();
        return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }

    private static string? ReadStringOrNumber(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return null;
        return prop.ValueKind switch
        {
            JsonValueKind.String => string.IsNullOrWhiteSpace(prop.GetString()) ? null : prop.GetString()!.Trim(),
            JsonValueKind.Number => prop.GetRawText(),
            _ => null
        };
    }

    private static string? ExtractErrors(JsonElement root)
    {
        if (!root.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        List<string> messages = [];
        foreach (var field in errors.EnumerateObject())
        {
            if (field.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in field.Value.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(entry.GetString()))
                    {
                        messages.Add(entry.GetString()!.Trim());
                    }
                }
            }
            else if (field.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(field.Value.GetString()))
            {
                messages.Add(field.Value.GetString()!.Trim());
            }
        }

        return messages.Count > 0 ? string.Join(" ", messages) : null;
    }

    public static bool TryParseWebhookJson(string json, out SteadfastWebhookNotification? notification, out string error)
    {
        notification = null;
        error = "";
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "Request body is empty.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Webhook payload must be a JSON object.";
                return false;
            }

            var root = doc.RootElement;
            var source = root;
            if (root.TryGetProperty("consignment", out var nestedConsignment) && nestedConsignment.ValueKind == JsonValueKind.Object)
            {
                source = nestedConsignment;
            }

            var notificationType = ReadString(root, "notification_type") ?? ReadString(source, "notification_type");
            var consignmentId = ReadStringOrNumber(source, "consignment_id") ?? ReadStringOrNumber(root, "consignment_id");
            var invoice = ReadStringOrNumber(source, "invoice") ?? ReadStringOrNumber(root, "invoice");
            var trackingCode = ReadStringOrNumber(source, "tracking_code") ?? ReadStringOrNumber(root, "tracking_code");
            // A generic status can describe the API response rather than the parcel.
            var rawStatus = ReadString(source, "delivery_status")
                ?? ReadString(root, "delivery_status")
                ?? ReadString(source, "status")
                ?? ReadString(root, "status");
            var trackingMessage = ReadString(root, "tracking_message")
                ?? ReadString(source, "tracking_message")
                ?? ReadString(root, "message");
            var codAmount = ReadDecimal(source, "cod_amount") ?? ReadDecimal(root, "cod_amount");
            var deliveryCharge = ReadDecimal(source, "delivery_charge") ?? ReadDecimal(root, "delivery_charge");
            var updatedAt = ReadString(root, "updated_at") ?? ReadString(source, "updated_at");

            return TryBuildWebhookNotification(
                notificationType, consignmentId, invoice, trackingCode, rawStatus, trackingMessage,
                codAmount, deliveryCharge, updatedAt, out notification, out error);
        }
        catch (JsonException)
        {
            error = "Invalid JSON payload.";
            return false;
        }
    }

    public static bool TryParseWebhookForm(IFormCollection form, out SteadfastWebhookNotification? notification, out string error)
    {
        static string? Clean(IFormCollection f, string key)
        {
            var val = f[key].FirstOrDefault();
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim();
        }

        static decimal? ParseDec(string? raw) =>
            decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var val) ? val : null;

        return TryBuildWebhookNotification(
            notificationType: Clean(form, "notification_type"),
            consignmentId: Clean(form, "consignment_id"),
            invoice: Clean(form, "invoice"),
            trackingCode: Clean(form, "tracking_code"),
            rawStatus: Clean(form, "delivery_status") ?? Clean(form, "status"),
            trackingMessage: Clean(form, "tracking_message") ?? Clean(form, "message"),
            codAmount: ParseDec(Clean(form, "cod_amount")),
            deliveryCharge: ParseDec(Clean(form, "delivery_charge")),
            updatedAt: Clean(form, "updated_at"),
            out notification,
            out error);
    }

    private static bool TryBuildWebhookNotification(
        string? notificationType,
        string? consignmentId,
        string? invoice,
        string? trackingCode,
        string? rawStatus,
        string? trackingMessage,
        decimal? codAmount,
        decimal? deliveryCharge,
        string? updatedAt,
        out SteadfastWebhookNotification? notification,
        out string error)
    {
        notification = null;
        error = "";

        var isAccountLevelEvent = IsAccountLevelEvent(notificationType);

        if (!isAccountLevelEvent
            && string.IsNullOrWhiteSpace(consignmentId)
            && string.IsNullOrWhiteSpace(trackingCode)
            && string.IsNullOrWhiteSpace(invoice))
        {
            error = "Missing consignment_id, tracking_code, or invoice.";
            return false;
        }

        var normalizedStatus = NormalizeStatusToken(rawStatus);
        if (normalizedStatus.Length == 0 && !string.IsNullOrWhiteSpace(trackingMessage))
        {
            // Only accept an exact stage label. Free text may describe a past or requested change.
            var stage = NormalizeStatusToken(trackingMessage);
            if (stage == "in_review" || IsPendingDispatch(stage))
                normalizedStatus = stage;
        }
        if (!isAccountLevelEvent && string.IsNullOrWhiteSpace(normalizedStatus) && string.IsNullOrWhiteSpace(trackingMessage))
        {
            var hasParcelChange = notificationType?.Trim().ToLowerInvariant() is
                "consignment_update" or "cancel_request" or "return_request" or "tracking_update";
            if (!hasParcelChange)
            {
                error = "Missing delivery status or tracking_message.";
                return false;
            }
        }

        notification = new SteadfastWebhookNotification(
            NotificationType: notificationType?.Trim(),
            ConsignmentId: consignmentId?.Trim(),
            Invoice: invoice?.Trim(),
            TrackingCode: trackingCode?.Trim(),
            RawStatus: rawStatus?.Trim(),
            NormalizedStatus: normalizedStatus,
            TrackingMessage: trackingMessage?.Trim(),
            CodAmount: codAmount,
            DeliveryCharge: deliveryCharge,
            UpdatedAt: updatedAt?.Trim());
        return true;
    }

    internal static bool IsAccountLevelEvent(string? notificationType) =>
        notificationType?.Trim().ToLowerInvariant() is
            "payment_request" or "return_list_accepted" or "pickup_request" or "user_update";

    private static bool IsPendingDispatch(string token) =>
        token is "pending" or "unassigned" or "un_assigned" or "pending_unassigned" or "pending_un_assigned";

    public static string NormalizeStatusToken(string? rawStatus)
    {
        if (string.IsNullOrWhiteSpace(rawStatus)) return "";
        return string.Join('_', rawStatus.ToLowerInvariant().Split(
            [' ', '-', '_', '/', '(', ')'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    }

    public static SteadfastWebhookStatusMapping MapWebhookStatus(string? normalizedStatus, string? notificationType)
    {
        // A pending cancellation or return request is not a parcel dispatch.
        if (notificationType?.Trim().ToLowerInvariant() is "cancel_request" or "return_request" || IsAccountLevelEvent(notificationType))
            return new(null, $"Steadfast: {FormatStatusLabel(NormalizeStatusToken(notificationType))}", "amber");

        var token = NormalizeStatusToken(normalizedStatus);
        var label = FormatStatusLabel(token);
        return token switch
        {
            "delivered" => new(OrderStatus.Delivered, "Steadfast: Delivered", "emerald"),
            "cancelled" => new(OrderStatus.Cancelled, "Steadfast: Cancelled", "rose"),
            "returned" or "return" => new(OrderStatus.Cancelled, "Steadfast: Returned", "rose"),
            "partial_delivered" => new(OrderStatus.InTransit, "Steadfast: Partially Delivered (Review Required)", "amber"),
            "delivered_approval_pending" => new(OrderStatus.InTransit, "Steadfast: Delivered (Approval Pending)", "amber"),
            "partial_delivered_approval_pending" => new(OrderStatus.InTransit, "Steadfast: Partial Delivery (Approval Pending)", "amber"),
            "cancelled_approval_pending" => new(OrderStatus.InTransit, "Steadfast: Cancellation (Approval Pending)", "amber"),
            "hold" => new(OrderStatus.InTransit, "Steadfast: Parcel On Hold", "amber"),
            _ when IsPendingDispatch(token) =>
                new(OrderStatus.InTransit, "Steadfast: Dispatched (Pending Delivery)", "blue"),
            "in_transit" or "out_for_delivery" or "picked_up" or "sorting" =>
                new(OrderStatus.InTransit, $"Steadfast: {label}", "blue"),
            "in_review" =>
                new(OrderStatus.Processing, "Steadfast: In Review", "blue"),
            "unknown" or "unknown_approval_pending" =>
                new(null, $"Steadfast: {label}", "slate"),
            "" when string.Equals(notificationType, "tracking_update", StringComparison.OrdinalIgnoreCase) =>
                new(OrderStatus.InTransit, "Steadfast: Tracking Update (In Transit)", "blue"),
            "" => new(null, "Steadfast Delivery Update", "blue"),
            _ => new(null, $"Steadfast: {label}", "blue")
        };
    }

    public static int? ParseOrderIdFromInvoice(string? invoice)
    {
        if (string.IsNullOrWhiteSpace(invoice)) return null;
        var trimmed = invoice.Trim();
        if (trimmed.StartsWith("JAS-", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[4..].Trim();
        }
        return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id
            : null;
    }

    private static string FormatStatusLabel(string normalizedStatus)
    {
        if (string.IsNullOrWhiteSpace(normalizedStatus)) return "Update";
        var parts = normalizedStatus.Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(' ', parts.Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
    }

    private static decimal? ReadDecimal(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return null;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out var dec)) return dec;
        if (prop.ValueKind == JsonValueKind.String
            && decimal.TryParse(prop.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return null;
    }
}
