using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using ClosedXML.Excel;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Module.Documents.Services;

namespace Logonexus.Module.Documents.Parsers;

public sealed class XlsxDocumentParser : IDocumentParser
{
    private const int MaxRowsPerBlock = 40;
    private static readonly SourceFileFormat[] Formats = [SourceFileFormat.Xlsx];

    public IReadOnlyCollection<SourceFileFormat> SupportedFormats => Formats;

    public async Task<ParsedDocumentContent> ParseAsync(
        Stream stream,
        string fileName,
        string? languageHint = null,
        CancellationToken ct = default)
    {
        var bytes = await DocumentFileFormats.ReadBoundedBytesAsync(stream, fileName, ct);

        if (bytes.Length < 4 || bytes[0] != (byte)'P' || bytes[1] != (byte)'K')
        {
            throw new ArgumentException($"The XLSX file '{fileName}' is corrupted or not a valid OOXML workbook.");
        }

        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            using var wb = new XLWorkbook(ms);

            var rawBlocks = new List<string>();
            foreach (var ws in wb.Worksheets)
            {
                ct.ThrowIfCancellationRequested();

                var sheetHeaderAdded = false;
                var rowBuffer = new List<string>(MaxRowsPerBlock);

                foreach (var row in ws.RowsUsed())
                {
                    ct.ThrowIfCancellationRequested();

                    var cellTexts = new List<string>();
                    foreach (var cell in row.CellsUsed())
                    {
                        var val = cell.Value;
                        if (val.IsBlank)
                        {
                            continue;
                        }

                        var formatted = val.ToString(CultureInfo.InvariantCulture).Trim();
                        if (!string.IsNullOrWhiteSpace(formatted))
                        {
                            cellTexts.Add(formatted);
                        }
                    }

                    if (cellTexts.Count == 0)
                    {
                        continue;
                    }

                    if (!sheetHeaderAdded)
                    {
                        rowBuffer.Add($"[Sheet: {ws.Name}]");
                        sheetHeaderAdded = true;
                    }

                    rowBuffer.Add(string.Join(" | ", cellTexts));
                    if (rowBuffer.Count >= MaxRowsPerBlock)
                    {
                        rawBlocks.Add(string.Join("\n", rowBuffer));
                        rowBuffer.Clear();
                    }
                }

                if (rowBuffer.Count > 0)
                {
                    rawBlocks.Add(string.Join("\n", rowBuffer));
                }
            }

            var (normalized, paragraphs) = DocumentFileFormats.NormalizeExtractedBlocks(rawBlocks);
            if (paragraphs.Count == 0)
            {
                throw new InvalidOperationException($"The XLSX file '{fileName}' contains no extractable cell values.");
            }

            return new ParsedDocumentContent(normalized, paragraphs, RequiresOcr: false);
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or XmlException or IOException)
        {
            throw new ArgumentException($"The XLSX file '{fileName}' is corrupted or malformed.", ex);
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
            throw new ArgumentException($"Unable to parse XLSX '{fileName}'.", ex);
        }
    }
}
