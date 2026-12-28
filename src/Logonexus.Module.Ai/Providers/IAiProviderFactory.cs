using Logonexus.Core.Interfaces;

namespace Logonexus.Module.Ai.Providers;

public interface IAiProviderFactory
{
    /// <summary>Creates an IAiProvider instance directly with a provider name and server-resolved API key.</summary>
    IAiProvider CreateProvider(string providerName, string apiKey);

    /// <summary>Resolves the single operator-configured AI provider via ISystemAiCredentialProvider (ADR-004).</summary>
    IAiProvider GetActiveProvider();
}
