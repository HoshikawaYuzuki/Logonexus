using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Logonexus.Module.Ai.Providers;

public sealed class AiProviderFactory : IAiProviderFactory
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ISystemAiCredentialProvider _credentialProvider;
    private readonly IServiceProvider _serviceProvider;

    public AiProviderFactory(
        IHttpClientFactory httpClientFactory,
        ISystemAiCredentialProvider credentialProvider,
        IServiceProvider serviceProvider)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _credentialProvider = credentialProvider ?? throw new ArgumentNullException(nameof(credentialProvider));
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    }

    public IAiProvider CreateProvider(string providerName, string apiKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);

        var norm = providerName.Trim().ToLowerInvariant();
        return norm switch
        {
            "mock" => _serviceProvider.GetService<OfflineAiProvider>() ?? new OfflineAiProvider(),
            "gemini" => new GeminiProvider(_httpClientFactory.CreateClient("Gemini"), apiKey),
            "openai" => new OpenAiProvider(_httpClientFactory.CreateClient("OpenAI"), apiKey),
            "deepseek" => new DeepSeekProvider(_httpClientFactory.CreateClient("DeepSeek"), apiKey),
            _ => throw new ArgumentException($"Unsupported AI provider: '{providerName}'. Supported providers are: 'Gemini', 'OpenAI', 'DeepSeek', 'Mock'.", nameof(providerName))
        };
    }

    public IAiProvider GetActiveProvider()
    {
        var resolution = _credentialProvider.ResolveActiveCredential();
        if (!resolution.Succeeded)
        {
            var code = resolution.ErrorCode switch
            {
                "AiServiceDisabled" => AiErrorCode.InvalidApiKey,
                "AiProviderUnavailable" => AiErrorCode.InvalidApiKey,
                _ => AiErrorCode.Unknown
            };
            throw new AiProviderError(code, resolution.ErrorMessage ?? "AI provider is unavailable.");
        }

        if (string.Equals(resolution.Provider, "Mock", StringComparison.OrdinalIgnoreCase))
        {
            return _serviceProvider.GetService<OfflineAiProvider>() ?? new OfflineAiProvider();
        }

        return CreateProvider(resolution.Provider, resolution.ApiKey!);
    }
}
