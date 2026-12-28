using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Module.Documents.Services;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace Logonexus.Module.Documents.Parsers;

public sealed class PdfDocumentParser : IDocumentParser
{
    private static readonly SourceFileFormat[] Formats = [SourceFileFormat.Pdf];

    public IReadOnlyCollection<SourceFileFormat> SupportedFormats => Formats;

    public async Task<ParsedDocumentContent> ParseAsync(
        Stream stream,
        string fileName,
        string? languageHint = null,
        CancellationToken ct = default)
    {
        var bytes = await DocumentFileFormats.ReadBoundedBytesAsync(stream, fileName, ct);

        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            using var pdf = PdfDocument.Open(ms);

            if (pdf.IsEncrypted)
            {
                throw new ArgumentException($"Encrypted or password-protected PDF '{fileName}' is not supported.");
            }

            if (pdf.NumberOfPages == 0)
            {
                throw new InvalidOperationException($"The PDF file '{fileName}' contains no pages.");
            }

            var pageBlocks = new List<string>();
            foreach (var page in pdf.GetPages())
            {
                ct.ThrowIfCancellationRequested();
                var text = ContentOrderTextExtractor.GetText(page);
                if (string.IsNullOrWhiteSpace(text))
                {
                    text = page.Text;
                }

                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                foreach (var block in text.Replace("\r\n", "\n").Replace("\r", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!string.IsNullOrWhiteSpace(block))
                    {
                        pageBlocks.Add(block);
                    }
                }
            }

            if (pageBlocks.Count == 0)
            {
                // Valid PDF pages with zero embedded text require multimodal OCR
                return new ParsedDocumentContent(string.Empty, Array.Empty<string>(), RequiresOcr: true);
            }

            var (normalized, paragraphs) = DocumentFileFormats.NormalizeExtractedBlocks(pageBlocks);
            if (paragraphs.Count == 0)
            {
                return new ParsedDocumentContent(string.Empty, Array.Empty<string>(), RequiresOcr: true);
            }

            return new ParsedDocumentContent(normalized, paragraphs, RequiresOcr: false);
        }
        catch (PdfDocumentEncryptedException ex)
        {
            throw new ArgumentException($"Encrypted or password-protected PDF '{fileName}' is not supported.", ex);
        }
        catch (PdfDocumentFormatException ex)
        {
            throw new ArgumentException($"The PDF file '{fileName}' is corrupted or malformed.", ex);
        }
        catch (InvalidDataException ex)
        {
            throw new ArgumentException($"The PDF file '{fileName}' is corrupted or malformed.", ex);
        }
        catch (ArgumentException)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ArgumentException($"Unable to parse PDF '{fileName}'. The file may be corrupted or unsupported.", ex);
        }
    }
}
