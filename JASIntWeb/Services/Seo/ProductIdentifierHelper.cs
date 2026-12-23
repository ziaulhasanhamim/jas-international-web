namespace JASIntWeb.Services.Seo;

/// <summary>
/// Validates global product identifiers (GTIN-8/12/13/14) and determines
/// accurate Google Merchant Center <c>identifier_exists</c> semantics.
/// Internal store-generated EAN-8 barcodes (restricted circulation prefixes)
/// are intentionally excluded from global GTIN output.
/// </summary>
public static class ProductIdentifierHelper
{
    private static readonly HashSet<string> OwnOrGenericBrands = new(StringComparer.OrdinalIgnoreCase)
    {
        "JAS International",
        "JAS",
        "Unbranded",
        "Generic",
        "No Brand",
        "Non-Brand",
        "OEM",
        "N/A",
        "NA",
        "None"
    };

    /// <summary>
    /// Returns a normalized digits-only GTIN when the input is a valid GS1 GTIN-8,
    /// UPC-A (12), EAN-13 (13), or GTIN-14 (14) with a passing check digit and is not
    /// a restricted/in-store circulation code (such as internal <c>000xxxxx</c> EAN-8s).
    /// Returns <see langword="null"/> otherwise.
    /// </summary>
    public static string? NormalizeValidGtin(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var digits = new string(raw.Where(c => c is >= '0' and <= '9').ToArray());
        if (digits.Length is not (8 or 12 or 13 or 14))
        {
            return null;
        }

        // Guard against stray letters or garbage mixed into the barcode value.
        foreach (var ch in raw.Trim())
        {
            if (ch is not (>= '0' and <= '9') and not '-' and not ' ')
            {
                return null;
            }
        }

        // Reject GS1 restricted/in-store circulation prefixes (including auto-generated EAN-8 IDs like 00017152).
        if (digits.Length == 8 && (digits[0] == '0' || digits[0] == '2'))
        {
            return null;
        }

        if (digits.Length == 13 && (digits.StartsWith("02", StringComparison.Ordinal)
            || digits.StartsWith("04", StringComparison.Ordinal)
            || digits[0] == '2'))
        {
            return null;
        }

        return HasValidGs1CheckDigit(digits) ? digits : null;
    }

    public static bool HasValidGs1CheckDigit(string digits)
    {
        if (string.IsNullOrEmpty(digits) || digits.Length < 2)
        {
            return false;
        }

        var sum = 0;
        var weight = 3;
        for (var i = digits.Length - 2; i >= 0; i--)
        {
            var d = digits[i] - '0';
            if (d is < 0 or > 9)
            {
                return false;
            }

            sum += d * weight;
            weight = weight == 3 ? 1 : 3;
        }

        var expectedCheck = (10 - (sum % 10)) % 10;
        var actualCheck = digits[^1] - '0';
        return expectedCheck == actualCheck;
    }

    public static bool IsOwnOrGenericBrand(string? brandName) =>
        string.IsNullOrWhiteSpace(brandName) || OwnOrGenericBrands.Contains(brandName.Trim());

    /// <summary>
    /// Returns true only when we should explicitly emit <c>identifier_exists=false</c>
    /// (custom, unbranded, or store-brand items with no valid GTIN or MPN).
    /// Known third-party brands without a stored GTIN should omit <c>identifier_exists</c>
    /// rather than falsely declaring that no manufacturer identifier exists.
    /// </summary>
    public static bool ShouldDeclareIdentifierMissing(string? brandName, string? validGtin, string? mpn = null) =>
        string.IsNullOrWhiteSpace(validGtin)
        && string.IsNullOrWhiteSpace(mpn)
        && IsOwnOrGenericBrand(brandName);
}
