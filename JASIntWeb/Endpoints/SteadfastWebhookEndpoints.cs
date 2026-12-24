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

public sealed record SteadfastWebhookAuthResult(
    bool Authorized,
    bool HasAuthorization,
    bool BearerMatched,
    bool HasSignature,
    bool SignatureMatched,
    string Reason);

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
        var logger = logs.CreateLogger(nameof(SteadfastWebhookEndpoints));
        var creds = await courierConfig.GetCredentialsAsync(ct);
        if (!creds.HasSteadfastWebhook)
        {
            return TypedResults.Json(
                new EndpointError("Steadfast webhook is not configured."),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var authHeader = request.Headers.Authorization.ToString();
        var suppliedSignature = request.Headers["X-Signature"].FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(suppliedSignature))
        {
            suppliedSignature = request.Headers["X-Hub-Signature-256"].FirstOrDefault()?.Trim();
        }
        var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()?.Trim();
        var userAgent = request.Headers.UserAgent.ToString();
        var authScheme = ResolveAuthScheme(authHeader);
        var (sigLen, sigPrefix) = DescribeSignature(suppliedSignature);

        SteadfastWebhookNotification? notification;
        string parseError;
        if (request.HasFormContentType)
        {
            var formAuth = EvaluateAuth(creds.SteadfastWebhookToken!, authHeader, suppliedSignature, rawBody: null);
            if (!formAuth.Authorized)
            {
                logger.LogWarning(
                    "Steadfast webhook rejected (401): reason={Reason}, hasAuth={HasAuth}, authScheme={AuthScheme}, bearerMatched={BearerMatched}, hasSignature={HasSignature}, sigLen={SigLen}, sigPrefix={SigPrefix}, sigMatched={SigMatched}, contentType={ContentType}, bodyBytes={BodyBytes}, userAgent={UserAgent}, idempotencyKey={IdempotencyKey}",
                    formAuth.Reason, formAuth.HasAuthorization, authScheme, formAuth.BearerMatched,
                    formAuth.HasSignature, sigLen, sigPrefix, formAuth.SignatureMatched,
                    request.ContentType, 0, userAgent, idempotencyKey);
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

            var auth = EvaluateAuth(creds.SteadfastWebhookToken!, authHeader, suppliedSignature, bytes);
            if (!auth.Authorized)
            {
                logger.LogWarning(
                    "Steadfast webhook rejected (401): reason={Reason}, hasAuth={HasAuth}, authScheme={AuthScheme}, bearerMatched={BearerMatched}, hasSignature={HasSignature}, sigLen={SigLen}, sigPrefix={SigPrefix}, sigMatched={SigMatched}, contentType={ContentType}, bodyBytes={BodyBytes}, userAgent={UserAgent}, idempotencyKey={IdempotencyKey}",
                    auth.Reason, auth.HasAuthorization, authScheme, auth.BearerMatched,
                    auth.HasSignature, sigLen, sigPrefix, auth.SignatureMatched,
                    request.ContentType, bytes.Length, userAgent, idempotencyKey);
                return TypedResults.Unauthorized();
            }

            if (auth.BearerMatched && auth.HasSignature && !auth.SignatureMatched)
            {
                logger.LogWarning(
                    "Steadfast webhook accepted via Bearer token despite X-Signature mismatch: sigLen={SigLen}, sigPrefix={SigPrefix}, bodyBytes={BodyBytes}, userAgent={UserAgent}, idempotencyKey={IdempotencyKey}",
                    sigLen, sigPrefix, bytes.Length, userAgent, idempotencyKey);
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

    public static SteadfastWebhookAuthResult EvaluateAuth(
        string expectedSecret,
        string? authorizationHeader,
        string? signatureHeader,
        byte[]? rawBody)
    {
        var suppliedToken = ExtractBearerToken(authorizationHeader);
        var hasAuthorization = !string.IsNullOrWhiteSpace(authorizationHeader);
        var bearerMatched = !string.IsNullOrWhiteSpace(suppliedToken)
            && HasValidSecret(expectedSecret, suppliedToken);

        var hasSignature = !string.IsNullOrWhiteSpace(signatureHeader);
        var signatureMatched = hasSignature
            && rawBody is not null
            && HasValidHmacSignature(expectedSecret, rawBody, signatureHeader);

        if (bearerMatched || signatureMatched)
        {
            return new SteadfastWebhookAuthResult(
                Authorized: true,
                HasAuthorization: hasAuthorization,
                BearerMatched: bearerMatched,
                HasSignature: hasSignature,
                SignatureMatched: signatureMatched,
                Reason: bearerMatched && signatureMatched ? "bearer_and_signature_ok"
                    : bearerMatched ? "bearer_ok"
                    : "signature_ok");
        }

        var reason = !hasAuthorization && !hasSignature
            ? "missing_auth_and_signature"
            : hasAuthorization && hasSignature
                ? (rawBody is null ? "bearer_mismatch_form_hmac_unavailable" : "bearer_and_signature_mismatch")
                : hasAuthorization
                    ? "bearer_mismatch"
                    : (rawBody is null ? "form_signature_only_not_supported" : "signature_mismatch");

        return new SteadfastWebhookAuthResult(
            Authorized: false,
            HasAuthorization: hasAuthorization,
            BearerMatched: false,
            HasSignature: hasSignature,
            SignatureMatched: false,
            Reason: reason);
    }

    public static string? ExtractBearerToken(string? authHeader)
    {
        if (string.IsNullOrWhiteSpace(authHeader)) return null;
        const string prefix = "Bearer ";
        var trimmed = authHeader.Trim();
        if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            var token = trimmed[prefix.Length..].Trim();
            return token.Length > 0 ? token : null;
        }

        return trimmed.Any(char.IsWhiteSpace) ? null : trimmed;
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

    public static bool HasValidHmacSignature(string expectedSecret, byte[] rawBody, string? suppliedSignature)
    {
        if (string.IsNullOrWhiteSpace(suppliedSignature)) return false;

        var normalized = StripSignaturePrefix(suppliedSignature.Trim());
        if (string.IsNullOrEmpty(normalized)) return false;

        var keyBytes = Encoding.UTF8.GetBytes(expectedSecret.Trim());
        var macBytes = HMACSHA256.HashData(keyBytes, rawBody);

        var expectedHex = Convert.ToHexStringLower(macBytes);
        var normalizedLower = normalized.ToLowerInvariant();
        if (normalizedLower.Length == expectedHex.Length
            && CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHex),
                Encoding.ASCII.GetBytes(normalizedLower)))
        {
            return true;
        }

        var expectedBase64 = Convert.ToBase64String(macBytes);
        if (normalized.Length == expectedBase64.Length
            && CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedBase64),
                Encoding.ASCII.GetBytes(normalized)))
        {
            return true;
        }

        return false;
    }

    private static string StripSignaturePrefix(string value)
    {
        ReadOnlySpan<string> prefixes = ["sha256=", "hmac-sha256=", "sha256:"];
        foreach (var prefix in prefixes)
        {
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return value[prefix.Length..].Trim();
            }
        }
        return value;
    }

    private static string ResolveAuthScheme(string? authHeader)
    {
        if (string.IsNullOrWhiteSpace(authHeader)) return "none";
        var trimmed = authHeader.Trim();
        var spaceIndex = trimmed.IndexOf(' ');
        return spaceIndex > 0 ? trimmed[..spaceIndex] : "raw";
    }

    private static (int Length, string Prefix) DescribeSignature(string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader)) return (0, "none");
        var trimmed = signatureHeader.Trim();
        ReadOnlySpan<string> prefixes = ["sha256=", "hmac-sha256=", "sha256:"];
        foreach (var prefix in prefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return (trimmed.Length, prefix);
            }
        }
        return (trimmed.Length, "raw");
    }

    private static bool HasValidSecret(string expected, string supplied) =>
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(expected.Trim())),
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied.Trim())));
}
