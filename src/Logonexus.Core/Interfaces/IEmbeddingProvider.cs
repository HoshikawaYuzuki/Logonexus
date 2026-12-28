namespace Logonexus.Core.Interfaces;

public sealed record EmbeddingRequest(string Model, IReadOnlyList<string> Inputs);

public sealed record EmbeddingResponse(
    IReadOnlyList<float[]> Embeddings,
    int TotalTokens,
    string ModelUsed);

/// <summary>
/// Embedding provider abstraction prepared for LOGONEXUS-05 semantic search and RAG.
/// </summary>
public interface IEmbeddingProvider
{
    Task<EmbeddingResponse> EmbedAsync(EmbeddingRequest request, CancellationToken ct = default);
}

public interface IEmbeddingProviderFactory
{
    IEmbeddingProvider GetActiveEmbeddingProvider();
    string ResolveActiveEmbeddingModel(string provider);
}
