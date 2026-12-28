using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;

namespace Logonexus.Module.Documents.Services;

public sealed class DocumentParserRegistry
{
    private readonly IReadOnlyDictionary<SourceFileFormat, IDocumentParser> _parsers;

    public DocumentParserRegistry(IEnumerable<IDocumentParser> parsers)
    {
        ArgumentNullException.ThrowIfNull(parsers);

        var map = new Dictionary<SourceFileFormat, IDocumentParser>();
        foreach (var parser in parsers)
        {
            foreach (var format in parser.SupportedFormats)
            {
                map[format] = parser;
            }
        }

        _parsers = map;
    }

    public async Task<(DocumentFormatDescriptor Descriptor, ParsedDocumentContent Parsed)> ParseAsync(
        byte[] bytes,
        string fileName,
        string? languageHint = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        var descriptor = DocumentFileFormats.ResolveRequired(fileName);
        if (!_parsers.TryGetValue(descriptor.Format, out var parser))
        {
            throw new InvalidOperationException($"No IDocumentParser is registered for format '{descriptor.Format}'.");
        }

        await using var ms = new MemoryStream(bytes, writable: false);
        var parsed = await parser.ParseAsync(ms, fileName, languageHint, ct);
        return (descriptor, parsed);
    }
}
