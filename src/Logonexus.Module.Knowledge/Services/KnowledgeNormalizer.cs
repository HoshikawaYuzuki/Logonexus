using System.Text.RegularExpressions;
using Logonexus.Core.Models;
using Logonexus.Core.Services;

namespace Logonexus.Module.Knowledge.Services;

/// <summary>
/// Canonicalizes knowledge entity names, aliases, quotes, enums, and prompt-injected text with strict Unicode bounds.
/// </summary>
public static partial class KnowledgeNormalizer
{
    public const int MaxTermLength = 256;
    public const int MaxAliasLength = 128;
    public const int MaxAliasCount = 20;
    public const int MaxSummaryLength = 1000;
    public const int MaxEvidenceQuoteLength = 500;

    public static string NormalizeKey(string? value)
        => TextNormalizationHelpers.NormalizeKey(value);

    public static bool ContainsInvalidUtf16Surrogates(string? value)
        => TextNormalizationHelpers.ContainsInvalidUtf16Surrogates(value);

    public static bool TryValidateTerm(
        string? raw,
        string fieldName,
        out string displayTerm,
        out string normalizedKey,
        out string? error,
        int maxLength = MaxTermLength)
    {
        displayTerm = string.Empty;
        normalizedKey = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = $"{fieldName} is required.";
            return false;
        }

        if (ContainsInvalidUtf16Surrogates(raw))
        {
            error = $"{fieldName} contains unpaired Unicode surrogates.";
            return false;
        }

        var collapsed = TextNormalizationHelpers.CollapseWhitespace(raw);
        var norm = collapsed.Normalize(System.Text.NormalizationForm.FormKC).ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(norm))
        {
            error = $"{fieldName} cannot be empty after normalization.";
            return false;
        }

        if (collapsed.Length > maxLength || norm.Length > maxLength)
        {
            error = $"{fieldName} exceeds maximum allowed length of {maxLength} characters after Unicode normalization (normalized length: {norm.Length}).";
            return false;
        }

        displayTerm = collapsed;
        normalizedKey = norm;
        return true;
    }

    public static bool TryValidateOptionalText(
        string? raw,
        string fieldName,
        int maxLength,
        out string? normalizedText,
        out string? error)
    {
        normalizedText = null;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        if (ContainsInvalidUtf16Surrogates(raw))
        {
            error = $"{fieldName} contains unpaired Unicode surrogates.";
            return false;
        }

        var collapsed = TextNormalizationHelpers.CollapseWhitespace(raw);
        if (collapsed.Length > maxLength)
        {
            error = $"{fieldName} must not exceed {maxLength} characters.";
            return false;
        }

        normalizedText = collapsed;
        return true;
    }

    public static bool TryValidateAliases(
        string canonicalName,
        IEnumerable<string>? aliases,
        out List<string> normalizedAliases,
        out string? error)
    {
        normalizedAliases = new List<string>();
        error = null;
        if (aliases == null) return true;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var canonicalKey = NormalizeKey(canonicalName);
        if (!string.IsNullOrEmpty(canonicalKey))
        {
            seen.Add(canonicalKey);
        }

        foreach (var raw in aliases)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;

            if (!TryValidateTerm(raw, "Alias", out var cleanAlias, out var key, out var aliasError, MaxAliasLength))
            {
                error = aliasError;
                return false;
            }

            if (!seen.Add(key)) continue;

            normalizedAliases.Add(cleanAlias);
            if (normalizedAliases.Count > MaxAliasCount)
            {
                error = $"Aliases list cannot exceed {MaxAliasCount} distinct entries.";
                return false;
            }
        }

        return true;
    }

    public static bool MatchesNormalizedQuote(string chunkContent, string quote)
    {
        var normChunk = NormalizeKey(chunkContent);
        var normQuote = NormalizeKey(quote);
        if (string.IsNullOrEmpty(normChunk) || string.IsNullOrEmpty(normQuote))
        {
            return false;
        }
        return normChunk.Contains(normQuote, StringComparison.Ordinal);
    }

    public static bool MatchesNormalizedTerm(string normalizedChunkContent, string normalizedTerm)
    {
        if (string.IsNullOrEmpty(normalizedChunkContent) || string.IsNullOrEmpty(normalizedTerm))
        {
            return false;
        }
        return normalizedChunkContent.Contains(normalizedTerm, StringComparison.Ordinal);
    }

    public static bool TryParseCategory(string? raw, out KnowledgeEntityCategory category) =>
        TryParseNonNumericEnum(raw, KnowledgeEntityCategory.Other, out category);

    public static bool TryParseFactStatus(string? raw, out FactStatus status) =>
        TryParseNonNumericEnum(raw, FactStatus.Provisional, out status);

    public static bool TryParseFactType(string? raw, out KnowledgeFactType factType) =>
        TryParseNonNumericEnum(raw, KnowledgeFactType.Other, out factType);

    private static bool TryParseNonNumericEnum<TEnum>(string? raw, TEnum defaultValue, out TEnum parsed)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            parsed = defaultValue;
            return true;
        }

        var trimmed = raw.Trim();
        if (int.TryParse(trimmed, out _))
        {
            parsed = default;
            return false;
        }

        return Enum.TryParse(trimmed, ignoreCase: true, out parsed)
            && Enum.IsDefined(parsed);
    }

    /// <summary>
    /// Strips prompt delimiters ([CHUNK:, [SEG:, ---) and line breaks before injecting knowledge entries into prompts.
    /// </summary>
    public static string SanitizeForPrompt(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var flattened = TextNormalizationHelpers.CollapseWhitespace(value);
        flattened = ChunkMarkerRegex().Replace(flattened, "[CHUNK_");
        flattened = SegmentMarkerRegex().Replace(flattened, "[SEG_");
        return flattened;
    }

    public static string TruncateSurrogateSafe(string? value, int maxLength)
        => TextNormalizationHelpers.TruncateSurrogateSafe(value, maxLength);

    public static string BuildConflictDetails(
        string incomingLabel,
        string incomingValue,
        string existingValue,
        int? chunkOrder)
    {
        const int maxPerValueChars = 350;
        var cleanIncoming = TruncateSurrogateSafe(TextNormalizationHelpers.CollapseWhitespace(incomingValue), maxPerValueChars);
        var cleanExisting = TruncateSurrogateSafe(TextNormalizationHelpers.CollapseWhitespace(existingValue), maxPerValueChars);
        var chunkSuffix = chunkOrder.HasValue ? $" (chunk #{chunkOrder.Value})" : string.Empty;
        var formatted = $"AI extraction {incomingLabel} '{cleanIncoming}'{chunkSuffix} conflicted with '{cleanExisting}'.";
        return TruncateSurrogateSafe(formatted, MaxSummaryLength);
    }

    [GeneratedRegex(@"\[CHUNK:", RegexOptions.IgnoreCase)]
    private static partial Regex ChunkMarkerRegex();

    [GeneratedRegex(@"\[SEG:", RegexOptions.IgnoreCase)]
    private static partial Regex SegmentMarkerRegex();
}
