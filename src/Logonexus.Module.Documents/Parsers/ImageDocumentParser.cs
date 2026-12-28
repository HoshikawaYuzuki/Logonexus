using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Module.Documents.Services;

namespace Logonexus.Module.Documents.Parsers;

public sealed class ImageDocumentParser : IDocumentParser
{
    private static readonly SourceFileFormat[] Formats = [SourceFileFormat.Image];

    public IReadOnlyCollection<SourceFileFormat> SupportedFormats => Formats;

    public async Task<ParsedDocumentContent> ParseAsync(
        Stream stream,
        string fileName,
        string? languageHint = null,
        CancellationToken ct = default)
    {
        var bytes = await DocumentFileFormats.ReadBoundedBytesAsync(stream, fileName, ct);
        var descriptor = DocumentFileFormats.ResolveRequired(fileName);

        if (!HasValidImageSignature(bytes, descriptor.MimeType))
        {
            throw new ArgumentException($"File '{fileName}' does not have a valid {descriptor.Extension} image header.");
        }

        // Images always require async OCR via BackgroundJobWorker (DocumentOcr).
        return new ParsedDocumentContent(string.Empty, Array.Empty<string>(), RequiresOcr: true);
    }

    private static bool HasValidImageSignature(byte[] bytes, string expectedMimeType)
    {
        return expectedMimeType switch
        {
            "image/png" => bytes.Length >= 8
                && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
                && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A,

            "image/jpeg" => bytes.Length >= 3
                && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF,

            "image/webp" => bytes.Length >= 12
                && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
                && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P',

            _ => false
        };
    }
}
