using System.Security.Cryptography;
using System.Text;
using JASIntWeb.Services;
using Microsoft.AspNetCore.Http.HttpResults;

namespace JASIntWeb.Endpoints;

public sealed record SteadfastWebhookResponse(
    string Status,
    bool Matched,
    bool Applied,
    bool Duplicate,
    int? OrderId,
    string? OrderStatus,
    string? ConsignmentId,
    string Message);

public static class SteadfastWebhookEndpoints
{
    private const int MaxBodyBytes = 64 * 1024;

    extension(IEndpointRouteBuilder endpoints)
    {
        public void MapSteadfastWebhookEndpoints() =>
            endpoints.MapPost("/api/webhooks/steadfast", ReceiveAsync)
                .DisableAntiforgery()
                .WithSummary("Receive real-time Steadfast Courier delivery and tracking updates.");
    }

    private static async Task<Results<Ok<SteadfastWebhookResponse>, BadRequest<EndpointError>, UnauthorizedHttpResult, JsonHttpResult<EndpointError>>> ReceiveAsync(
        HttpRequest request,
        CourierFraudCheckService courierConfig,
        AdminService admin,
        ILoggerFactory logs,
        CancellationToken ct)
    {
        var creds = await courierConfig.GetCredentialsAsync(ct);
        if (!creds.HasSteadfastWebhook)
        {
            return TypedResults.Json(
                new EndpointError("Steadfast webhook is not configured."),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var suppliedToken = ExtractBearerToken(request.Headers.Authorization.ToString());
        var suppliedSignature = request.Headers["X-Signature"].FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(suppliedToken) && string.IsNullOrWhiteSpace(suppliedSignature))
        {
            return TypedResults.Unauthorized();
        }
        if (!string.IsNullOrWhiteSpace(suppliedToken) && !HasValidSecret(creds.SteadfastWebhookToken!, suppliedToken))
        {
            return TypedResults.Unauthorized();
        }

        SteadfastWebhookNotification? notification;
        string parseError;
        if (request.HasFormContentType)
        {
            if (!string.IsNullOrWhiteSpace(suppliedSignature) && string.IsNullOrWhiteSpace(suppliedToken))
            {
                return TypedResults.Unauthorized();
            }

            var form = await request.ReadFormAsync(ct);
            if (!SteadfastCourierService.TryParseWebhookForm(form, out notification, out parseError))
            {
                return TypedResults.BadRequest(new EndpointError(parseError));
            }
        }
        else
        {
            var (bytes, tooLarge) = await ReadBodyBytesBoundedAsync(request.Body, ct);
            if (tooLarge)
            {
                return TypedResults.BadRequest(new EndpointError("Webhook payload exceeds maximum allowed size."));
            }

            if (!string.IsNullOrWhiteSpace(suppliedSignature)
                && !HasValidHmacSignature(creds.SteadfastWebhookToken!, bytes, suppliedSignature))
            {
                return TypedResults.Unauthorized();
            }

            var body = Encoding.UTF8.GetString(bytes);
            if (body.Length > 0 && body[0] == '\uFEFF')
            {
                body = body[1..];
            }

            if (!SteadfastCourierService.TryParseWebhookJson(body, out notification, out parseError))
            {
                return TypedResults.BadRequest(new EndpointError(parseError));
            }
        }

        var logger = logs.CreateLogger(nameof(SteadfastWebhookEndpoints));
        var result = await admin.ApplySteadfastWebhookAsync(notification!, ct);
        var eventType = notification!.NotificationType ?? "delivery_status";
        if (!result.Matched)
        {
            logger.Log(SteadfastCourierService.IsAccountLevelEvent(eventType) ? LogLevel.Information : LogLevel.Warning,
                "Steadfast webhook ignored: type={Type}, courierStatus={CourierStatus}, consignment_id={ConsignmentId}, invoice={Invoice}. {Reason}",
                eventType, notification.NormalizedStatus, notification.ConsignmentId, notification.Invoice, result.Message);

            return TypedResults.Ok(new SteadfastWebhookResponse(
                Status: "ignored",
                Matched: false,
                Applied: false,
                Duplicate: false,
                OrderId: null,
                OrderStatus: null,
                ConsignmentId: notification.ConsignmentId,
                Message: result.Message));
        }

        logger.LogInformation(
            "Steadfast webhook processed for Order #{OrderId}: type={Type}, courierStatus={CourierStatus}, orderStatus={Status}, duplicate={Duplicate}. {Outcome}",
            result.OrderId, eventType, notification.NormalizedStatus, result.Status, result.Duplicate, result.Message);

        return TypedResults.Ok(new SteadfastWebhookResponse(
            Status: "success",
            Matched: true,
            Applied: result.Applied,
            Duplicate: result.Duplicate,
            OrderId: result.OrderId,
            OrderStatus: result.Status,
            ConsignmentId: result.ConsignmentId,
            Message: result.Message));
    }

    private static string? ExtractBearerToken(string? authHeader)
    {
        if (string.IsNullOrWhiteSpace(authHeader)) return null;
        const string prefix = "Bearer ";
        var trimmed = authHeader.Trim();
        return trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[prefix.Length..].Trim()
            : null;
    }

    private static async Task<(byte[] Bytes, bool TooLarge)> ReadBodyBytesBoundedAsync(Stream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var chunk = new byte[4096];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(chunk, ct);
            if (read == 0) break;
            total += read;
            if (total > MaxBodyBytes)
            {
                return ([], true);
            }
            ms.Write(chunk, 0, read);
        }

        return (ms.ToArray(), false);
    }

    private static bool HasValidHmacSignature(string expectedSecret, byte[] rawBody, string suppliedHex)
    {
        var keyBytes = Encoding.UTF8.GetBytes(expectedSecret.Trim());
        var expectedHex = Convert.ToHexStringLower(HMACSHA256.HashData(keyBytes, rawBody));
        var normalizedSupplied = suppliedHex.Trim().ToLowerInvariant();
        if (normalizedSupplied.Length != expectedHex.Length) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expectedHex),
            Encoding.ASCII.GetBytes(normalizedSupplied));
    }

    private static bool HasValidSecret(string expected, string supplied) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected.Trim())),
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied.Trim())));
}
