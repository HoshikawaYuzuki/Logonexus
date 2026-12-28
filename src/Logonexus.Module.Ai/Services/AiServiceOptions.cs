namespace Logonexus.Module.Ai.Services;

public sealed class AiServiceOptions
{
    public const string SectionName = "AiService";

    public bool Enabled { get; set; } = true;
    public string Provider { get; set; } = string.Empty;
    public string DefaultModel { get; set; } = string.Empty;
    public string DefaultEmbeddingModel { get; set; } = string.Empty;
    public int DailyRequestsLimit { get; set; } = 200;
    public int DailyTokensLimit { get; set; } = 200_000;
    public int WorkspaceDailyRequestsLimit { get; set; } = 500;
    public int WorkspaceDailyTokensLimit { get; set; } = 500_000;
    public int MaxActiveJobsPerUser { get; set; } = 2;
    public int MaxOutputTokensCap { get; set; } = 4096;
    public double DefaultTemperature { get; set; } = 0.2;
}

public sealed class AiCredentialsOptions
{
    public const string SectionName = "AiCredentials";

    public string? GeminiApiKey { get; set; }
    public string? OpenAiApiKey { get; set; }
    public string? DeepSeekApiKey { get; set; }
    public string? GeminiApiKeyFile { get; set; }
    public string? OpenAiApiKeyFile { get; set; }
    public string? DeepSeekApiKeyFile { get; set; }
}
