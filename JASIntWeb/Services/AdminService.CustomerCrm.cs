using System.ComponentModel.DataAnnotations;
using JASIntWeb.Client.Services;

namespace JASIntWeb.Services;

public sealed class CustomerContactSaveRequest
{
    public int? Id { get; set; }
    public string FullName { get; set; } = "";
    public string PhoneNumber { get; set; } = "";
    public string? AlternatePhone { get; set; }
    public string? WhatsAppNumber { get; set; }
    public string? MessengerHandle { get; set; }
    public string? Email { get; set; }
    public string? CompanyOrShopName { get; set; }
    public string SourceChannel { get; set; } = "whatsapp";
    public bool IsVip { get; set; }
    public string? Tags { get; set; }
    public string? Division { get; set; }
    public string? District { get; set; }
    public string? Thana { get; set; }
    public string? FullAddress { get; set; }
    public string? Notes { get; set; }
}

public sealed class CustomerInquiryCreateRequest
{
    public int? CustomerContactId { get; set; }
    public string? CustomerName { get; set; }
    public string? PhoneNumber { get; set; }
    public string? MessengerHandle { get; set; }
    public string SourceChannel { get; set; } = "whatsapp";
    public int? ProductId { get; set; }
    public int? ProductVariantId { get; set; }
    public string RequestedProductName { get; set; } = "";
    public int DesiredQuantity { get; set; } = 1;
    public decimal? TargetPrice { get; set; }
    public string Channel { get; set; } = "whatsapp";
    public CustomerInquiryType Type { get; set; } = CustomerInquiryType.OutOfStockRequest;
    public DateOnly? FollowUpDate { get; set; }
    public string? Notes { get; set; }
}

public sealed partial class AdminService
{
    private static string NormalizeCrmChannel(string? raw) => (raw ?? "whatsapp").Trim().ToLowerInvariant() switch
    {
        "phone" => "phone",
        "messenger" => "messenger",
        "showroom" => "showroom",
        "website" => "website",
        "referral" => "referral",
        _ => "whatsapp"
    };

    private static string? CleanOptional(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > maxLen ? trimmed[..maxLen] : trimmed;
    }

    public async Task<CustomerContact> SaveCustomerContactAsync(CustomerContactSaveRequest input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var fullName = input.FullName?.Trim() ?? "";
        if (fullName.Length is < 2 or > 120)
        {
            throw new InvalidOperationException("Contact full name must be between 2 and 120 characters.");
        }

        var rawPhone = input.PhoneNumber?.Trim() ?? "";
        var normalizedPhone = AdminCustomerDirectoryService.NormalizePhone(rawPhone);
        if (rawPhone.Length is < 6 or > 30 || normalizedPhone.Length < 6)
        {
            throw new InvalidOperationException("Enter a valid customer mobile number (at least 6 digits).");
        }

        var email = CleanOptional(input.Email, 254);
        if (email is not null && !new EmailAddressAttribute().IsValid(email))
        {
            throw new InvalidOperationException("Enter a valid email address or leave it blank.");
        }

        var division = CleanOptional(input.Division, 60);
        var district = CleanOptional(input.District, 60);
        var thana = CleanOptional(input.Thana, 80);
        if (!string.IsNullOrWhiteSpace(division) && !string.IsNullOrWhiteSpace(district) && !string.IsNullOrWhiteSpace(thana))
        {
            if (!BangladeshLocationService.DistrictsByDivision.TryGetValue(division, out var validDistricts)
                || !validDistricts.Contains(district, StringComparer.OrdinalIgnoreCase)
                || !BangladeshLocationService.ThanasByDistrict.TryGetValue(district, out var validThanas)
                || !validThanas.Contains(thana, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Choose a valid division, district, and thana combination.");
            }
        }

        CustomerContact? entity = null;
        if (input.Id is > 0)
        {
            entity = await db.CustomerContacts.SingleOrDefaultAsync(c => c.Id == input.Id.Value)
                ?? throw new InvalidOperationException("Customer contact not found.");
        }
        else
        {
            entity = await db.CustomerContacts.SingleOrDefaultAsync(c => c.NormalizedPhone == normalizedPhone);
        }

        if (entity is null)
        {
            entity = new CustomerContact
            {
                FullName = fullName,
                PhoneNumber = rawPhone,
                NormalizedPhone = normalizedPhone
            };
            db.CustomerContacts.Add(entity);
        }
        else
        {
            if (entity.NormalizedPhone != normalizedPhone
                && await db.CustomerContacts.AnyAsync(c => c.Id != entity.Id && c.NormalizedPhone == normalizedPhone))
            {
                throw new InvalidOperationException("Another saved contact already uses this phone number.");
            }
            entity.FullName = fullName;
            entity.PhoneNumber = rawPhone;
            entity.NormalizedPhone = normalizedPhone;
            entity.UpdatedAt = DateTimeOffset.UtcNow;
        }

        entity.AlternatePhone = CleanOptional(input.AlternatePhone, 30);
        entity.WhatsAppNumber = CleanOptional(input.WhatsAppNumber, 30);
        entity.MessengerHandle = CleanOptional(input.MessengerHandle, 120);
        entity.Email = email;
        entity.CompanyOrShopName = CleanOptional(input.CompanyOrShopName, 160);
        entity.SourceChannel = NormalizeCrmChannel(input.SourceChannel);
        entity.IsVip = input.IsVip;
        entity.Tags = CleanOptional(input.Tags, 300);
        entity.Division = division;
        entity.District = district;
        entity.Thana = thana;
        entity.FullAddress = CleanOptional(input.FullAddress, 400);
        entity.Notes = CleanOptional(input.Notes, 2000);

        if (!entity.UserId.HasValue)
        {
            int? matchedUserId = null;
            if (!string.IsNullOrWhiteSpace(email))
            {
                var normEmail = email.ToUpperInvariant();
                matchedUserId = await db.Users.AsNoTracking()
                    .Where(u => u.NormalizedEmail == normEmail)
                    .Select(u => (int?)u.Id)
                    .FirstOrDefaultAsync();
            }
            if (!matchedUserId.HasValue)
            {
                var usersWithPhone = await db.Users.AsNoTracking()
                    .Where(u => u.PhoneNumber != null)
                    .Select(u => new { u.Id, u.PhoneNumber })
                    .ToListAsync();
                matchedUserId = usersWithPhone
                    .FirstOrDefault(u => AdminCustomerDirectoryService.NormalizePhone(u.PhoneNumber) == normalizedPhone)
                    ?.Id;
            }
            entity.UserId = matchedUserId;
        }

        await db.SaveChangesAsync();
        return entity;
    }

    public async Task DeleteCustomerContactAsync(int contactId)
    {
        var entity = await db.CustomerContacts.SingleOrDefaultAsync(c => c.Id == contactId)
            ?? throw new InvalidOperationException("Customer contact not found.");
        db.CustomerContacts.Remove(entity);
        await db.SaveChangesAsync();
    }

    public async Task<int> CreateCustomerInquiryAsync(CustomerInquiryCreateRequest input)
    {
        ArgumentNullException.ThrowIfNull(input);

        if (input.DesiredQuantity is < 1 or > 999)
        {
            throw new InvalidOperationException("Desired quantity must be between 1 and 999.");
        }

        if (input.TargetPrice.HasValue)
        {
            Price(input.TargetPrice.Value);
        }

        CustomerContact? contact = null;
        if (input.CustomerContactId is > 0)
        {
            contact = await db.CustomerContacts.SingleOrDefaultAsync(c => c.Id == input.CustomerContactId.Value)
                ?? throw new InvalidOperationException("Customer contact not found.");
        }
        else
        {
            var rawPhone = input.PhoneNumber?.Trim() ?? "";
            var normalizedPhone = AdminCustomerDirectoryService.NormalizePhone(rawPhone);
            if (normalizedPhone.Length < 6)
            {
                throw new InvalidOperationException("Select a saved contact or enter a valid customer phone number.");
            }

            contact = await db.CustomerContacts.SingleOrDefaultAsync(c => c.NormalizedPhone == normalizedPhone);
            if (contact is null)
            {
                var name = input.CustomerName?.Trim() ?? "";
                if (name.Length < 2)
                {
                    // Fall back to any latest order's CustomerName matching this phone before rejecting
                    var orderNameCandidates = await db.Orders.AsNoTracking()
                        .Where(o => o.DeliveryAddress != null)
                        .OrderByDescending(o => o.Id)
                        .Select(o => new { o.DeliveryAddress!.CustomerName, o.DeliveryAddress.PhoneNumber })
                        .Take(200)
                        .ToListAsync();
                    name = orderNameCandidates
                        .FirstOrDefault(o => AdminCustomerDirectoryService.NormalizePhone(o.PhoneNumber) == normalizedPhone)
                        ?.CustomerName ?? "";
                }

                if (name.Length is < 2 or > 120)
                {
                    throw new InvalidOperationException("Customer name must be between 2 and 120 characters.");
                }

                contact = new CustomerContact
                {
                    FullName = name,
                    PhoneNumber = rawPhone,
                    NormalizedPhone = normalizedPhone,
                    MessengerHandle = CleanOptional(input.MessengerHandle, 120),
                    SourceChannel = NormalizeCrmChannel(input.SourceChannel)
                };
                db.CustomerContacts.Add(contact);
                await db.SaveChangesAsync();
            }
        }

        int? resolvedProductId = input.ProductId;
        int? resolvedVariantId = input.ProductVariantId;
        var requestedName = CleanOptional(input.RequestedProductName, 200) ?? "";
        var liveAvailableStock = 0;
        var hasLiveStockLink = false;

        if (resolvedVariantId is > 0)
        {
            var variant = await db.ProductVariants.AsNoTracking()
                .Include(v => v.Product)
                .Include(v => v.Options).ThenInclude(o => o.ProductAttributeOption)
                .SingleOrDefaultAsync(v => v.Id == resolvedVariantId.Value)
                ?? throw new InvalidOperationException("Selected product variant was not found.");

            resolvedProductId = variant.ProductId;
            if (string.IsNullOrWhiteSpace(requestedName))
            {
                var opts = string.Join(" / ", variant.Options
                    .Select(o => o.ProductAttributeOption?.Value)
                    .Where(v => !string.IsNullOrWhiteSpace(v)));
                requestedName = string.IsNullOrWhiteSpace(opts)
                    ? variant.Product!.Name
                    : $"{variant.Product!.Name} ({opts})";
            }

            liveAvailableStock = await db.InventoryItems.AsNoTracking()
                .Where(i => i.ProductVariantId == variant.Id)
                .Select(i => i.QuantityOnHand - i.QuantityReserved)
                .FirstOrDefaultAsync();
            hasLiveStockLink = true;
        }
        else if (resolvedProductId is > 0)
        {
            var product = await db.Products.AsNoTracking()
                .SingleOrDefaultAsync(p => p.Id == resolvedProductId.Value)
                ?? throw new InvalidOperationException("Selected product was not found.");
            if (string.IsNullOrWhiteSpace(requestedName))
            {
                requestedName = product.Name;
            }
            liveAvailableStock = await db.InventoryItems.AsNoTracking()
                .Where(i => i.ProductVariant != null && i.ProductVariant.ProductId == product.Id && i.ProductVariant.IsActive && !i.ProductVariant.IsDeleted)
                .SumAsync(i => (int?)(i.QuantityOnHand - i.QuantityReserved)) ?? 0;
            hasLiveStockLink = true;
        }

        if (string.IsNullOrWhiteSpace(requestedName))
        {
            throw new InvalidOperationException("Select a catalog product or type the product name the customer asked for.");
        }

        var initialStatus = input.Type == CustomerInquiryType.OutOfStockRequest
            ? (hasLiveStockLink && liveAvailableStock > 0 ? CustomerInquiryStatus.ReadyToNotify : CustomerInquiryStatus.WaitingForStock)
            : CustomerInquiryStatus.ReadyToNotify;

        var inquiry = new CustomerInquiry
        {
            CustomerContactId = contact.Id,
            ProductId = resolvedProductId,
            ProductVariantId = resolvedVariantId,
            RequestedProductName = requestedName,
            DesiredQuantity = input.DesiredQuantity,
            TargetPrice = input.TargetPrice,
            Channel = NormalizeCrmChannel(input.Channel),
            Type = input.Type,
            Status = initialStatus,
            Notes = CleanOptional(input.Notes, 1000),
            FollowUpDate = input.FollowUpDate
        };

        db.CustomerInquiries.Add(inquiry);
        await db.SaveChangesAsync();
        notifications?.NotifyChanged();
        return inquiry.Id;
    }

    public async Task UpdateCustomerInquiryStatusAsync(
        int inquiryId,
        CustomerInquiryStatus status,
        int? convertedOrderId = null,
        string? notesAppend = null)
    {
        var inquiry = await db.CustomerInquiries
            .Include(i => i.CustomerContact)
            .SingleOrDefaultAsync(i => i.Id == inquiryId)
            ?? throw new InvalidOperationException("Customer inquiry not found.");

        inquiry.Status = status;
        inquiry.UpdatedAt = DateTimeOffset.UtcNow;

        if (status == CustomerInquiryStatus.Contacted)
        {
            var now = DateTimeOffset.UtcNow;
            inquiry.NotifiedAt = now;
            if (inquiry.CustomerContact is not null)
            {
                inquiry.CustomerContact.LastContactedAt = now;
                inquiry.CustomerContact.UpdatedAt = now;
            }
        }

        if (convertedOrderId is > 0)
        {
            inquiry.ConvertedOrderId = convertedOrderId.Value;
        }

        if (!string.IsNullOrWhiteSpace(notesAppend))
        {
            var cleanAppend = notesAppend.Trim();
            inquiry.Notes = string.IsNullOrWhiteSpace(inquiry.Notes)
                ? cleanAppend
                : $"{inquiry.Notes}\n{cleanAppend}";
            if (inquiry.Notes.Length > 1000) inquiry.Notes = inquiry.Notes[..1000];
        }

        await db.SaveChangesAsync();
        notifications?.NotifyChanged();
    }

    public async Task DeleteCustomerInquiryAsync(int inquiryId)
    {
        var inquiry = await db.CustomerInquiries.SingleOrDefaultAsync(i => i.Id == inquiryId)
            ?? throw new InvalidOperationException("Customer inquiry not found.");
        db.CustomerInquiries.Remove(inquiry);
        await db.SaveChangesAsync();
        notifications?.NotifyChanged();
    }
}
