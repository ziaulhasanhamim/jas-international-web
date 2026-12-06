namespace JASIntWeb.Services.Analytics;

public sealed record VisitorCartItem(string Name, int VariantId, int Quantity);
public sealed record VisitorCart(int Id, string Status, List<VisitorCartItem> Items);
public readonly record struct VisitorCartIdentity(int? UserId, int? CartId);

public static class CurrentVisitorCarts
{
    public static async Task<Dictionary<VisitorCartIdentity, VisitorCart?>> LoadAsync(
        AppDbContext db, IEnumerable<VisitorCartIdentity> identities, CancellationToken ct = default)
    {
        var keys = identities.Distinct().ToList();
        var accounts = keys.Where(x => x.UserId.HasValue).Select(x => x.UserId!.Value).ToList();
        var ids = keys.Where(x => x.CartId.HasValue).Select(x => x.CartId!.Value).ToList();
        var carts = await db.Carts.AsNoTracking().Where(c => ids.Contains(c.Id)
            || (c.UserId != null && accounts.Contains(c.UserId.Value) && c.Status == CartStatus.Active))
            .OrderByDescending(c => c.LastActivityAt).ThenByDescending(c => c.Id)
            .Select(c => new { c.Id, c.UserId, c.Status,
                Items = c.Items.OrderBy(i => i.Id).Select(i => new VisitorCartItem(i.ProductVariant!.Product!.Name, i.ProductVariantId, i.Quantity)).ToList() })
            .ToListAsync(ct);
        var result = new Dictionary<VisitorCartIdentity, VisitorCart?>();
        foreach (var key in keys)
        {
            var cart = key.UserId.HasValue ? carts.FirstOrDefault(c => c.UserId == key.UserId && c.Status == CartStatus.Active) : null;
            cart ??= carts.FirstOrDefault(c => c.Id == key.CartId && c.UserId == key.UserId);
            result[key] = cart is not null ? new(cart.Id, cart.Status.ToString(), cart.Items)
                : key.CartId.HasValue ? new(key.CartId.Value, "Unavailable", []) : null;
        }
        return result;
    }
}
