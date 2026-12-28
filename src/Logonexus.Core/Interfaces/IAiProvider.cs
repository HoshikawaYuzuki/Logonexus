using Logonexus.Core.Models;

namespace Logonexus.Core.Interfaces;

public sealed record AiBinaryAttachment(
    byte[] Data,
    string MimeType,
    string FileName);

public sealed record MultimodalAiRequest(
    string Model,
    string SystemPrompt,
    string UserPrompt,
    IReadOnlyList<AiBinaryAttachment> Attachments,
    int MaxTokens = 2048,
    double Temperature = 0.2);

public interface IAiProvider
{
    Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct = default);
}

public interface IMultimodalAiProvider : IAiProvider
{
    Task<AiResponse> CompleteMultimodalAsync(MultimodalAiRequest request, CancellationToken ct = default);
}
