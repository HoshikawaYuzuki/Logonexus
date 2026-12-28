namespace Logonexus.Core.Services;

/// <summary>
/// Centralized provider default models, fixed SSRF-safe upstream endpoints, and payload compatibility helpers.
/// </summary>
public static class AiProviderDefaults
{
    public const string DefaultGeminiModel = "gemini-3.5-flash-lite";
    public const string DefaultOpenAiModel = "gpt-4o-mini";
    public const string DefaultDeepSeekModel = "deepseek-flash";
    public const string DefaultMockModel = "mock-v1";

    public const string DefaultGeminiEmbeddingModel = "gemini-embedding-001";
    public const string DefaultOpenAiEmbeddingModel = "text-embedding-3-small";
    public const string DefaultMockEmbeddingModel = "mock-embedding-v1";

    public const string FixedGeminiEndpointBase = "https://generativelanguage.googleapis.com/v1beta/models";
    public const string FixedOpenAiEndpoint = "https://api.openai.com/v1/chat/completions";
    public const string FixedDeepSeekEndpoint = "https://api.deepseek.com/chat/completions";
    public const string FixedOpenAiEmbeddingsEndpoint = "https://api.openai.com/v1/embeddings";

    public static string GetDefaultModel(string? provider)
    {
        return provider?.Trim().ToLowerInvariant() switch
        {
            "gemini" => DefaultGeminiModel,
            "openai" => DefaultOpenAiModel,
            "deepseek" => DefaultDeepSeekModel,
            _ => DefaultMockModel
        };
    }

    public static string GetDefaultEmbeddingModel(string? provider)
    {
        return provider?.Trim().ToLowerInvariant() switch
        {
            "gemini" => DefaultGeminiEmbeddingModel,
            "openai" => DefaultOpenAiEmbeddingModel,
            _ => DefaultMockEmbeddingModel
        };
    }

    public static string? GetFixedEndpoint(string? provider)
    {
        return provider?.Trim().ToLowerInvariant() switch
        {
            "gemini" => FixedGeminiEndpointBase,
            "openai" => FixedOpenAiEndpoint,
            "deepseek" => FixedDeepSeekEndpoint,
            _ => null
        };
    }

    public static bool IsGemini3FlashFamily(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return false;
        var norm = model.Trim();
        return norm.StartsWith("gemini-3", StringComparison.OrdinalIgnoreCase)
            && norm.Contains("flash", StringComparison.OrdinalIgnoreCase);
    }

    public static bool SupportsGeminiCustomSampling(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return false;
        // Gemini 3.5+ ignores custom temperature/top-K/top-P per official API docs
        return !model.Trim().StartsWith("gemini-3.5", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsOpenAiReasoningModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return false;
        var norm = model.Trim().ToLowerInvariant();
        return norm.StartsWith("o1", StringComparison.Ordinal)
            || norm.StartsWith("o3", StringComparison.Ordinal)
            || norm.StartsWith("o4", StringComparison.Ordinal)
            || norm.StartsWith("gpt-5", StringComparison.Ordinal);
    }
}
