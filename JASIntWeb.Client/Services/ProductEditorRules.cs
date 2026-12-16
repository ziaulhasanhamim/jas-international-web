using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JASIntWeb.Client.Contracts;
namespace JASIntWeb.Client.Services;

public static partial class ProductEditorRules
{
    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")] private static partial Regex Hex();
    [GeneratedRegex("^[a-z][a-z0-9_]{0,63}$")] private static partial Regex Key();
    public static Guid Identity(string kind, int id) => new(SHA256.HashData(Encoding.UTF8.GetBytes($"{kind}:{id}"))[..16]);
    public static string Signature(IEnumerable<int> options) => string.Join('-', options.Order());
    public static string ChoiceKey(IReadOnlyDictionary<int, Guid> choices) => string.Join('|', choices.Where(c => c.Value != Guid.Empty).OrderBy(c => c.Key).Select(c => $"{c.Key}:{c.Value:N}"));
    public static string AutoSku(ProductEditorDraft draft, EditorVariant variant)
    {
        var prodCode = ShortProductCode(draft.Information?.Name, draft.Id);
        var optCode = ShortOptionCode(draft, variant);
        var clientSuffix = variant.ClientId.ToString("N")[..4].ToUpperInvariant();
        return $"JAS-{prodCode}-{optCode}-{clientSuffix}";
    }

    private static string ShortProductCode(string? name, int id)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return id > 0 ? id.ToString() : "PROD";
        }

        var words = Regex.Matches(name, @"[A-Za-z0-9]+")
            .Select(m => m.Value.ToUpperInvariant())
            .ToList();

        if (words.Count == 0)
        {
            return id > 0 ? id.ToString() : "PROD";
        }

        if (words.Count == 1)
        {
            var w = words[0];
            return w.Length <= 6 ? w : w[..6];
        }

        if (words.Count == 2)
        {
            var w1 = words[0].Length <= 3 ? words[0] : words[0][..3];
            var w2 = words[1].Length <= 4 ? words[1] : words[1][..4];
            return $"{w1}-{w2}";
        }

        // 3+ words: first word (up to 3 chars) + initials/numbers for subsequent words
        var first = words[0].Length <= 3 ? words[0] : words[0][..3];
        var rest = new StringBuilder();

        for (var i = 1; i < words.Count && rest.Length < 6; i++)
        {
            var word = words[i];
            if (word.Any(char.IsAsciiDigit))
            {
                rest.Append(word.Length <= 4 ? word : word[..4]);
            }
            else
            {
                rest.Append(word[0]);
            }
        }

        var suffix = rest.ToString();
        return suffix.Length > 0 ? $"{first}-{suffix}" : first;
    }

    private static string ShortOptionCode(ProductEditorDraft draft, EditorVariant variant)
    {
        var options = draft.Attributes
            .Where(a => !a.Retired)
            .Select(a => a.Options.FirstOrDefault(o => variant.Choices.GetValueOrDefault(a.DefinitionId) == o.ClientId))
            .Where(o => o is not null)
            .ToList();

        if (options.Count == 0) return "BASE";

        var codes = new List<string>();
        foreach (var opt in options)
        {
            var code = !string.IsNullOrWhiteSpace(opt!.Code)
                ? opt.Code.Trim().ToUpperInvariant()
                : AbbreviateOption(opt.Value);

            if (!string.IsNullOrEmpty(code))
            {
                codes.Add(code);
            }
        }

        return codes.Count > 0 ? string.Join('-', codes) : "BASE";
    }

    private static string AbbreviateOption(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";

        var clean = value.Trim().ToUpperInvariant();

        return clean switch
        {
            "BLACK" => "BLK",
            "WHITE" => "WHT",
            "SILVER" => "SLV",
            "BLUE" => "BLU",
            "GREEN" => "GRN",
            "RED" => "RED",
            "GOLD" => "GLD",
            "GRAY" or "GREY" => "GRY",
            "ORANGE" => "ORG",
            "YELLOW" => "YLW",
            "PURPLE" => "PRP",
            "PINK" => "PNK",
            "MIDNIGHT BLACK" => "MBLK",
            "SPACE GRAY" or "SPACE GREY" => "SGRY",
            "ASH GRAY" or "ASH GREY" => "AGRY",
            "DARK BLUE" => "DBLU",
            "NAVY BLUE" => "NVY",
            _ => ExtractGeneralOption(clean)
        };
    }

    private static string ExtractGeneralOption(string clean)
    {
        var words = Regex.Matches(clean, @"[A-Za-z0-9]+")
            .Select(m => m.Value)
            .ToList();

        if (words.Count == 0) return "";

        if (words.Any(w => w.Any(char.IsAsciiDigit)))
        {
            var combined = string.Concat(words);
            return combined.Length <= 5 ? combined : combined[..5];
        }

        if (words.Count == 1)
        {
            return words[0].Length <= 4 ? words[0] : words[0][..3];
        }

        var initials = string.Concat(words.Select(w => w[0]));
        return initials.Length <= 4 ? initials : initials[..4];
    }
    public static void ValidateFields(IReadOnlyList<ValueField> fields, string? swatch)
    {
        if (fields.Count > 16 || fields.Select(f => f?.Key).Distinct(StringComparer.Ordinal).Count() != fields.Count
            || fields.Any(f => f is null || f.Key is null || !Key().IsMatch(f.Key) || string.IsNullOrWhiteSpace(f.Label) || f.Label.Length > 80 || !Enum.IsDefined(f.Kind)))
            throw new ArgumentException("Use up to 16 distinct fields with stable lowercase keys and labels of 1–80 characters.");
        if (!string.IsNullOrWhiteSpace(swatch) && !fields.Any(f => f.Key == swatch && f.Kind == ValueFieldKind.HexColor))
            throw new ArgumentException("Select a hex-color field for swatches.");
    }
    public static string EncodeMetadata(IReadOnlyList<ValueField> fields, IReadOnlyDictionary<string, string> values)
    {
        Dictionary<string, object> result = [];
        foreach (var (key, value) in values)
        {
            if (string.IsNullOrEmpty(value)) continue;
            var field = fields.SingleOrDefault(f => f.Key == key) ?? throw new ArgumentException($"Unknown metadata field {key}.");
            result[key] = field.Kind switch
            {
                ValueFieldKind.Text when value.Length <= 500 => value,
                ValueFieldKind.Number when decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => number,
                ValueFieldKind.Boolean when bool.TryParse(value, out var flag) => flag,
                ValueFieldKind.HexColor when Hex().IsMatch(value) => value.ToUpperInvariant(),
                _ => throw new ArgumentException($"Enter a valid {field.Kind} value for {field.Label}.")
            };
        }
        return JsonSerializer.Serialize(result);
    }
    public static Dictionary<string, string> DecodeMetadata(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText());
    }
    public static List<ValueField> DecodeFields(string json) => JsonSerializer.Deserialize<List<ValueField>>(json) ?? [];
    public static string? Swatch(string json, string? field)
    {
        if (string.IsNullOrWhiteSpace(field)) return null;
        var value = DecodeMetadata(json).GetValueOrDefault(field);
        return value is not null && Hex().IsMatch(value) ? value.ToUpperInvariant() : null;
    }

    private static readonly (string Name, string HexColor)[] KnownColors =
    [
        ("rose gold", "#B76E79"),
        ("space grey", "#6B7280"),
        ("space gray", "#6B7280"),
        ("sky blue", "#38BDF8"),
        ("ice blue", "#7DD3FC"),
        ("navy blue", "#1E3A8A"),
        ("dark blue", "#1E3A8A"),
        ("royal blue", "#1D4ED8"),
        ("forest green", "#15803D"),
        ("mint green", "#6EE7B7"),
        ("olive green", "#4D7C0F"),
        ("matte black", "#111827"),
        ("space black", "#111827"),
        ("jet black", "#000000"),
        ("midnight black", "#000000"),
        ("obsidian black", "#09090B"),
        ("black", "#000000"),
        ("white", "#FFFFFF"),
        ("pearl", "#F8FAFC"),
        ("starlight", "#F3EFEA"),
        ("cream", "#FEF3C7"),
        ("beige", "#D6C6B2"),
        ("silver", "#C0C0C0"),
        ("grey", "#6B7280"),
        ("gray", "#6B7280"),
        ("graphite", "#4B5563"),
        ("titanium", "#64748B"),
        ("charcoal", "#374151"),
        ("gold", "#D4AF37"),
        ("champagne", "#F7E7CE"),
        ("bronze", "#92400E"),
        ("copper", "#B45309"),
        ("red", "#DC2626"),
        ("scarlet", "#DC2626"),
        ("crimson", "#B91C1C"),
        ("maroon", "#7F1D1D"),
        ("blue", "#2563EB"),
        ("navy", "#1E3A8A"),
        ("cyan", "#06B6D4"),
        ("teal", "#0D9488"),
        ("green", "#16A34A"),
        ("mint", "#34D399"),
        ("olive", "#65A30D"),
        ("yellow", "#EAB308"),
        ("orange", "#EA580C"),
        ("coral", "#FB7185"),
        ("purple", "#9333EA"),
        ("violet", "#7C3AED"),
        ("lavender", "#C4B5FD"),
        ("pink", "#EC4899"),
        ("brown", "#78350F"),
        ("midnight", "#191970"),
        ("obsidian", "#09090B"),
        ("onyx", "#111827")
    ];

    public static string? InferColorHex(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var clean = label.Trim();
        if (Hex().IsMatch(clean)) return clean.ToUpperInvariant();

        var lower = clean.ToLowerInvariant();
        foreach (var (name, hex) in KnownColors)
        {
            if (string.Equals(lower, name, StringComparison.Ordinal))
            {
                return hex;
            }
        }

        var tokens = lower.Split([' ', '-', '_', '/', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var (name, hex) in KnownColors)
        {
            if (name.Contains(' '))
            {
                if (lower.Contains(name, StringComparison.Ordinal)) return hex;
            }
            else if (tokens.Contains(name, StringComparer.Ordinal))
            {
                return hex;
            }
        }

        return null;
    }

    public static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
}
