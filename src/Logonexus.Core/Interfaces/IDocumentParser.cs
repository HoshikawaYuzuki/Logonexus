using Logonexus.Core.Models;

namespace Logonexus.Core.Interfaces;

public sealed record ParsedDocumentContent(
    string NormalizedContent,
    IReadOnlyList<string> Paragraphs,
    bool RequiresOcr = false);

/// <summary>
/// Parser contract for multi-format document ingestion (prepared for LOGONEXUS-04).
/// </summary>
public interface IDocumentParser
{
    IReadOnlyCollection<SourceFileFormat> SupportedFormats { get; }

    Task<ParsedDocumentContent> ParseAsync(
        Stream stream,
        string fileName,
        string? languageHint = null,
        CancellationToken ct = default);
}
