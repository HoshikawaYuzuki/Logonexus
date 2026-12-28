using System.Text;
using Logonexus.Core.Models;

namespace Logonexus.Module.Documents.Services;

public sealed record DocumentFormatDescriptor(
    string Extension,
    SourceFileFormat Format,
    string MimeType,
    bool IsBinary);

/// <summary>
/// Canonical format table, bounded stream reader, and text sanitization helpers shared across parsers.
/// </summary>
public static class DocumentFileFormats
{
    private static readonly IReadOnlyDictionary<string, DocumentFormatDescriptor> Descriptors =
        new Dictionary<string, DocumentFormatDescriptor>(StringComparer.OrdinalIgnoreCase)
        {
            [".txt"] = new(".txt", SourceFileFormat.Txt, "text/plain", IsBinary: false),
            [".md"] = new(".md", SourceFileFormat.Markdown, "text/markdown", IsBinary: false),
            [".pdf"] = new(".pdf", SourceFileFormat.Pdf, "application/pdf", IsBinary: true),
            [".docx"] = new(".docx", SourceFileFormat.Docx, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", IsBinary: true),
            [".xlsx"] = new(".xlsx", SourceFileFormat.Xlsx, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", IsBinary: true),
            [".png"] = new(".png", SourceFileFormat.Image, "image/png", IsBinary: true),
            [".jpg"] = new(".jpg", SourceFileFormat.Image, "image/jpeg", IsBinary: true),
            [".jpeg"] = new(".jpeg", SourceFileFormat.Image, "image/jpeg", IsBinary: true),
            [".webp"] = new(".webp", SourceFileFormat.Image, "image/webp", IsBinary: true)
        };

    public const string SupportedExtensionsMessage =
        "Supported file types are .txt, .md, .pdf, .docx, .xlsx, .png, .jpg, .jpeg, and .webp.";

    public static bool IsSupportedExtension(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && Descriptors.ContainsKey(ext);
    }

    public static bool TryResolve(string? fileName, out DocumentFormatDescriptor descriptor)
    {
        descriptor = null!;
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && Descriptors.TryGetValue(ext, out descriptor!);
    }

    public static DocumentFormatDescriptor ResolveRequired(string fileName)
    {
        if (!TryResolve(fileName, out var descriptor))
        {
            throw new ArgumentException($"Unsupported file extension for '{fileName}'. {SupportedExtensionsMessage}");
        }

        return descriptor;
    }

    public static string BuildStorageKey(
        Guid ownerId,
        Guid documentCollectionId,
        Guid sourceFileId,
        string originalFileName)
    {
        var descriptor = ResolveRequired(originalFileName);
        return $"{ownerId:N}/{documentCollectionId:N}/{sourceFileId:N}{descriptor.Extension}";
    }

    internal static async Task<byte[]> ReadBoundedBytesAsync(
        Stream stream,
        string fileName,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (stream.CanSeek)
        {
            if (stream.Length == 0)
            {
                throw new InvalidOperationException($"The uploaded file '{fileName}' is empty.");
            }

            if (stream.Length > TxtParser.MaxFileSizeBytes)
            {
                throw new ArgumentException(
                    $"File '{fileName}' exceeds the {TxtParser.MaxFileSizeBytes / (1024 * 1024)} MB limit.");
            }

            stream.Position = 0;
        }

        using var ms = new MemoryStream();
        var buffer = new byte[Math.Min(81920, TxtParser.MaxFileSizeBytes)];
        var total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > TxtParser.MaxFileSizeBytes)
            {
                throw new ArgumentException(
                    $"File '{fileName}' exceeds the {TxtParser.MaxFileSizeBytes / (1024 * 1024)} MB limit.");
            }

            ms.Write(buffer, 0, read);
        }

        if (total == 0)
        {
            throw new InvalidOperationException($"The uploaded file '{fileName}' is empty.");
        }

        return ms.ToArray();
    }

    public static (string NormalizedContent, IReadOnlyList<string> Paragraphs) NormalizeExtractedBlocks(
        IEnumerable<string> rawBlocks)
    {
        var cleanParagraphs = new List<string>();
        var totalChars = 0L;

        foreach (var raw in rawBlocks)
        {
            var cleaned = CleanExtractedTextBlock(raw);
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                continue;
            }

            totalChars += cleaned.Length + 2;
            if (totalChars > MultiFileDocumentAssembler.MaxTotalDecodedChars)
            {
                throw new ArgumentException(
                    $"Extracted text exceeds maximum {MultiFileDocumentAssembler.MaxTotalDecodedChars:N0} UTF-16 characters.");
            }

            cleanParagraphs.Add(cleaned);
        }

        if (cleanParagraphs.Count == 0)
        {
            return (string.Empty, Array.Empty<string>());
        }

        var normalized = string.Join("\n\n", cleanParagraphs);
        return (normalized, cleanParagraphs);
    }

    private static string CleanExtractedTextBlock(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var lf = raw.Replace("\r\n", "\n").Replace("\r", "\n");
        var sb = new StringBuilder(lf.Length);
        var consecutiveNewlines = 0;

        foreach (var ch in lf)
        {
            if (ch == '\n')
            {
                if (consecutiveNewlines < 2)
                {
                    sb.Append('\n');
                }
                consecutiveNewlines++;
                continue;
            }

            consecutiveNewlines = 0;

            if (ch == '\t' || !char.IsControl(ch))
            {
                sb.Append(ch);
            }
        }

        return sb.ToString().Trim();
    }
}
