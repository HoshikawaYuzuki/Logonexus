using System.Text;
using System.Text.RegularExpressions;

namespace Logonexus.Core.Services;

/// <summary>
/// Shared Unicode NFKC normalization, whitespace collapsing, and UTF-16 surrogate safety helpers
/// used across Document span mapping and Knowledge normalization without cross-module coupling.
/// </summary>
public static partial class TextNormalizationHelpers
{
    public static string NormalizeKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        return CollapseWhitespace(value)
            .Normalize(NormalizationForm.FormKC)
            .ToLowerInvariant();
    }

    public static string CollapseWhitespace(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        return MultiWhitespaceRegex().Replace(value.Trim(), " ");
    }

    public static bool ContainsInvalidUtf16Surrogates(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;

        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (char.IsHighSurrogate(ch))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1]))
                {
                    return true;
                }
                i++;
            }
            else if (char.IsLowSurrogate(ch))
            {
                return true;
            }
        }

        return false;
    }

    public static string TruncateSurrogateSafe(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || maxLength <= 0) return string.Empty;
        if (value.Length <= maxLength) return value;
        if (maxLength <= 3) return value[..AdjustForSurrogateBoundary(value, maxLength)];

        var cut = AdjustForSurrogateBoundary(value, maxLength - 3);
        return string.Concat(value.AsSpan(0, cut), "...");
    }

    private static int AdjustForSurrogateBoundary(string value, int candidateLength)
    {
        if (candidateLength <= 0) return 0;
        if (candidateLength >= value.Length) return value.Length;
        return char.IsHighSurrogate(value[candidateLength - 1]) ? candidateLength - 1 : candidateLength;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRegex();
}
