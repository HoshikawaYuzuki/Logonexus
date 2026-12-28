using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Module.Documents.Services;

namespace Logonexus.Module.Documents.Parsers;

public sealed class MarkdownDocumentParser : IDocumentParser
{
    private static readonly SourceFileFormat[] Formats = [SourceFileFormat.Txt, SourceFileFormat.Markdown];

    public IReadOnlyCollection<SourceFileFormat> SupportedFormats => Formats;

    public async Task<ParsedDocumentContent> ParseAsync(
        Stream stream,
        string fileName,
        string? languageHint = null,
        CancellationToken ct = default)
    {
        var bytes = await DocumentFileFormats.ReadBoundedBytesAsync(stream, fileName, ct);
        var decoded = TxtParser.DetectAndDecode(bytes, languageHint);

        if (decoded.Contains('\0'))
        {
            throw new ArgumentException("The file contains invalid null characters (NUL).");
        }

        if (decoded.Any(c => char.IsControl(c) && c != '\r' && c != '\n' && c != '\t'))
        {
            throw new ArgumentException("The file contains invalid control characters.");
        }

        var normalized = decoded.Replace("\r\n", "\n").Replace("\r", "\n");
        var paragraphs = normalized
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        if (paragraphs.Count == 0)
        {
            throw new InvalidOperationException($"The uploaded file '{fileName}' contains no non-empty paragraphs.");
        }

        return new ParsedDocumentContent(normalized, paragraphs, RequiresOcr: false);
    }
}
