namespace Logonexus.Core.Interfaces;

public sealed record ImageOcrRequest(
    byte[] FileBytes,
    string MimeType,
    string FileName,
    string? LanguageHint = null,
    string? Model = null);

public sealed record ImageOcrResult(
    string ExtractedText,
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    string ModelUsed);

/// <summary>
/// Extracts readable normalized text from uploaded images or scanned PDF files (ADR-004 / ADR-009).
/// </summary>
public interface IImageOcrProvider
{
    Task<ImageOcrResult> ExtractTextAsync(ImageOcrRequest request, CancellationToken ct = default);
}
