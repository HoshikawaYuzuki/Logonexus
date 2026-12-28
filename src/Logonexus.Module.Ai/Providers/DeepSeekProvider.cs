using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;

namespace Logonexus.Module.Ai.Providers;

/// <summary>
/// DeepSeek text chat adapter using the fixed official endpoint and non-thinking mode.
/// Reuses OpenAI-compatible response parsing, usage accounting and safe error mapping.
/// </summary>
public sealed class DeepSeekProvider : IAiProvider
{
    private readonly OpenAiProvider _adapter;

    public DeepSeekProvider(HttpClient httpClient, string apiKey)
    {
        _adapter = new OpenAiProvider(httpClient, apiKey, useDeepSeek: true);
    }

    public Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct = default) =>
        _adapter.CompleteAsync(request, ct);
}
