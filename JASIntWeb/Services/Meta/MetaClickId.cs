namespace JASIntWeb.Services.Meta;

/// <summary>Meta click IDs are opaque and case sensitive. Never repair or normalize their contents.</summary>
public static class MetaClickId
{
    public static string? Validate(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '_' and not '-' and not '.'))
            return null;
        if (value.Equals("fbclid", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("test", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("demo", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("fake", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("sample", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("undefined", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("null", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("TEST_FBCLID", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("TEST-FBCLID", StringComparison.OrdinalIgnoreCase))
            return null;
        return value;
    }

    public static string? ValidateFbc(string? value)
    {
        if (value is null) return null;
        var parts = value.Split('.', 4);
        return parts.Length == 4 && parts[0] == "fb" && parts[1].Length > 0 &&
            parts[1].All(char.IsAsciiDigit) && parts[2].Length == 13 && parts[2].All(char.IsAsciiDigit) &&
            Validate(parts[3]) is not null ? value : null;
    }

    public static string? Extract(string? fbc) => ValidateFbc(fbc)?.Split('.', 4)[3];

    // On a landing URL, an invalid or ambiguous click must not be attributed to an earlier ad.
    public static string? ResolveLanding(string? existingFbc, IQueryCollection query)
    {
        if (!query.TryGetValue("fbclid", out var values))
            return ValidateFbc(existingFbc);

        return values.Count == 1 && Validate(values[0]) is { } click
            ? Resolve(existingFbc, click)
            : null;
    }

    public static string? ValidatePair(string? fbc, string? fbclid)
    {
        var valid = ValidateFbc(fbc);
        return fbclid is null || Extract(valid) == fbclid ? valid : null;
    }

    public static string? Build(string? fbclid, DateTimeOffset? observedAt = null) =>
        Validate(fbclid) is { } valid ? $"fb.1.{(observedAt ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds()}.{valid}" : null;

    public static string? Resolve(string? existingFbc, string? fbclid, DateTimeOffset? observedAt = null)
    {
        var existing = ValidateFbc(existingFbc);
        var click = Validate(fbclid);
        return click is null || Extract(existing) == click ? existing : Build(click, observedAt);
    }
}
