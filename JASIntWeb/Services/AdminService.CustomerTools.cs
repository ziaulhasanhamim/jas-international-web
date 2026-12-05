using JASIntWeb.Client.Services;
using Microsoft.EntityFrameworkCore;

namespace JASIntWeb.Services;

public sealed partial class AdminService
{
    public async Task UpdateOrderAddressAsync(int orderId, OrderAddressEdit input, int actorId)
    {
        Validate(input);
        var phone = BangladeshPhone.Normalize(input.PhoneNumber) ?? throw new InvalidOperationException("Enter a valid Bangladesh mobile number.");
        if (!BangladeshLocationService.DistrictsByDivision.TryGetValue(input.Division.Trim(), out var districts)
            || !districts.Contains(input.District.Trim(), StringComparer.OrdinalIgnoreCase)
            || !BangladeshLocationService.ThanasByDistrict.TryGetValue(input.District.Trim(), out var thanas)
            || !thanas.Contains(input.Thana.Trim(), StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a valid division, district and thana combination.");
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlAsync($"SELECT \"Id\" FROM \"Orders\" WHERE \"Id\" = {orderId} FOR UPDATE");
        var order = await db.Orders.Include(o => o.DeliveryAddress).SingleOrDefaultAsync(o => o.Id == orderId)
            ?? throw new InvalidOperationException("Order not found.");
        if (order.Status is not (OrderStatus.Pending or OrderStatus.Processing))
            throw new InvalidOperationException("Delivery details can be edited before dispatch. Contact the courier for a dispatched order.");
        // Address records may be shared. Keep this correction specific to this order.
        order.DeliveryAddress = new DeliveryAddress
        {
            CustomerName = input.CustomerName.Trim(), PhoneNumber = phone,
            Email = string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim(),
            Division = input.Division.Trim(), District = input.District.Trim(), Thana = input.Thana.Trim(),
            City = input.Thana.Trim(), FullAddress = input.FullAddress.Trim(), CustomerId = order.DeliveryAddress?.CustomerId
        };
        order.UpdatedAt = DateTimeOffset.UtcNow;
        db.OrderTimelineEvents.Add(new() { OrderId = order.Id, Title = "Delivery address updated",
            Description = "Delivery contact and address corrected. Saved order charges were kept unchanged.", Actor = $"Admin #{actorId}", BadgeColor = "blue" });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public async Task SendCustomerOrderEmailAsync(int orderId, OrderCustomerEmail input, int actorId)
    {
        Validate(input);
        if (input.Template is not ("order-update" or "payment-reminder" or "delivery-update") || input.Subject.Any(c => c is '\r' or '\n'))
            throw new InvalidOperationException("Choose a valid template and a single-line subject.");
        var order = await db.Orders.Include(o => o.DeliveryAddress).Include(o => o.User).Include(o => o.Payments)
            .SingleOrDefaultAsync(o => o.Id == orderId) ?? throw new InvalidOperationException("Order not found.");
        var recipient = order.DeliveryAddress?.Email ?? order.User?.Email;
        if (string.IsNullOrWhiteSpace(recipient) || !string.Equals(recipient.Trim(), input.ExpectedRecipient.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The customer email is missing or has changed. Reload the order and review the recipient.");
        if (input.Template == "payment-reminder" && OrderPaymentState.IsVerified(order))
            throw new InvalidOperationException("Payment is already verified. Use the order update template instead.");
        if (!await mailService.SendAsync(recipient.Trim(), input.Subject.Trim(), input.Message.Trim()))
            throw new InvalidOperationException("The email provider did not accept the message. Check mail configuration and try again.");
        db.OrderTimelineEvents.Add(new() { OrderId = order.Id, Title = "Customer email sent",
            Description = $"Accepted for delivery to {recipient}: {input.Subject.Trim()}", Actor = $"Admin #{actorId}", BadgeColor = "blue" });
        await db.SaveChangesAsync();
    }
}
