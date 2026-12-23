using JASIntWeb.Client.Dtos;

namespace JASIntWeb.Services.Seo;

/// <summary>
/// Builds factual, database-grounded FAQs for a product page so that both the
/// visible FAQ accordion and the <c>FAQPage</c> JSON-LD remain 100% consistent
/// without inventing specs or policies.
/// </summary>
public static class ProductFaqBuilder
{
    public static List<(string Question, string Answer)> Build(
        string productName,
        string? brandName,
        decimal price,
        decimal? originalPrice,
        bool inStock,
        string? warrantyInfo,
        decimal khulnaDeliveryFee,
        decimal outsideDeliveryFee,
        string showroomAddress,
        string supportPhone,
        IReadOnlyList<ProductAttributeDto>? attributes = null)
    {
        var name = productName.Trim();
        var faqs = new List<(string Question, string Answer)>();

        if (price > 0)
        {
            var discountNote = originalPrice.HasValue && originalPrice.Value > price
                ? $" (regular price ৳{originalPrice.Value:N0})"
                : string.Empty;
            var stockNote = inStock
                ? "It is currently in stock and ready to ship with Cash on Delivery across Bangladesh."
                : "It is currently out of stock; you can request a back-in-stock notification on this page.";

            faqs.Add((
                $"What is the price of {name} in Bangladesh?",
                $"The current price of {name} at JAS International is ৳{price:N0}{discountNote}. {stockNote}"
            ));
        }

        if (attributes is { Count: > 0 })
        {
            var optionParts = attributes
                .Where(a => a.Values.Count > 0)
                .Select(a => $"{a.Name}: {string.Join(", ", a.Values.Select(v => v.Value))}")
                .ToList();

            if (optionParts.Count > 0)
            {
                faqs.Add((
                    $"What options are available for {name}?",
                    $"Available options for {name} include {string.Join("; ", optionParts)}. Select your preferred option above to see live price and stock."
                ));
            }
        }

        var warrantyText = !string.IsNullOrWhiteSpace(warrantyInfo)
            ? $"It includes {warrantyInfo.Trim()}, plus our 7-day replacement guarantee for factory defects."
            : "It includes our 7-day replacement guarantee if your device arrives with a factory defect.";

        faqs.Add((
            $"Does {name} come with a warranty?",
            warrantyText
        ));

        faqs.Add((
            $"How much is delivery for {name} and how fast will it arrive?",
            $"Orders confirmed before 4:00 PM are dispatched on the same business day. Inside Khulna delivery is ৳{khulnaDeliveryFee:N0} (1–2 business days) and nationwide delivery outside Khulna is ৳{outsideDeliveryFee:N0} (2–4 business days) with Cash on Delivery."
        ));

        var authenticitySubject = !string.IsNullOrWhiteSpace(brandName) && !ProductIdentifierHelper.IsOwnOrGenericBrand(brandName)
            ? $"an authentic {brandName.Trim()} product"
            : "an authentic product";

        faqs.Add((
            $"Is {name} original and can I buy it from your Khulna showroom?",
            $"Yes, JAS International sells {authenticitySubject}. You can order online for nationwide delivery or visit our showroom at {showroomAddress.Trim()} (Phone: {supportPhone.Trim()})."
        ));

        return faqs;
    }
}
