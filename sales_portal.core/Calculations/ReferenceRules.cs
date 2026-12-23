using System.Text.RegularExpressions;
using sales_portal.domain.Enums;

namespace sales_portal.core.Calculations;

/// <summary>
/// Format rules for document references. Offers: <c>Loc/0042-2026/YL/JD</c>.
/// Purchase orders: <c>PO-Loc/0001-2026/YL/JD</c>. Legacy <c>0000/YYYY</c>
/// references are still read for their sequence only.
/// </summary>
public static class ReferenceRules
{
    public const string Pattern =
        @"^(?<type>PO-Loc|PO-Int|Loc|Int)/(?<sequence>\d+)(?:-(?<year>\d{4}))?/YL/(?<initials>[A-Za-z0-9]+)$";

    public const string ExpectedFormat = "Loc/0000-2026/YL/JD";

    private static readonly Regex ReferenceRegex = new(
        Pattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Builds a reference from its parts. The year comes from the document's sequence year.</summary>
    public static string Build(OfferType type, int sequence, string initials, int year)
        => $"{type}/{sequence:0000}-{year:0000}/YL/{initials.Trim().ToUpperInvariant()}";

    /// <summary>Builds a PO reference from its parts. The year comes from the document's sequence year.</summary>
    public static string BuildPurchaseOrder(string poType, int sequence, string initials, int year)
        => $"{poType}/{sequence:0000}-{year:0000}/YL/{initials.Trim().ToUpperInvariant()}";

    /// <summary>True when the reference follows the type/serial-year/YL/initials format.</summary>
    public static bool IsValid(string? reference)
        => !string.IsNullOrWhiteSpace(reference) && ReferenceRegex.IsMatch(reference.Trim());

    /// <summary>Splits a reference into its type, sequence and initials.</summary>
    public static bool TryParse(string? reference, out OfferType type, out int sequence, out string initials)
        => TryParse(reference, out type, out sequence, out initials, out _);

    /// <summary>Splits a reference into its type, sequence, initials and issue year (0 on legacy references).</summary>
    public static bool TryParse(
        string? reference,
        out OfferType type,
        out int sequence,
        out string initials,
        out int year)
    {
        type = OfferType.Loc;
        sequence = 0;
        initials = string.Empty;
        year = 0;

        if (!TryParseDocument(reference, out var parsedType, out sequence, out initials, out year))
            return false;

        if (string.Equals(parsedType, nameof(OfferType.Loc), StringComparison.OrdinalIgnoreCase))
        {
            type = OfferType.Loc;
            return true;
        }

        if (string.Equals(parsedType, nameof(OfferType.Int), StringComparison.OrdinalIgnoreCase))
        {
            type = OfferType.Int;
            return true;
        }

        sequence = 0;
        initials = string.Empty;
        year = 0;
        return false;
    }

    /// <summary>Parses any supported reference (Loc/Int/PO-Loc/PO-Int) and legacy 0000/YYYY for sequence.</summary>
    public static bool TryParseDocument(
        string? reference,
        out string type,
        out int sequence,
        out string initials,
        out int year)
    {
        type = string.Empty;
        sequence = 0;
        initials = string.Empty;
        year = 0;

        if (string.IsNullOrWhiteSpace(reference))
            return false;

        var trimmed = reference.Trim();
        var match = ReferenceRegex.Match(trimmed);
        if (match.Success && int.TryParse(match.Groups["sequence"].Value, out sequence))
        {
            type = NormalizeType(match.Groups["type"].Value);
            initials = match.Groups["initials"].Value.ToUpperInvariant();
            if (match.Groups["year"].Success)
                int.TryParse(match.Groups["year"].Value, out year);
            return true;
        }

        // Legacy 0000/YYYY (or 0000/YYYY/...): read sequence (and year) only.
        var segments = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length >= 2
            && int.TryParse(segments[0], out sequence)
            && int.TryParse(segments[1], out year)
            && year is >= 1900 and <= 9999)
        {
            type = "Legacy";
            return true;
        }

        return false;
    }

    /// <summary>
    /// Rewrites the type and year of a reference and keeps its serial and initials, so changing
    /// the offer type or the issue date never changes the number.
    /// </summary>
    public static string WithTypeAndYear(string reference, OfferType type, int year)
        => TryParse(reference, out _, out var sequence, out var initials, out _)
            ? Build(type, sequence, initials, year)
            : reference;

    /// <summary>
    /// Reads the sequence from a new-format reference. Legacy references such as
    /// <c>3089/OCT./YL/AA</c> or <c>0001/2026</c> fall back to their first numeric segment.
    /// </summary>
    public static bool TryGetSequence(string? reference, out int sequence)
    {
        sequence = 0;
        if (TryParseDocument(reference, out _, out sequence, out _, out _))
            return true;

        if (string.IsNullOrWhiteSpace(reference))
            return false;

        var firstSegment = reference.Trim().Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return int.TryParse(firstSegment, out sequence);
    }

    /// <summary>
    /// Resolves the printed initials. The user's stored initials win; a user without
    /// them falls back to the first letters of their full name.
    /// </summary>
    public static string InitialsFrom(string? initials, string? fullName)
    {
        if (!string.IsNullOrWhiteSpace(initials))
        {
            // Keep the reference valid when stored initials contain dots or spaces.
            var cleaned = new string(initials.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            if (cleaned.Length > 0)
            {
                return cleaned;
            }
        }

        var words = (fullName ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var derived = string.Concat(words.Take(2).Select(word => char.ToUpperInvariant(word[0])));

        return derived.Length > 0 ? derived : "NA";
    }

    /// <summary>
    /// Validates a reference against the format and the selected offer type.
    /// Returns <c>null</c> when the reference is empty or valid.
    /// </summary>
    public static string? Validate(string? reference, OfferType? offerType)
    {
        if (offerType == null)
        {
            return "Offer type is required.";
        }

        if (string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        if (!TryParse(reference, out var parsedType, out _, out _, out _))
        {
            return $"Reference must follow the format {ExpectedFormat}.";
        }

        return parsedType == offerType.Value
            ? null
            : $"Reference must start with '{offerType.Value}' to match the offer type.";
    }

    private static string NormalizeType(string raw)
    {
        if (string.Equals(raw, "PO-Loc", StringComparison.OrdinalIgnoreCase)) return "PO-Loc";
        if (string.Equals(raw, "PO-Int", StringComparison.OrdinalIgnoreCase)) return "PO-Int";
        if (string.Equals(raw, "Int", StringComparison.OrdinalIgnoreCase)) return "Int";
        return "Loc";
    }
}
