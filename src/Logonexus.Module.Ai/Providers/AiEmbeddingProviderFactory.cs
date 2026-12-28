using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Core.Services;
using Logonexus.Module.Ai.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Logonexus.Module.Ai.Providers;

public sealed class AiEmbeddingProviderFactory(
    IHttpClientFactory httpClientFactory,
    ISystemAiCredentialProvider credentialProvider,
    IOptionsMonitor<AiServiceOptions> serviceOptions,
    IServiceProvider serviceProvider) : IEmbeddingProviderFactory
{
    public string ResolveActiveEmbeddingModel(string provider)
    {
        var configured = serviceOptions.CurrentValue.DefaultEmbeddingModel?.Trim();
        return !string.IsNullOrWhiteSpace(configured)
            ? configured
            : AiProviderDefaults.GetDefaultEmbeddingModel(provider);
    }

    public IEmbeddingProvider GetActiveEmbeddingProvider()
    {
        var resolution = credentialProvider.ResolveActiveCredential();
        if (!resolution.Succeeded)
        {
            throw new AiProviderError(
                AiErrorCode.InvalidApiKey,
                resolution.ErrorMessage ?? "AI embedding provider is unavailable.");
        }

        var norm = resolution.Provider.Trim().ToLowerInvariant();
        return norm switch
        {
            "mock" => serviceProvider.GetService<OfflineEmbeddingProvider>() ?? new OfflineEmbeddingProvider(),
            "gemini" => new GeminiEmbeddingProvider(httpClientFactory.CreateClient("Gemini"), resolution.ApiKey!),
            "openai" => new OpenAiEmbeddingProvider(httpClientFactory.CreateClient("OpenAI"), resolution.ApiKey!),
            _ => throw new AiProviderError(
                AiErrorCode.Unknown,
                $"Unsupported AI embedding provider: '{resolution.Provider}'.")
        };
    }
}
