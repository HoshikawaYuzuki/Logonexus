using Logonexus.Core.Interfaces;
using Logonexus.Core.Services;
using Microsoft.Extensions.Options;

namespace Logonexus.Module.Ai.Services;

/// <summary>
/// Server-only AI credential and single-model resolver (ADR-004).
/// Reads operator configuration strictly from server options (Env / Docker Secrets / appsettings.Local.json),
/// locks upstream endpoints to fixed official hosts (SSRF-safe), and never exposes secrets in errors or DTOs.
/// </summary>
public sealed class SystemAiCredentialProvider : ISystemAiCredentialProvider
{
    private readonly IOptionsMonitor<AiServiceOptions> _serviceOptions;
    private readonly IOptionsMonitor<AiCredentialsOptions> _credentialOptions;

    public SystemAiCredentialProvider(
        IOptionsMonitor<AiServiceOptions> serviceOptions,
        IOptionsMonitor<AiCredentialsOptions> credentialOptions)
    {
        _serviceOptions = serviceOptions ?? throw new ArgumentNullException(nameof(serviceOptions));
        _credentialOptions = credentialOptions ?? throw new ArgumentNullException(nameof(credentialOptions));
    }

    public bool IsAiServiceEnabled => _serviceOptions.CurrentValue.Enabled;

    public string ActiveProvider => NormalizeProvider(_serviceOptions.CurrentValue.Provider);

    public string DefaultModel
    {
        get
        {
            var configuredModel = _serviceOptions.CurrentValue.DefaultModel?.Trim();
            return !string.IsNullOrWhiteSpace(configuredModel)
                ? configuredModel
                : AiProviderDefaults.GetDefaultModel(ActiveProvider);
        }
    }

    public bool HasCredentialForActiveProvider => ResolveActiveCredential().Succeeded;

    public SystemAiServicePublicStatus GetPublicStatus()
    {
        var resolution = ResolveActiveCredential();
        return new SystemAiServicePublicStatus(
            AiServiceEnabled: IsAiServiceEnabled,
            ProviderConfigured: resolution.Succeeded);
    }

    public SystemAiCredentialResolution ResolveActiveCredential()
    {
        var serviceOpts = _serviceOptions.CurrentValue;
        var provider = NormalizeProvider(serviceOpts.Provider);
        var model = !string.IsNullOrWhiteSpace(serviceOpts.DefaultModel)
            ? serviceOpts.DefaultModel.Trim()
            : AiProviderDefaults.GetDefaultModel(provider);

        if (!serviceOpts.Enabled)
        {
            return new SystemAiCredentialResolution(
                Succeeded: false,
                Provider: provider,
                Model: model,
                ApiKey: null,
                Endpoint: null,
                ErrorCode: "AiServiceDisabled",
                ErrorMessage: "AI service is currently disabled by the system administrator.");
        }

        if (string.Equals(provider, "Mock", StringComparison.Ordinal))
        {
            return new SystemAiCredentialResolution(
                Succeeded: true,
                Provider: "Mock",
                Model: model,
                ApiKey: null,
                Endpoint: null);
        }

        if (string.Equals(provider, "Gemini", StringComparison.Ordinal))
        {
            var key = ReadSecret(_credentialOptions.CurrentValue.GeminiApiKey, _credentialOptions.CurrentValue.GeminiApiKeyFile);
            if (string.IsNullOrWhiteSpace(key))
            {
                return Unavailable(provider, model);
            }

            return new SystemAiCredentialResolution(
                Succeeded: true,
                Provider: "Gemini",
                Model: model,
                ApiKey: key,
                Endpoint: AiProviderDefaults.FixedGeminiEndpointBase);
        }

        if (string.Equals(provider, "OpenAI", StringComparison.Ordinal))
        {
            var key = ReadSecret(_credentialOptions.CurrentValue.OpenAiApiKey, _credentialOptions.CurrentValue.OpenAiApiKeyFile);
            if (string.IsNullOrWhiteSpace(key))
            {
                return Unavailable(provider, model);
            }

            return new SystemAiCredentialResolution(
                Succeeded: true,
                Provider: "OpenAI",
                Model: model,
                ApiKey: key,
                Endpoint: AiProviderDefaults.FixedOpenAiEndpoint);
        }

        if (string.Equals(provider, "DeepSeek", StringComparison.Ordinal))
        {
            var key = ReadSecret(_credentialOptions.CurrentValue.DeepSeekApiKey, _credentialOptions.CurrentValue.DeepSeekApiKeyFile);
            return string.IsNullOrWhiteSpace(key)
                ? Unavailable(provider, model)
                : new SystemAiCredentialResolution(true, "DeepSeek", model, key, AiProviderDefaults.FixedDeepSeekEndpoint);
        }

        return Unavailable(provider, model);
    }

    private static SystemAiCredentialResolution Unavailable(string provider, string model) =>
        new(
            Succeeded: false,
            Provider: provider,
            Model: model,
            ApiKey: null,
            Endpoint: null,
            ErrorCode: "AiProviderUnavailable",
            ErrorMessage: "AI service is not configured on the server. Please contact the system administrator.");

    private static string NormalizeProvider(string? rawProvider)
    {
        if (string.IsNullOrWhiteSpace(rawProvider))
        {
            return "Gemini";
        }

        return rawProvider.Trim().ToLowerInvariant() switch
        {
            "gemini" => "Gemini",
            "openai" => "OpenAI",
            "deepseek" => "DeepSeek",
            "mock" => "Mock",
            _ => "Unsupported"
        };
    }

    private static string? ReadSecret(string? inlineValue, string? secretFilePath)
    {
        if (!string.IsNullOrWhiteSpace(inlineValue))
        {
            return inlineValue.Trim();
        }

        if (!string.IsNullOrWhiteSpace(secretFilePath) && File.Exists(secretFilePath))
        {
            var content = File.ReadAllText(secretFilePath).Trim();
            if (!string.IsNullOrWhiteSpace(content))
            {
                return content;
            }
        }

        return null;
    }
}
