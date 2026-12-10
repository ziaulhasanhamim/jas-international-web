using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using JASIntWeb.Services;

namespace JASIntWeb.Endpoints;

public static class AdminNotificationEndpoints
{
    public static IEndpointRouteBuilder MapAdminNotificationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/admin/notifications")
            .RequireAuthorization("AdminOnly");

        group.MapGet("", async (AdminNotificationService notifications, CancellationToken ct) =>
        {
            var snapshot = await notifications.GetSnapshotAsync(ct);
            return Results.Ok(snapshot);
        });

        group.MapGet("/sse", (AdminNotificationService notifications, CancellationToken ct) =>
        {
            return TypedResults.ServerSentEvents(StreamNotificationsAsync(notifications, ct));
        });

        return endpoints;
    }

    private static async IAsyncEnumerable<SseItem<AdminNotificationSnapshot>> StreamNotificationsAsync(
        AdminNotificationService notifications,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var previous = await notifications.GetSnapshotAsync(ct);
        yield return new SseItem<AdminNotificationSnapshot>(previous, eventType: "notifications");

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        var tick = 0;
        while (await timer.WaitForNextTickAsync(ct))
        {
            var current = await notifications.GetSnapshotAsync(ct);
            if (!string.Equals(current.Signature, previous.Signature, StringComparison.Ordinal))
            {
                previous = current;
                yield return new SseItem<AdminNotificationSnapshot>(current, eventType: "notifications");
            }
            else if (++tick % 6 == 0)
            {
                yield return new SseItem<AdminNotificationSnapshot>(current, eventType: "ping");
            }
        }
    }
}
