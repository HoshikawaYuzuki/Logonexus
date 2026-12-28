using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Logonexus.Api.Application.Jobs;
using Logonexus.Core.Models;

namespace Logonexus.Api.Services;

internal static class JobBudgetHelpers
{
    public const int DefaultMaxTotalTokens = JobBatchPolicy.MaxJobTotalTokens;
    public const int DefaultMaxRequests = JobBatchPolicy.MaxJobRequests;

    public static async Task<(JsonElement Root, JsonDocument? Doc, IResult? Error)> ReadJsonObjectAsync(
        HttpRequest request,
        bool allowEmptyBody,
        CancellationToken ct)
    {
        if (request.ContentLength == 0)
        {
            if (allowEmptyBody)
            {
                return (default, null, null);
            }
            return (default, null, Results.BadRequest(new { error = "JSON request body is required." }));
        }

        string raw;
        using (var reader = new StreamReader(request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
        {
            raw = await reader.ReadToEndAsync(ct);
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            if (allowEmptyBody)
            {
                return (default, null, null);
            }
            return (default, null, Results.BadRequest(new { error = "JSON request body is required." }));
        }

        try
        {
            var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                doc.Dispose();
                return (default, null, Results.BadRequest(new { error = "Request body must be a JSON object." }));
            }
            return (doc.RootElement, doc, null);
        }
        catch (JsonException)
        {
            return (default, null, Results.BadRequest(new { error = "Invalid JSON payload." }));
        }
    }

    public static bool HasForbiddenClientAiOverride(JsonElement root, out string? forbiddenField)
    {
        string[] forbiddenFields = ["apiKey", "provider", "model", "modelTier", "endpoint", "baseUrl"];
        foreach (var field in forbiddenFields)
        {
            if (TryGetPropertyIgnoreCase(root, field, out var prop) && prop.ValueKind != JsonValueKind.Null)
            {
                if (prop.ValueKind != JsonValueKind.String || !string.IsNullOrWhiteSpace(prop.GetString()))
                {
                    forbiddenField = field;
                    return true;
                }
            }
        }

        forbiddenField = null;
        return false;
    }

    public static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out value))
            return true;

        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    public static bool TryReadOptionalPositiveInt(
        JsonElement obj,
        string propertyName,
        int defaultValue,
        out int parsedValue,
        out string? error)
    {
        parsedValue = defaultValue;
        error = null;

        if (!TryGetPropertyIgnoreCase(obj, propertyName, out var prop))
        {
            return true;
        }

        if (prop.ValueKind == JsonValueKind.Null)
        {
            error = $"{propertyName} cannot be null; omit the field to use the default ({defaultValue}).";
            return false;
        }

        if (prop.ValueKind != JsonValueKind.Number)
        {
            error = $"{propertyName} must be a positive integer between 1 and {int.MaxValue}.";
            return false;
        }

        var rawText = prop.GetRawText();
        if (rawText.Contains('.', StringComparison.Ordinal)
            || rawText.Contains('e', StringComparison.OrdinalIgnoreCase))
        {
            error = $"{propertyName} must be a whole positive integer without decimals.";
            return false;
        }

        if (!prop.TryGetInt32(out var val) || val <= 0)
        {
            error = $"{propertyName} must be a positive integer between 1 and {int.MaxValue}.";
            return false;
        }

        parsedValue = val;
        return true;
    }

    public static bool TryReadRequiredPositiveInt(
        JsonElement obj,
        string propertyName,
        out int parsedValue,
        out string? error)
    {
        parsedValue = 0;
        error = null;

        if (!TryGetPropertyIgnoreCase(obj, propertyName, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            error = $"{propertyName} is required and must be a positive integer between 1 and {int.MaxValue}.";
            return false;
        }

        if (prop.ValueKind != JsonValueKind.Number)
        {
            error = $"{propertyName} must be a positive integer between 1 and {int.MaxValue}.";
            return false;
        }

        var rawText = prop.GetRawText();
        if (rawText.Contains('.', StringComparison.Ordinal)
            || rawText.Contains('e', StringComparison.OrdinalIgnoreCase))
        {
            error = $"{propertyName} must be a whole positive integer without decimals.";
            return false;
        }

        if (!prop.TryGetInt32(out var val) || val <= 0)
        {
            error = $"{propertyName} must be a positive integer between 1 and {int.MaxValue}.";
            return false;
        }

        parsedValue = val;
        return true;
    }

    public static bool TryReadRequiredNonNegativeLong(
        JsonElement obj,
        string propertyName,
        out long parsedValue,
        out string? error)
    {
        parsedValue = 0;
        error = null;

        if (!TryGetPropertyIgnoreCase(obj, propertyName, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            error = $"{propertyName} is required and must be a non-negative integer.";
            return false;
        }

        if (prop.ValueKind != JsonValueKind.Number)
        {
            error = $"{propertyName} must be a non-negative integer.";
            return false;
        }

        var rawText = prop.GetRawText();
        if (rawText.Contains('.', StringComparison.Ordinal)
            || rawText.Contains('e', StringComparison.OrdinalIgnoreCase))
        {
            error = $"{propertyName} must be a whole integer without decimals.";
            return false;
        }

        if (!prop.TryGetInt64(out var val) || val < 0)
        {
            error = $"{propertyName} must be a non-negative integer.";
            return false;
        }

        parsedValue = val;
        return true;
    }

    public static bool TryParseCreateQuotaLimits(
        JsonElement root,
        out int maxTotalTokens,
        out int maxRequests,
        out bool hasCustomMaxTotalTokens,
        out bool hasCustomMaxRequests,
        out string? error)
    {
        maxTotalTokens = DefaultMaxTotalTokens;
        maxRequests = DefaultMaxRequests;
        hasCustomMaxTotalTokens = TryGetPropertyIgnoreCase(root, "maxTotalTokens", out var tokProp)
            && tokProp.ValueKind != JsonValueKind.Null;
        hasCustomMaxRequests = TryGetPropertyIgnoreCase(root, "maxRequests", out var reqProp)
            && reqProp.ValueKind != JsonValueKind.Null;

        if (!TryReadOptionalPositiveInt(root, "maxTotalTokens", DefaultMaxTotalTokens, out maxTotalTokens, out error))
            return false;

        if (!TryReadOptionalPositiveInt(root, "maxRequests", DefaultMaxRequests, out maxRequests, out error))
            return false;

        return true;
    }

    public static bool TryParseUpdateBudgetBody(
        JsonElement root,
        out int maxTotalTokens,
        out int maxRequests,
        out long expectedBudgetRevision,
        out string? error)
    {
        maxTotalTokens = 0;
        maxRequests = 0;
        expectedBudgetRevision = 0;

        if (!TryReadRequiredPositiveInt(root, "maxTotalTokens", out maxTotalTokens, out error))
            return false;

        if (!TryReadRequiredPositiveInt(root, "maxRequests", out maxRequests, out error))
            return false;

        if (!TryReadRequiredNonNegativeLong(root, "expectedBudgetRevision", out expectedBudgetRevision, out error))
            return false;

        return true;
    }

    public static string? TryReadOptionalString(JsonElement obj, string propertyName, out string? error)
    {
        error = null;
        if (!TryGetPropertyIgnoreCase(obj, propertyName, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            error = $"{propertyName} must be a string.";
            return null;
        }

        return prop.GetString();
    }

    public static bool TryReadRequiredGuid(JsonElement obj, string propertyName, out Guid value, out string? error)
    {
        value = Guid.Empty;
        error = null;
        if (!TryGetPropertyIgnoreCase(obj, propertyName, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            error = $"Valid {propertyName} is required.";
            return false;
        }

        if (!Guid.TryParse(prop.GetString(), out value) || value == Guid.Empty)
        {
            error = $"Valid {propertyName} is required.";
            return false;
        }

        return true;
    }

    public static int ComputeRemaining(int limit, int used)
    {
        var diff = (long)limit - used;
        if (diff <= 0) return 0;
        return diff > int.MaxValue ? int.MaxValue : (int)diff;
    }

    public static object ToStatusPayload(
        Guid id,
        Guid? documentCollectionId,
        ProcessingJobType jobType,
        string? actualModel,
        JobStatus status,
        int totalItems,
        int completedItems,
        int promptTokens,
        int completionTokens,
        int totalTokens,
        int requestCount,
        int maxTotalTokens,
        int maxRequests,
        long budgetRevision,
        int transientRetryCount,
        int repairCount,
        long? processingDurationMs,
        string? errorCode,
        string? errorMessage,
        DateTime updatedAt)
    {
        var effMaxTokens = maxTotalTokens > 0 ? maxTotalTokens : DefaultMaxTotalTokens;
        var effMaxRequests = maxRequests > 0 ? maxRequests : DefaultMaxRequests;
        return new
        {
            id,
            documentCollectionId,
            jobType = jobType.ToString(),
            actualModel,
            status = status.ToString(),
            totalItems,
            completedItems,
            promptTokens,
            completionTokens,
            totalTokens,
            requestCount,
            maxTotalTokens = effMaxTokens,
            maxRequests = effMaxRequests,
            remainingTotalTokens = ComputeRemaining(effMaxTokens, totalTokens),
            remainingRequests = ComputeRemaining(effMaxRequests, requestCount),
            budgetRevision,
            transientRetryCount,
            repairCount,
            processingDurationMs,
            errorCode,
            errorMessage,
            updatedAt
        };
    }

    public static string ComputeStrongStatusEtag(
        Guid id,
        ProcessingJobType jobType,
        string? actualModel,
        JobStatus status,
        int totalItems,
        int completedItems,
        int promptTokens,
        int completionTokens,
        int totalTokens,
        int requestCount,
        int maxTotalTokens,
        int maxRequests,
        long budgetRevision,
        int transientRetryCount,
        int repairCount,
        long? processingDurationMs,
        string? errorCode,
        string? errorMessage,
        DateTime updatedAt)
    {
        var canonical = string.Join("|",
            id.ToString("N"),
            jobType.ToString(),
            actualModel ?? string.Empty,
            status.ToString(),
            totalItems,
            completedItems,
            promptTokens,
            completionTokens,
            totalTokens,
            requestCount,
            maxTotalTokens,
            maxRequests,
            budgetRevision,
            transientRetryCount,
            repairCount,
            processingDurationMs?.ToString() ?? "null",
            errorCode ?? string.Empty,
            errorMessage ?? string.Empty,
            updatedAt.ToUniversalTime().Ticks);

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return $"\"{Convert.ToHexStringLower(hashBytes)[..32]}\"";
    }

    public static bool MatchesIfNoneMatch(IHeaderDictionary requestHeaders, string currentEtag)
    {
        if (!requestHeaders.TryGetValue("If-None-Match", out var rawValues))
            return false;

        foreach (var raw in rawValues)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var part in parts)
            {
                if (part == "*") return true;
                var normalizedPart = part.StartsWith("W/", StringComparison.OrdinalIgnoreCase)
                    ? part[2..].Trim()
                    : part.Trim();
                if (string.Equals(normalizedPart, currentEtag, StringComparison.Ordinal))
                    return true;
            }
        }

        return false;
    }
}
