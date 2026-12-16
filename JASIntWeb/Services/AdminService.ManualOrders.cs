using System.ComponentModel.DataAnnotations;
using System.Data;
using JASIntWeb.Client.Services;

namespace JASIntWeb.Services;

public sealed record ManualOrderLineRequest(
    int ProductVariantId,
    int Quantity,
    decimal? UnitPriceOverride = null);

public sealed class ManualOrderRequest
{
    public string Channel { get; set; } = "whatsapp";
    public string CustomerName { get; set; } = "";
    public string PhoneNumber { get; set; } = "";
    public string? Email { get; set; }
    public string Division { get; set; } = "Khulna";
    public string District { get; set; } = "Khulna";
    public string Thana { get; set; } = "Khulna Sadar";
    public string StreetAddress { get; set; } = "";
    public decimal DeliveryCharge { get; set; }
    public decimal DiscountAmount { get; set; }
    public OrderStatus InitialStatus { get; set; } = OrderStatus.Processing;
    public PaymentMethod? AdvancePaymentMethod { get; set; }
    public decimal AdvancePaidAmount { get; set; }
    public string? AdvanceReference { get; set; }
    public string? SenderPhoneNumber { get; set; }
    public string? AdminNotes { get; set; }
    public bool SendConfirmationEmail { get; set; }
    public List<ManualOrderLineRequest> Items { get; set; } = [];
}

public sealed partial class AdminService
{
    public async Task<int> CreateManualOrderAsync(ManualOrderRequest input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var customerName = input.CustomerName?.Trim() ?? "";
        if (customerName.Length is < 2 or > 120)
        {
            throw new InvalidOperationException("Customer name must be between 2 and 120 characters.");
        }

        var rawPhone = input.PhoneNumber?.Trim() ?? "";
        var phoneDigits = new string(rawPhone.Where(char.IsDigit).ToArray());
        if (rawPhone.Length is < 6 or > 30 || phoneDigits.Length < 6)
        {
            throw new InvalidOperationException("Enter a valid customer mobile number.");
        }

        var email = string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim();
        if (email is not null)
        {
            if (email.Length > 254 || !new EmailAddressAttribute().IsValid(email))
            {
                throw new InvalidOperationException("Enter a valid customer email address or leave it blank.");
            }
        }

        var division = input.Division?.Trim() ?? "";
        var district = input.District?.Trim() ?? "";
        var thana = input.Thana?.Trim() ?? "";
        if (!BangladeshLocationService.DistrictsByDivision.TryGetValue(division, out var validDistricts)
            || !validDistricts.Contains(district, StringComparer.OrdinalIgnoreCase)
            || !BangladeshLocationService.ThanasByDistrict.TryGetValue(district, out var validThanas)
            || !validThanas.Contains(thana, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Choose a valid division, district, and thana combination.");
        }

        var streetAddress = input.StreetAddress?.Trim() ?? "";
        if (streetAddress.Length is < 3 or > 400)
        {
            throw new InvalidOperationException("Detailed delivery address must be between 3 and 400 characters.");
        }

        if (input.Items.Count == 0 || input.Items.Count > 100)
        {
            throw new InvalidOperationException("Add between 1 and 100 items to the order.");
        }

        if (input.Items.Any(i => i.ProductVariantId <= 0 || i.Quantity is < 1 or > 99))
        {
            throw new InvalidOperationException("Each order item quantity must be between 1 and 99.");
        }

        foreach (var line in input.Items)
        {
            if (line.UnitPriceOverride.HasValue)
            {
                Price(line.UnitPriceOverride.Value);
            }
        }

        Price(input.DeliveryCharge);
        Price(input.DiscountAmount);

        if (input.InitialStatus is not (OrderStatus.Pending or OrderStatus.Processing or OrderStatus.Delivered))
        {
            throw new InvalidOperationException("New manual orders can start as Pending, Processing, or Delivered.");
        }

        var advancePaid = input.AdvancePaidAmount;
        PaymentMethod? advanceMethod = input.AdvancePaymentMethod;
        if (advancePaid < 0m)
        {
            throw new InvalidOperationException("Advance payment amount cannot be negative.");
        }

        if (advancePaid > 0m)
        {
            if (!advanceMethod.HasValue || !OrderPaymentState.IsAdvanceMethod(advanceMethod.Value))
            {
                throw new InvalidOperationException("Select a valid payment method for the advance payment received.");
            }

            Price(advancePaid);
        }
        else
        {
            advanceMethod = null;
        }

        var channelSlug = OrderChannelHelper.NormalizeSlug(input.Channel);
        var channelInfo = OrderChannelHelper.ManualChannels.First(c => c.Slug == channelSlug);

        var requestedQuantities = input.Items
            .GroupBy(i => i.ProductVariantId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

        if (requestedQuantities.Values.Any(q => q > 99))
        {
            throw new InvalidOperationException("Combined quantity for any single variant cannot exceed 99.");
        }

        var normalizedInputPhone = AdminCustomerDirectoryService.NormalizePhone(rawPhone);
        var cleanRef = string.IsNullOrWhiteSpace(input.AdvanceReference) ? null : input.AdvanceReference.Trim();
        if (cleanRef?.Length > 100) cleanRef = cleanRef[..100];

        var cleanSenderPhone = string.IsNullOrWhiteSpace(input.SenderPhoneNumber) ? null : input.SenderPhoneNumber.Trim();
        if (cleanSenderPhone?.Length > 30) cleanSenderPhone = cleanSenderPhone[..30];

        var cleanNotes = string.IsNullOrWhiteSpace(input.AdminNotes) ? null : input.AdminNotes.Trim();
        if (cleanNotes?.Length > 1000) cleanNotes = cleanNotes[..1000];

        Order createdOrder;

        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            var variantsById = new Dictionary<int, ProductVariant>();
            var inventoriesByVariantId = new Dictionary<int, InventoryItem>();

            foreach (var variantId in requestedQuantities.Keys.OrderBy(id => id))
            {
                await db.Database.ExecuteSqlAsync(
                    $"SELECT \"Id\" FROM \"InventoryItems\" WHERE \"ProductVariantId\" = {variantId} FOR UPDATE");

                var variant = await db.ProductVariants
                    .Include(v => v.Product)
                    .Include(v => v.Options)
                        .ThenInclude(o => o.ProductAttributeOption!)
                            .ThenInclude(opt => opt.ProductAttributeDefinition)
                    .SingleOrDefaultAsync(v => v.Id == variantId);

                if (variant is null || variant.IsDeleted || !variant.IsActive || variant.Product is null || variant.Product.IsDeleted)
                {
                    throw new InvalidOperationException($"Product variant #{variantId} is unavailable or deleted.");
                }

                var inventory = await db.InventoryItems.SingleOrDefaultAsync(i => i.ProductVariantId == variantId);
                var needed = requestedQuantities[variantId];
                if (inventory is null || inventory.AvailableQuantity < needed)
                {
                    var available = inventory?.AvailableQuantity ?? 0;
                    throw new InvalidOperationException($"{variant.Product.Name}: only {available} units available, cannot fulfill {needed}.");
                }

                variantsById[variantId] = variant;
                inventoriesByVariantId[variantId] = inventory;
            }

            var offerLookup = campaignPricing is not null
                ? await campaignPricing.ResolveVariantOffersAsync(
                    variantsById.Values.Select(v => (v.ProductId, v.Id, v.SellingPrice, v.CompareAtPrice)).ToList())
                : new Dictionary<int, ActiveCampaignDiscountDto>();

            var orderItems = new List<OrderItem>(input.Items.Count);
            decimal subtotal = 0m;

            foreach (var line in input.Items)
            {
                var variant = variantsById[line.ProductVariantId];
                var defaultPrice = offerLookup.TryGetValue(variant.Id, out var offer) && offer.EffectivePrice < variant.SellingPrice
                    ? offer.EffectivePrice
                    : variant.SellingPrice;
                var unitPrice = line.UnitPriceOverride ?? defaultPrice;
                var lineTotal = decimal.Round(unitPrice * line.Quantity, 2);

                var variantLabel = string.Join(" / ", variant.Options
                    .OrderBy(o => o.ProductAttributeOption?.ProductAttributeDefinition?.SortOrder ?? int.MaxValue)
                    .ThenBy(o => o.ProductAttributeDefinitionId)
                    .Select(o => o.ProductAttributeOption?.Value)
                    .Where(v => !string.IsNullOrWhiteSpace(v)));
                if (string.IsNullOrWhiteSpace(variantLabel))
                {
                    variantLabel = !string.IsNullOrWhiteSpace(variant.SKU) ? variant.SKU : "Standard";
                }

                subtotal += lineTotal;
                orderItems.Add(new OrderItem
                {
                    ProductVariantId = variant.Id,
                    ProductVariant = variant,
                    ProductName = variant.Product!.Name,
                    VariantName = variantLabel,
                    UnitPrice = unitPrice,
                    UnitCost = variant.CostPrice,
                    Quantity = line.Quantity,
                    LineTotal = lineTotal
                });
            }

            if (input.DiscountAmount > subtotal + input.DeliveryCharge)
            {
                throw new InvalidOperationException("Discount amount cannot exceed subtotal plus delivery charge.");
            }

            var total = Math.Max(0m, decimal.Round(subtotal + input.DeliveryCharge - input.DiscountAmount, 2));
            if (advancePaid > total)
            {
                throw new InvalidOperationException($"Advance payment (৳{advancePaid:N2}) cannot exceed the order total (৳{total:N2}).");
            }

            int? matchedUserId = null;
            if (!string.IsNullOrWhiteSpace(email))
            {
                var normalizedEmail = email.ToUpperInvariant();
                matchedUserId = await db.Users.AsNoTracking()
                    .Where(u => u.NormalizedEmail == normalizedEmail)
                    .Select(u => (int?)u.Id)
                    .FirstOrDefaultAsync();
            }

            if (!matchedUserId.HasValue && normalizedInputPhone.Length >= 6)
            {
                var phoneCandidates = await db.Users.AsNoTracking()
                    .Where(u => u.PhoneNumber != null)
                    .Select(u => new { u.Id, u.PhoneNumber })
                    .ToListAsync();
                matchedUserId = phoneCandidates
                    .FirstOrDefault(u => AdminCustomerDirectoryService.NormalizePhone(u.PhoneNumber) == normalizedInputPhone)
                    ?.Id;
            }

            foreach (var (variantId, qty) in requestedQuantities)
            {
                var inventory = inventoriesByVariantId[variantId];
                if (input.InitialStatus == OrderStatus.Delivered)
                {
                    inventory.QuantityOnHand -= qty;
                }
                else
                {
                    inventory.QuantityReserved += qty;
                }
            }

            var now = DateTimeOffset.UtcNow;
            var deliveryAddress = new DeliveryAddress
            {
                CustomerName = customerName,
                PhoneNumber = rawPhone,
                Email = email,
                FullAddress = streetAddress,
                Division = division,
                District = district,
                Thana = thana,
                City = thana,
                CustomerId = matchedUserId
            };

            var remainingDue = Math.Max(0m, total - advancePaid);
            createdOrder = new Order
            {
                PublicToken = Guid.NewGuid(),
                CheckoutToken = Guid.NewGuid(),
                UserId = matchedUserId,
                Status = input.InitialStatus,
                DeliveredAt = input.InitialStatus == OrderStatus.Delivered ? now : null,
                DeliveryAddressId = 0,
                DeliveryAddress = deliveryAddress,
                Subtotal = subtotal,
                DeliveryCharge = input.DeliveryCharge,
                DiscountAmount = input.DiscountAmount,
                Total = total,
                PaidAmount = advancePaid,
                RequiredAdvanceAmount = 0m,
                CodAmountToCollect = remainingDue,
                PaymentReferenceCode = $"JAS{Random.Shared.Next(1000, 9999)}",
                SenderPhoneNumber = advanceMethod == PaymentMethod.Bkash ? cleanSenderPhone : null,
                TransactionId = advanceMethod == PaymentMethod.Bkash ? cleanRef : null,
                AdminNotes = cleanNotes,
                UtmSource = channelSlug,
                UtmMedium = "admin_order",
                FirstTouchSource = channelSlug,
                LastTouchSource = channelSlug,
                CreatedAt = now,
                UpdatedAt = now,
                Items = orderItems
            };

            if (advanceMethod.HasValue && advancePaid > 0m)
            {
                createdOrder.Payments.Add(new Payment
                {
                    OrderId = 0,
                    Method = advanceMethod.Value,
                    Status = PaymentStatus.Completed,
                    Amount = advancePaid,
                    ExternalReference = cleanRef
                });
            }

            if (input.InitialStatus == OrderStatus.Delivered)
            {
                if (remainingDue > 0m)
                {
                    createdOrder.Payments.Add(new Payment
                    {
                        OrderId = 0,
                        Method = PaymentMethod.CashOnDelivery,
                        Status = PaymentStatus.Completed,
                        Amount = remainingDue
                    });
                }
            }
            else if (remainingDue > 0m || createdOrder.Payments.Count == 0)
            {
                createdOrder.Payments.Add(new Payment
                {
                    OrderId = 0,
                    Method = PaymentMethod.CashOnDelivery,
                    Status = PaymentStatus.Pending,
                    Amount = 0m
                });
            }

            db.Orders.Add(createdOrder);

            db.OrderTimelineEvents.Add(new OrderTimelineEvent
            {
                Order = createdOrder,
                Title = $"Order Created ({channelInfo.Label})",
                Description = $"Admin placed {channelInfo.Label} order for {customerName} totalling ৳{total:N2}.",
                Actor = "Admin Staff",
                BadgeColor = input.InitialStatus == OrderStatus.Delivered ? "emerald" : "blue"
            });

            if (advanceMethod.HasValue && advancePaid > 0m)
            {
                var methodName = OrderPaymentState.MethodLabel(advanceMethod.Value);
                var refSuffix = string.IsNullOrWhiteSpace(cleanRef) ? "" : $" (Ref: {cleanRef})";
                db.OrderTimelineEvents.Add(new OrderTimelineEvent
                {
                    Order = createdOrder,
                    Title = $"Advance Recorded ({methodName})",
                    Description = $"৳{advancePaid:N2} recorded via {methodName}{refSuffix}. Remaining COD: ৳{remainingDue:N2}.",
                    Actor = "Admin Staff",
                    BadgeColor = "emerald"
                });
            }

            await db.SaveChangesAsync();

            if (input.InitialStatus == OrderStatus.Delivered)
            {
                foreach (var (variantId, qty) in requestedQuantities)
                {
                    db.InventoryTransactions.Add(new InventoryTransaction
                    {
                        ProductVariantId = variantId,
                        QuantityChange = -qty,
                        Type = InventoryTransactionType.Sale,
                        ReferenceType = "Order",
                        ReferenceId = createdOrder.Id,
                        Note = $"Manual order ({channelInfo.Label}) delivered"
                    });
                }

                await db.SaveChangesAsync();
            }

            await tx.CommitAsync();
        }

        notifications?.NotifyChanged();

        if (catalog is not null)
        {
            await catalog.InvalidateProductCacheAsync();
        }

        if (input.SendConfirmationEmail && !string.IsNullOrWhiteSpace(createdOrder.DeliveryAddress?.Email))
        {
            try
            {
                await mailService.SendOrderPlacedEmailAsync(createdOrder);
            }
            catch
            {
                // Keep created order intact even if mail delivery fails.
            }
        }

        return createdOrder.Id;
    }

    public sealed record BulkOrderUpdateResult(int Succeeded, int Failed, IReadOnlyList<string> Errors);

    public async Task<BulkOrderUpdateResult> BulkUpdateOrderStatusAsync(IReadOnlyList<int> orderIds, OrderStatus targetStatus)
    {
        if (orderIds is null || orderIds.Count == 0)
        {
            throw new InvalidOperationException("Select at least one order first.");
        }

        if (targetStatus is not (OrderStatus.Processing or OrderStatus.InTransit or OrderStatus.Delivered))
        {
            throw new InvalidOperationException("Bulk actions only support Processing, In Transit, or Delivered.");
        }

        var succeeded = 0;
        var errors = new List<string>();
        foreach (var orderId in orderIds.Where(id => id > 0).Distinct().Take(50))
        {
            try
            {
                var snapshot = await db.Orders.AsNoTracking()
                    .Where(o => o.Id == orderId)
                    .Select(o => new
                    {
                        o.CourierName,
                        o.CourierTrackingId,
                        o.CourierTrackingUrl,
                        o.ConsignmentId,
                        o.AdminNotes
                    })
                    .SingleOrDefaultAsync();

                await ChangeOrderAsync(new OrderEditForm
                {
                    Id = orderId,
                    Status = targetStatus.ToString(),
                    CourierName = snapshot?.CourierName,
                    CourierTrackingId = snapshot?.CourierTrackingId,
                    CourierTrackingUrl = snapshot?.CourierTrackingUrl,
                    ConsignmentId = snapshot?.ConsignmentId,
                    AdminNotes = snapshot?.AdminNotes
                });
                succeeded++;
            }
            catch (Exception ex)
            {
                db.ChangeTracker.Clear();
                errors.Add($"Order #{orderId}: {ex.Message}");
            }
        }

        if (succeeded > 0)
        {
            notifications?.NotifyChanged();
        }

        return new BulkOrderUpdateResult(succeeded, errors.Count, errors);
    }
}
