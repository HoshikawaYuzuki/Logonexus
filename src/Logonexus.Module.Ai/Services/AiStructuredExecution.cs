using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Core.Services;

namespace Logonexus.Module.Ai.Services;

public sealed class AiStructuredGenerationException : Exception
{
    public string ErrorCode { get; }
    public int PromptTokens { get; }
    public int CompletionTokens { get; }
    public int TotalTokens { get; }
    public string ModelUsed { get; }
    public int RequestCount { get; }
    public int TransientRetryCount { get; }
    public int RepairCount { get; }

    public AiStructuredGenerationException(
        string message,
        string errorCode,
        int promptTokens,
        int completionTokens,
        int totalTokens,
        string modelUsed,
        Exception? innerException = null,
        int requestCount = 1,
        int transientRetryCount = 0,
        int repairCount = 0)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        PromptTokens = promptTokens;
        CompletionTokens = completionTokens;
        TotalTokens = totalTokens;
        ModelUsed = modelUsed;
        RequestCount = requestCount;
        TransientRetryCount = transientRetryCount;
        RepairCount = repairCount;
    }
}

public sealed record AiStructuredResult<T>(
    T Data,
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    string ModelUsed,
    int RequestCount,
    int TransientRetryCount,
    int RepairCount);

/// <summary>
/// Shared prompt hygiene, bounded Layer-1 transient retry, <=2-turn Layer-2 JSON structural repair,
/// and strict JSON parsing primitives for AI assistant services.
/// </summary>
internal static partial class AiStructuredExecution
{
    public static async Task<AiStructuredResult<T>> ExecuteAsync<T>(
        IAiProvider provider,
        string model,
        string baseSystemPrompt,
        string baseUserPrompt,
        string repairSchemaHint,
        int maxTokens,
        double temperature,
        Func<string, T> parseAndValidate,
        Func<TimeSpan, CancellationToken, Task>? delayOverride = null,
        Func<int, TimeSpan>? jitterProvider = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        var delayAsync = delayOverride ?? ((d, token) => Task.Delay(d, token));
        var clampedMaxTokens = Math.Clamp(maxTokens, 256, 4096);
        var clampedTemperature = Math.Clamp(temperature, 0.0, 1.0);

        var cumulativePromptTokens = 0;
        var cumulativeCompletionTokens = 0;
        var cumulativeTotalTokens = 0;
        var requestCount = 0;
        var transientRetryCount = 0;
        var repairCount = 0;
        var lastModelUsed = model;
        string? lastStructuralError = null;
        Exception? lastStructuralException = null;

        for (var repairTurn = 0; repairTurn <= AiRetryPolicy.MaxRepairAttempts; repairTurn++)
        {
            var systemPrompt = repairTurn == 0
                ? baseSystemPrompt
                : $"{baseSystemPrompt}\n\nREPAIR ATTEMPT #{repairTurn}: Previous output failed validation ({lastStructuralError}). {repairSchemaHint}";
            var userPrompt = repairTurn == 0
                ? baseUserPrompt
                : $"[REPAIR INSTRUCTIONS #{repairTurn}: Fix validation error: {lastStructuralError}]\n\n{baseUserPrompt}";

            if (repairTurn > 0)
            {
                repairCount++;
            }

            var request = new AiRequest(
                Model: model,
                SystemPrompt: systemPrompt,
                UserPrompt: userPrompt,
                MaxTokens: clampedMaxTokens,
                Temperature: clampedTemperature);

            AiResponse response;
            var transientAttempt = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                requestCount++;
                if (transientAttempt > 0)
                {
                    transientRetryCount++;
                }

                try
                {
                    response = await provider.CompleteAsync(request, ct);
                    break;
                }
                catch (AiProviderError ex) when (ex.ErrorCode == AiErrorCode.InvalidApiKey)
                {
                    throw;
                }
                catch (AiProviderError ex)
                {
                    cumulativePromptTokens += ex.PromptTokens;
                    cumulativeCompletionTokens += ex.CompletionTokens;
                    cumulativeTotalTokens += ex.TotalTokens;
                    if (!string.IsNullOrWhiteSpace(ex.ModelUsed))
                    {
                        lastModelUsed = ex.ModelUsed;
                    }

                    var decision = AiRetryPolicy.EvaluateTransientRetry(
                        ex.ErrorCode,
                        ex.RetryAfter,
                        transientAttempt,
                        TimeSpan.FromMinutes(2),
                        jitterProvider);

                    if (!decision.ShouldRetry)
                    {
                        var mappedCode = ex.ErrorCode == AiErrorCode.RateLimited
                            ? "RateLimited"
                            : ex.ErrorCode.ToString();
                        throw new AiStructuredGenerationException(
                            "Upstream AI provider call failed.",
                            mappedCode,
                            cumulativePromptTokens,
                            cumulativeCompletionTokens,
                            cumulativeTotalTokens,
                            lastModelUsed,
                            ex,
                            requestCount,
                            transientRetryCount,
                            repairCount);
                    }

                    await delayAsync(decision.Delay, ct);
                    transientAttempt++;
                }
            }

            cumulativePromptTokens += response.PromptTokens;
            cumulativeCompletionTokens += response.CompletionTokens;
            cumulativeTotalTokens += response.TotalTokens;
            if (!string.IsNullOrWhiteSpace(response.ModelUsed))
            {
                lastModelUsed = response.ModelUsed;
            }

            if (response.FinishReason == FinishReason.ContentFiltered)
            {
                throw new AiStructuredGenerationException(
                    "AI assistant response was blocked by safety policy.",
                    "ContentFiltered",
                    cumulativePromptTokens,
                    cumulativeCompletionTokens,
                    cumulativeTotalTokens,
                    lastModelUsed,
                    requestCount: requestCount,
                    transientRetryCount: transientRetryCount,
                    repairCount: repairCount);
            }

            if (response.FinishReason == FinishReason.MaxTokens)
            {
                lastStructuralError = "Output was truncated because MaxTokens limit was reached.";
                lastStructuralException = null;
                continue;
            }

            if (response.FinishReason != FinishReason.Stop)
            {
                lastStructuralError = $"AI response ended unexpectedly with FinishReason '{response.FinishReason}'.";
                lastStructuralException = null;
                continue;
            }

            try
            {
                var parsed = parseAndValidate(response.Content);
                return new AiStructuredResult<T>(
                    parsed,
                    cumulativePromptTokens,
                    cumulativeCompletionTokens,
                    cumulativeTotalTokens,
                    lastModelUsed,
                    requestCount,
                    transientRetryCount,
                    repairCount);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                lastStructuralError = $"Invalid JSON or schema validation error: {ex.Message}";
                lastStructuralException = ex;
            }
        }

        throw new AiStructuredGenerationException(
            lastStructuralError ?? "AI assistant failed to produce valid JSON after bounded repair attempts.",
            "AiInvalidStructuredOutput",
            cumulativePromptTokens,
            cumulativeCompletionTokens,
            cumulativeTotalTokens,
            lastModelUsed,
            lastStructuralException,
            requestCount,
            transientRetryCount,
            repairCount);
    }

    public static string SanitizePromptField(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var collapsed = TextNormalizationHelpers.CollapseWhitespace(raw).Normalize(NormalizationForm.FormKC);
        var filtered = StripPromptDelimitersRegex().Replace(collapsed, " ");
        filtered = RemoveControlChars(filtered);
        return TextNormalizationHelpers.TruncateSurrogateSafe(filtered, maxLength);
    }

    public static string SanitizeMultilinePromptContent(string? raw, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        normalized = StripTripleDashRegex().Replace(normalized, "===");
        normalized = RemoveControlChars(normalized, allowNewlineAndTab: true);
        return TextNormalizationHelpers.TruncateSurrogateSafe(normalized, maxLength);
    }

    public static string ValidateAndNormalizeText(string? raw, string fieldName, int maxLength, bool allowNewlines = false)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException($"{fieldName} cannot be blank.");
        }

        if (TextNormalizationHelpers.ContainsInvalidUtf16Surrogates(raw))
        {
            throw new InvalidOperationException($"{fieldName} contains unpaired UTF-16 surrogates.");
        }

        var cleaned = allowNewlines
            ? raw.Replace("\r\n", "\n", StringComparison.Ordinal).Trim().Normalize(NormalizationForm.FormKC)
            : TextNormalizationHelpers.CollapseWhitespace(raw).Normalize(NormalizationForm.FormKC);

        cleaned = RemoveControlChars(cleaned, allowNewlineAndTab: allowNewlines);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            throw new InvalidOperationException($"{fieldName} cannot be blank after normalization.");
        }

        return TextNormalizationHelpers.TruncateSurrogateSafe(cleaned, maxLength);
    }

    public static string ExtractJsonObjectPayload(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException("AI response was empty.");
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = trimmed.IndexOf('\n');
            var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewline >= 0 && lastFence > firstNewline)
            {
                trimmed = trimmed[(firstNewline + 1)..lastFence].Trim();
            }
            else
            {
                throw new InvalidOperationException("Unterminated markdown JSON fence.");
            }
        }

        if (!trimmed.StartsWith('{') || !trimmed.EndsWith('}'))
        {
            throw new InvalidOperationException("AI response must be a valid JSON object.");
        }

        return trimmed;
    }

    public static string ReadRequiredString(JsonElement obj, string propName, string section)
    {
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException($"{section}.{propName} is required and must be a string.");
        }

        var val = prop.GetString();
        if (string.IsNullOrWhiteSpace(val))
        {
            throw new InvalidOperationException($"{section}.{propName} cannot be blank.");
        }

        return val;
    }

    public static string? ReadOptionalString(JsonElement obj, string propName, string section)
    {
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException($"{section}.{propName} must be a string or null.");
        }

        return prop.GetString();
    }

    public static int? ReadOptionalBoundedInt(JsonElement obj, string propName, string section, int min, int max)
    {
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var val))
        {
            throw new InvalidOperationException($"{section}.{propName} must be an integer or null.");
        }

        if (val < min || val > max)
        {
            throw new InvalidOperationException($"{section}.{propName} must be between {min} and {max}.");
        }

        return val;
    }

    private static string RemoveControlChars(string value, bool allowNewlineAndTab = false)
    {
        var changed = false;
        foreach (var ch in value)
        {
            if (ch == '\0' || (char.IsControl(ch) && (!allowNewlineAndTab || ch is not ('\n' or '\t'))))
            {
                changed = true;
                break;
            }
        }

        if (!changed) return value;

        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch == '\0') continue;
            if (char.IsControl(ch) && (!allowNewlineAndTab || ch is not ('\n' or '\t'))) continue;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"(\[/?[A-Z_]+:|---)", RegexOptions.IgnoreCase)]
    private static partial Regex StripPromptDelimitersRegex();

    [GeneratedRegex(@"^---+", RegexOptions.Multiline)]
    private static partial Regex StripTripleDashRegex();
}
