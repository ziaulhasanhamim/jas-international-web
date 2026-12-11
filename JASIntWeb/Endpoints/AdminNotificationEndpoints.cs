using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using JASIntWeb.Services;
using Microsoft.AspNetCore.Http.Features;

namespace JASIntWeb.Endpoints;

public static class AdminNotificationEndpoints
{
    private static readonly JsonSerializerOptions SseJsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapAdminNotificationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/admin/notifications")
            .RequireAuthorization("AdminOnly");

        group.MapGet("", async (AdminNotificationService notifications, CancellationToken ct) =>
        {
            var snapshot = await notifications.GetSnapshotAsync(ct);
            return Results.Ok(snapshot);
        });

        group.MapGet("/sse", (HttpContext httpContext, AdminNotificationService notifications, CancellationToken ct) =>
        {
            httpContext.Response.Headers.CacheControl = "no-cache, no-store, no-transform";
            httpContext.Response.Headers["X-Accel-Buffering"] = "no";
            httpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            httpContext.Response.OnStarting(static state =>
            {
                var headers = ((HttpResponse)state).Headers;
                headers.CacheControl = "no-cache, no-store, no-transform";
                headers["X-Accel-Buffering"] = "no";
                return Task.CompletedTask;
            }, httpContext.Response);

            return TypedResults.ServerSentEvents(StreamNotificationsAsync(notifications, ct));
        });

        return endpoints;
    }

    private static async IAsyncEnumerable<SseItem<string>> StreamNotificationsAsync(
        AdminNotificationService notifications,
        [EnumeratorCancellation] CancellationToken ct)
    {
        using var subscription = notifications.Subscribe();

        var previous = await notifications.GetSnapshotAsync(ct);
        yield return new SseItem<string>(JsonSerializer.Serialize(previous, SseJsonOptions), eventType: "notifications");

        while (!ct.IsCancellationRequested)
        {
            var signaled = false;
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            waitCts.CancelAfter(TimeSpan.FromSeconds(15));

            try
            {
                signaled = await subscription.Reader.WaitToReadAsync(waitCts.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                yield break;
            }
            catch (OperationCanceledException)
            {
                // 15-second fallback/heartbeat elapsed without a push signal.
            }

            if (ct.IsCancellationRequested)
            {
                yield break;
            }

            if (signaled)
            {
                while (subscription.Reader.TryRead(out _)) { }
                try
                {
                    await Task.Delay(120, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // Handled below via cancellation check.
                }
                if (ct.IsCancellationRequested)
                {
                    yield break;
                }
                while (subscription.Reader.TryRead(out _)) { }
            }

            var current = await notifications.GetSnapshotAsync(ct);
            if (!string.Equals(current.Signature, previous.Signature, StringComparison.Ordinal))
            {
                previous = current;
                yield return new SseItem<string>(JsonSerializer.Serialize(current, SseJsonOptions), eventType: "notifications");
            }
            else if (!signaled)
            {
                yield return new SseItem<string>(DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), eventType: "ping");
            }
        }
    }
}
