namespace Logonexus.Core.Interfaces;

public sealed record SystemAiServicePublicStatus(
    bool AiServiceEnabled,
    bool ProviderConfigured);

public sealed record SystemAiCredentialResolution(
    bool Succeeded,
    string Provider,
    string Model,
    string? ApiKey,
    string? Endpoint,
    string? ErrorCode = null,
    string? ErrorMessage = null);

/// <summary>
/// Resolves operator-managed AI credentials and the single server-configured default provider/model (ADR-004).
/// Never accepts API keys, providers, models, or upstream endpoints from client input.
/// </summary>
public interface ISystemAiCredentialProvider
{
    bool IsAiServiceEnabled { get; }
    string ActiveProvider { get; }
    string DefaultModel { get; }
    bool HasCredentialForActiveProvider { get; }

    SystemAiServicePublicStatus GetPublicStatus();
    SystemAiCredentialResolution ResolveActiveCredential();
}
