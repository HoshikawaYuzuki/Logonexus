using System.Xml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Module.Documents.Services;

namespace Logonexus.Module.Documents.Parsers;

public sealed class DocxDocumentParser : IDocumentParser
{
    private static readonly SourceFileFormat[] Formats = [SourceFileFormat.Docx];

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
            using var doc = WordprocessingDocument.Open(ms, isEditable: false);

            var body = doc.MainDocumentPart?.Document?.Body;
            if (body is null)
            {
                throw new InvalidOperationException($"The DOCX file '{fileName}' contains no readable document body.");
            }

            var rawBlocks = new List<string>();
            foreach (var element in body.Elements())
            {
                ct.ThrowIfCancellationRequested();

                switch (element)
                {
                    case Paragraph p:
                        var pText = p.InnerText;
                        if (!string.IsNullOrWhiteSpace(pText))
                        {
                            rawBlocks.Add(pText);
                        }
                        break;

                    case Table table:
                        var rows = new List<string>();
                        foreach (var row in table.Elements<TableRow>())
                        {
                            var cells = row.Elements<TableCell>()
                                .Select(c => c.InnerText.Trim())
                                .Where(s => !string.IsNullOrWhiteSpace(s))
                                .ToList();

                            if (cells.Count > 0)
                            {
                                rows.Add(string.Join(" | ", cells));
                            }
                        }

                        if (rows.Count > 0)
                        {
                            rawBlocks.Add(string.Join("\n", rows));
                        }
                        break;
                }
            }

            var (normalized, paragraphs) = DocumentFileFormats.NormalizeExtractedBlocks(rawBlocks);
            if (paragraphs.Count == 0)
            {
                throw new InvalidOperationException($"The DOCX file '{fileName}' contains no extractable text.");
            }

            return new ParsedDocumentContent(normalized, paragraphs, RequiresOcr: false);
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or InvalidDataException or XmlException or FileFormatException)
        {
            throw new ArgumentException($"The DOCX file '{fileName}' is corrupted or malformed.", ex);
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
            throw new ArgumentException($"Unable to parse DOCX '{fileName}'.", ex);
        }
    }
}
