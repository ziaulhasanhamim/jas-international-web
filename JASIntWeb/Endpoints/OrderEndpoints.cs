using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using JASIntWeb.Client.Dtos;
using JASIntWeb.Persistence;
using JASIntWeb.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace JASIntWeb.Endpoints;

public sealed record OrderPaymentSseDto(
    int OrderId,
    Guid PublicToken,
    bool IsPaymentVerified,
    bool IsCancelled,
    string Status,
    DateTimeOffset? UpdatedAt = null);

public static class OrderEndpoints
{
    extension (IEndpointRouteBuilder endpoints)
    {
        public IEndpointRouteBuilder MapOrderEndpoints()
        {
        var group = endpoints.MapGroup("/api/orders");
        endpoints.MapGet("/api/orders/{id:int}/payment-status", GetPaymentStatus);

        group.MapPost("/device-status", async (DeviceOrdersQuery query, AppDbContext db) =>
        {
            if (query.Tokens is null || query.Tokens.Count == 0)
            {
                return Results.Ok(new List<DeviceOrderDto>());
            }

            var validTokens = query.Tokens.Take(50).Distinct().ToList();

            var orders = await db.Orders.AsNoTracking()
                .Where(o => validTokens.Contains(o.PublicToken))
                .Where(o => !(o.Payments.Any(p => p.Method == PaymentMethod.Bkash) && string.IsNullOrEmpty(o.TransactionId) && string.IsNullOrEmpty(o.SenderPhoneNumber) && o.PaidAmount == 0))
                .OrderByDescending(o => o.CreatedAt)
                .Select(o => new DeviceOrderDto(
                    o.Id,
                    o.PublicToken,
                    o.CreatedAt,
                    o.Status.ToString(),
                    o.Total,
                    o.Items.Count,
                    o.Items.Select(i => i.ProductName + (string.IsNullOrEmpty(i.VariantName) ? "" : $" ({i.VariantName})")).ToList(),
                    o.DeliveryAddress != null ? o.DeliveryAddress.CustomerName : "Customer",
                    o.PaidAmount > 0 && o.Payments.Any(p => p.Method == PaymentMethod.Bkash && p.Status == PaymentStatus.Completed)
                ))
                .ToListAsync();

            return Results.Ok(orders);
        });

        group.MapGet("/{ref}/status", async (string @ref, AppDbContext db) =>
        {
            var q = db.Orders.AsNoTracking().Include(o => o.Payments).AsQueryable();
            if (int.TryParse(@ref, out int id))
            {
                q = q.Where(o => o.Id == id);
            }
            else if (Guid.TryParse(@ref, out Guid token))
            {
                q = q.Where(o => o.PublicToken == token);
            }
            else
            {
                return Results.NotFound();
            }

            var order = await q.Select(o => new
            {
                o.Id,
                o.PublicToken,
                Status = o.Status.ToString(),
                PaidAmount = o.PaidAmount,
                UpdatedAt = o.UpdatedAt ?? o.CreatedAt,
                IsPaymentVerified = o.PaidAmount > 0 && o.Payments.Any(p => p.Method == PaymentMethod.Bkash && p.Status == PaymentStatus.Completed),
                IsCancelled = o.Status == OrderStatus.Cancelled,
                HasSubmittedTrx = !string.IsNullOrEmpty(o.TransactionId),
                TransactionId = o.TransactionId
            }).FirstOrDefaultAsync();

            if (order is null) return Results.NotFound();
            return Results.Ok(order);
        });

        group.MapGet("/{ref}/sse", (string @ref, IServiceScopeFactory scopeFactory, CancellationToken ct) =>
        {
            return TypedResults.ServerSentEvents(StreamOrderEvents(@ref, scopeFactory, stopAfterPayment: false, ct));
        });

        group.MapGet("/payment-sse", (HttpContext context, IServiceScopeFactory scopeFactory, CancellationToken ct) =>
        {
            var @ref = context.Request.Query["orderid"].ToString();
            if (string.IsNullOrWhiteSpace(@ref)) @ref = context.Request.Query["token"].ToString();
            return TypedResults.ServerSentEvents(StreamOrderEvents(@ref, scopeFactory, stopAfterPayment: true, ct));
        });

        return endpoints;
    }
    }

    private static async Task<IResult> GetPaymentStatus(int id, AppDbContext db)
    {
        var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id);
        if (order == null) return Results.NotFound();
        return Results.Ok(new
        {
            id = order.Id,
            status = order.Status.ToString(),
            isPaid = order.PaidAmount > 0 && await db.Payments.AnyAsync(p => p.OrderId == id && p.Method == PaymentMethod.Bkash && p.Status == PaymentStatus.Completed),
            paidAmount = order.PaidAmount,
            trxId = order.TransactionId
        });
    }

    private static async Task<OrderPaymentSseDto?> FetchStatusAsync(
        string reference, IServiceScopeFactory scopes, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var orders = db.Orders.AsNoTracking();
        if (int.TryParse(reference, out var id))
            orders = orders.Where(o => o.Id == id);
        else if (Guid.TryParse(reference, out var token))
            orders = orders.Where(o => o.PublicToken == token);
        else
            return null;

        return await orders.Select(o => new OrderPaymentSseDto(
            o.Id,
            o.PublicToken,
            o.PaidAmount > 0 && o.Payments.Any(p => p.Method == PaymentMethod.Bkash && p.Status == PaymentStatus.Completed),
            o.Status == OrderStatus.Cancelled,
            o.Status.ToString(),
            o.UpdatedAt ?? o.CreatedAt))
            .FirstOrDefaultAsync(ct);
    }

    private static async IAsyncEnumerable<SseItem<OrderPaymentSseDto>> StreamOrderEvents(
        string? orderRef,
        IServiceScopeFactory scopeFactory,
        bool stopAfterPayment,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(orderRef)) yield break;

        var previous = await FetchStatusAsync(orderRef, scopeFactory, ct);
        if (previous is null) yield break;
        yield return new SseItem<OrderPaymentSseDto>(previous);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var tick = 0;
        while (!IsComplete(previous) && await timer.WaitForNextTickAsync(ct))
        {
            var current = await FetchStatusAsync(orderRef, scopeFactory, ct);
            if (current is null) yield break;
            if (current != previous)
            {
                previous = current;
                yield return new SseItem<OrderPaymentSseDto>(current);
            }
            else if (++tick % 5 == 0)
            {
                yield return new SseItem<OrderPaymentSseDto>(current, eventType: "ping");
            }
        }

        bool IsComplete(OrderPaymentSseDto status) =>
            status.IsCancelled || status.Status == nameof(OrderStatus.Delivered) || (stopAfterPayment && status.IsPaymentVerified);
    }
}
