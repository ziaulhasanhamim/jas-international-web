using System.Text.RegularExpressions;

namespace JASIntWeb.Helpers;

internal static class PaymentInputValidation
{
    private static readonly Regex PhonePattern = new(@"^(?:\+?88)?01[3-9]\d{8}$", RegexOptions.Compiled);
    private static readonly Regex TransactionIdPattern = new(@"^[A-Za-z0-9]{6,20}$", RegexOptions.Compiled);

    internal static bool IsBangladeshMobileNumber(string? value) =>
        !string.IsNullOrWhiteSpace(value) && PhonePattern.IsMatch(value.Trim());

    internal static bool IsBkashTransactionId(string? value) =>
        !string.IsNullOrWhiteSpace(value) && TransactionIdPattern.IsMatch(value.Trim());
}
