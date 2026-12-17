using System.Text.RegularExpressions;

namespace JASIntWeb.Helpers;

public static class PaymentInputValidation
{
    private static readonly Regex PhonePattern = new(@"^(?:\+?88)?01[3-9]\d{8}$", RegexOptions.Compiled);
    private static readonly Regex TransactionIdPattern = new(@"^[A-Za-z0-9]{6,20}$", RegexOptions.Compiled);

    public static string CompactPhoneInput(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        Span<char> buffer = stackalloc char[value.Length];
        var len = 0;
        foreach (var ch in value)
        {
            if (ch is ' ' or '\t' or '-' or '(' or ')') continue;
            buffer[len++] = ch;
        }
        return new string(buffer[..len]);
    }

    public static string ToBangladeshLocalPhone(string? value)
    {
        var compact = CompactPhoneInput(value);
        if (!PhonePattern.IsMatch(compact)) return compact;
        if (compact.StartsWith("+88", StringComparison.Ordinal)) return compact[3..];
        if (compact.StartsWith("88", StringComparison.Ordinal)) return compact[2..];
        return compact;
    }

    public static bool IsBangladeshMobileNumber(string? value) =>
        PhonePattern.IsMatch(CompactPhoneInput(value));

    public static bool IsBkashTransactionId(string? value) =>
        !string.IsNullOrWhiteSpace(value) && TransactionIdPattern.IsMatch(value.Trim());
}
