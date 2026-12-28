using System.Text.RegularExpressions;

namespace Logonexus.Core.Services;

/// <summary>
/// Redacts API key tokens and authorization header values from diagnostic messages before logging or serialization (ADR-004).
/// </summary>
public static partial class AiSecretRedactor
{
    public static string Redact(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var result = GoogleApiKeyRegex().Replace(input, "[REDACTED]");
        result = OpenAiKeyRegex().Replace(result, "[REDACTED]");
        result = BearerHeaderRegex().Replace(result, "Bearer [REDACTED]");
        result = GoogHeaderRegex().Replace(result, "x-goog-api-key: [REDACTED]");
        return result;
    }

    [GeneratedRegex(@"AIza[0-9A-Za-z\-_]{10,}", RegexOptions.CultureInvariant)]
    private static partial Regex GoogleApiKeyRegex();

    [GeneratedRegex(@"\bsk-(?:proj-)?[0-9A-Za-z\-_]{10,}", RegexOptions.CultureInvariant)]
    private static partial Regex OpenAiKeyRegex();

    [GeneratedRegex(@"Bearer\s+[0-9A-Za-z\-_\.]{8,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerHeaderRegex();

    [GeneratedRegex(@"x-goog-api-key\s*[:=]\s*[^\s,;]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GoogHeaderRegex();
}
