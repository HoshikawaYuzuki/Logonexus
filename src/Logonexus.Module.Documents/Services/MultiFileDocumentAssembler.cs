using System.Text;
using System.Text.RegularExpressions;
using Logonexus.Core.Models;

namespace Logonexus.Module.Documents.Services;

public sealed record MultiFileUploadItem(
    byte[] Bytes,
    string OriginalFileName,
    string DisplayName,
    int SortOrder,
    int OriginalOrder);

public sealed record MultiFileAssemblyResult(
    string CombinedRawContent,
    IReadOnlyList<SourceFile> SourceFiles,
    IReadOnlyList<DocumentChunk> Chunks,
    IReadOnlyList<SegmentSourceSpan> SourceSpans,
    string SourceManifestHash);

public sealed record ParsedSourceFileInput(
    byte[] Bytes,
    string OriginalFileName,
    string DisplayName,
    int SortOrder,
    int OriginalOrder,
    SourceFileFormat Format,
    string MimeType,
    string NormalizedContent,
    bool RequiresOcr,
    string? StorageKey,
    Guid? SourceFileId = null);

public sealed record ParsedCollectionAssemblyResult(
    string CombinedRawContent,
    IReadOnlyList<SourceFile> SourceFiles,
    IReadOnlyList<DocumentChunk> Chunks,
    IReadOnlyList<SegmentSourceSpan> SourceSpans,
    string SourceManifestHash,
    int PendingOcrCount);

public sealed record CollectionRebuildResult(
    string CombinedRawContent,
    IReadOnlyList<DocumentChunk> Chunks,
    IReadOnlyList<SegmentSourceSpan> SourceSpans,
    string SourceManifestHash);

/// <summary>
/// Assembles single-file and multi-file text batches into unified DocumentChunks,
/// immutable SourceFiles, and verbatim SegmentSourceSpans without synthetic separators (ADR-006).
/// </summary>
public static partial class MultiFileDocumentAssembler
{
    public const int MaxFilesPerUpload = 100;
    public const int MaxFileSizeBytes = TxtParser.MaxFileSizeBytes; // 10 MB
    public const int MaxTotalUploadBytes = 25 * 1024 * 1024;
    public const int MaxRequestBodyBytes = 30 * 1024 * 1024;
    public const int MaxFileManifestBytes = 256 * 1024;
    public const int MaxTotalDecodedChars = 12_000_000;
    public const int MaxChunksPerCollection = 50_000;
    public const int MaxSpansPerCollection = 60_000;
    public const int MaxCrossFileJoinedChunkChars = 12_000;
    public const int MaxFileNameLength = 256;

    public static MultiFileAssemblyResult AssembleSingleFile(
        byte[] bytes,
        Guid documentCollectionId,
        Guid ownerId,
        string? rawFileName,
        string? languageHint,
        TxtParser parser)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(parser);

        var parseResult = parser.ParseFull(bytes, documentCollectionId, languageHint);
        var sanitizedName = SanitizeOriginalFileName(rawFileName);
        var format = ResolveTextFormat(sanitizedName);
        var mimeType = format == SourceFileFormat.Markdown ? "text/markdown" : "text/plain";
        var now = DateTime.UtcNow;

        var sourceFile = new SourceFile
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            DocumentCollectionId = documentCollectionId,
            OriginalFileName = sanitizedName,
            DisplayName = sanitizedName,
            MimeType = mimeType,
            Format = format,
            SortOrder = 0,
            OriginalOrder = 0,
            ContentHash = SourceManifestHasher.ComputeContentHash(parseResult.RawContent),
            ByteLength = bytes.LongLength,
            CharLength = parseResult.RawContent.Length,
            NormalizedContent = parseResult.RawContent,
            ExtractionStatus = SourceExtractionStatus.Extracted,
            CreatedAt = now,
            UpdatedAt = now
        };

        var spans = new List<SegmentSourceSpan>(parseResult.Chunks.Count);
        var raw = parseResult.RawContent;
        var cursor = 0;

        foreach (var chunk in parseResult.Chunks)
        {
            var matchPos = raw.IndexOf(chunk.Content, cursor, StringComparison.Ordinal);
            if (matchPos < 0)
            {
                throw new InvalidOperationException("Unable to align parsed single-file chunk with source content.");
            }

            spans.Add(new SegmentSourceSpan
            {
                Id = Guid.NewGuid(),
                DocumentCollectionId = documentCollectionId,
                ChunkId = chunk.Id,
                SourceFileId = sourceFile.Id,
                SpanOrder = 0,
                ChunkStartOffset = 0,
                ChunkLength = chunk.Content.Length,
                FileStartOffset = matchPos,
                FileLength = chunk.Content.Length
            });

            cursor = matchPos + chunk.Content.Length;
        }

        var manifestHash = SourceManifestHasher.ComputeManifestHash([sourceFile]);
        return new MultiFileAssemblyResult(parseResult.RawContent, [sourceFile], parseResult.Chunks, spans, manifestHash);
    }

    public static MultiFileAssemblyResult AssembleMultiFile(
        IReadOnlyList<MultiFileUploadItem> items,
        Guid documentCollectionId,
        Guid ownerId,
        string? languageHint = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            throw new ArgumentException("At least one file is required.");
        if (items.Count > MaxFilesPerUpload)
            throw new ArgumentException($"File count {items.Count} exceeds maximum {MaxFilesPerUpload} files per upload.");

        var orderedItems = items.OrderBy(i => i.SortOrder).ToList();
        var totalBytes = 0L;
        var totalDecodedChars = 0L;
        var now = DateTime.UtcNow;

        var decodedFiles = new List<(SourceFile File, List<FileRawBlock> Blocks)>(orderedItems.Count);
        var rawContentParts = new List<string>(orderedItems.Count);

        for (var i = 0; i < orderedItems.Count; i++)
        {
            var item = orderedItems[i];
            if (item.SortOrder != i)
                throw new ArgumentException("SortOrder values must form a contiguous 0..N-1 permutation.");
            if (item.Bytes.Length == 0)
                throw new InvalidOperationException("Each uploaded file must be non-empty.");
            if (item.Bytes.Length > MaxFileSizeBytes)
                throw new ArgumentException($"File '{item.OriginalFileName}' exceeds the {MaxFileSizeBytes / (1024 * 1024)} MB limit.");

            totalBytes += item.Bytes.LongLength;
            if (totalBytes > MaxTotalUploadBytes)
                throw new ArgumentException($"Total upload size exceeds maximum {MaxTotalUploadBytes / (1024 * 1024)} MB.");

            var origName = SanitizeOriginalFileName(item.OriginalFileName);
            var dispName = ValidateDisplayName(string.IsNullOrWhiteSpace(item.DisplayName) ? origName : item.DisplayName);
            var format = ResolveTextFormat(origName);
            var mimeType = format == SourceFileFormat.Markdown ? "text/markdown" : "text/plain";

            var normalized = DecodeAndNormalizeText(item.Bytes, languageHint);
            totalDecodedChars += normalized.Length;
            if (totalDecodedChars > MaxTotalDecodedChars)
                throw new ArgumentException($"Total decoded text exceeds maximum {MaxTotalDecodedChars:N0} UTF-16 characters.");

            var blocks = ExtractDoubleNewlineBlocks(normalized);
            if (blocks.Count == 0)
                throw new InvalidOperationException($"Uploaded file '{origName}' contains no non-empty paragraphs.");

            var sourceFile = new SourceFile
            {
                Id = Guid.NewGuid(),
                OwnerId = ownerId,
                DocumentCollectionId = documentCollectionId,
                OriginalFileName = origName,
                DisplayName = dispName,
                MimeType = mimeType,
                Format = format,
                SortOrder = item.SortOrder,
                OriginalOrder = item.OriginalOrder,
                ContentHash = SourceManifestHasher.ComputeContentHash(normalized),
                ByteLength = item.Bytes.LongLength,
                CharLength = normalized.Length,
                NormalizedContent = normalized,
                ExtractionStatus = SourceExtractionStatus.Extracted,
                CreatedAt = now,
                UpdatedAt = now
            };

            decodedFiles.Add((sourceFile, blocks));
            rawContentParts.Add(normalized);
        }

        return BuildMultiFileResult(documentCollectionId, decodedFiles, rawContentParts);
    }

    public static ParsedCollectionAssemblyResult AssembleParsedCollection(
        IReadOnlyList<ParsedSourceFileInput> items,
        Guid documentCollectionId,
        Guid ownerId)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            throw new ArgumentException("At least one file is required.");
        if (items.Count > MaxFilesPerUpload)
            throw new ArgumentException($"File count {items.Count} exceeds maximum {MaxFilesPerUpload} files per upload.");

        var orderedItems = items.OrderBy(i => i.SortOrder).ToList();
        var totalBytes = 0L;
        var totalDecodedChars = 0L;
        var now = DateTime.UtcNow;

        var allSourceFiles = new List<SourceFile>(orderedItems.Count);
        var decodedFiles = new List<(SourceFile File, List<FileRawBlock> Blocks)>(orderedItems.Count);
        var rawContentParts = new List<string>(orderedItems.Count);
        var pendingOcrCount = 0;

        for (var i = 0; i < orderedItems.Count; i++)
        {
            var item = orderedItems[i];
            if (item.SortOrder != i)
                throw new ArgumentException("SortOrder values must form a contiguous 0..N-1 permutation.");
            if (item.Bytes.Length == 0)
                throw new InvalidOperationException("Each uploaded file must be non-empty.");
            if (item.Bytes.Length > MaxFileSizeBytes)
                throw new ArgumentException($"File '{item.OriginalFileName}' exceeds the {MaxFileSizeBytes / (1024 * 1024)} MB limit.");

            totalBytes += item.Bytes.LongLength;
            if (totalBytes > MaxTotalUploadBytes)
                throw new ArgumentException($"Total upload size exceeds maximum {MaxTotalUploadBytes / (1024 * 1024)} MB.");

            var origName = SanitizeOriginalFileName(item.OriginalFileName);
            var dispName = ValidateDisplayName(string.IsNullOrWhiteSpace(item.DisplayName) ? origName : item.DisplayName);

            SourceFile sourceFile;
            if (item.RequiresOcr)
            {
                pendingOcrCount++;
                var binaryHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(item.Bytes));
                sourceFile = new SourceFile
                {
                    Id = item.SourceFileId ?? Guid.NewGuid(),
                    OwnerId = ownerId,
                    DocumentCollectionId = documentCollectionId,
                    OriginalFileName = origName,
                    DisplayName = dispName,
                    MimeType = item.MimeType,
                    Format = item.Format,
                    StorageKey = item.StorageKey,
                    SortOrder = item.SortOrder,
                    OriginalOrder = item.OriginalOrder,
                    ContentHash = binaryHash,
                    ByteLength = item.Bytes.LongLength,
                    CharLength = 0,
                    NormalizedContent = string.Empty,
                    ExtractionStatus = SourceExtractionStatus.PendingOcr,
                    CreatedAt = now,
                    UpdatedAt = now
                };
            }
            else
            {
                var normalized = item.NormalizedContent ?? string.Empty;
                totalDecodedChars += normalized.Length;
                if (totalDecodedChars > MaxTotalDecodedChars)
                    throw new ArgumentException($"Total decoded text exceeds maximum {MaxTotalDecodedChars:N0} UTF-16 characters.");

                var blocks = ExtractDoubleNewlineBlocks(normalized);
                if (blocks.Count == 0)
                    throw new InvalidOperationException($"Uploaded file '{origName}' contains no non-empty paragraphs.");

                sourceFile = new SourceFile
                {
                    Id = item.SourceFileId ?? Guid.NewGuid(),
                    OwnerId = ownerId,
                    DocumentCollectionId = documentCollectionId,
                    OriginalFileName = origName,
                    DisplayName = dispName,
                    MimeType = item.MimeType,
                    Format = item.Format,
                    StorageKey = item.StorageKey,
                    SortOrder = item.SortOrder,
                    OriginalOrder = item.OriginalOrder,
                    ContentHash = SourceManifestHasher.ComputeContentHash(normalized),
                    ByteLength = item.Bytes.LongLength,
                    CharLength = normalized.Length,
                    NormalizedContent = normalized,
                    ExtractionStatus = SourceExtractionStatus.Extracted,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                decodedFiles.Add((sourceFile, blocks));
                rawContentParts.Add(normalized);
            }

            allSourceFiles.Add(sourceFile);
        }

        var (chunks, spans) = AssembleChunksAndSpansCore(documentCollectionId, decodedFiles);
        var manifestHash = SourceManifestHasher.ComputeManifestHash(allSourceFiles);
        var combinedRaw = string.Join("\n", rawContentParts);

        return new ParsedCollectionAssemblyResult(
            combinedRaw,
            allSourceFiles,
            chunks,
            spans,
            manifestHash,
            pendingOcrCount);
    }

    public static CollectionRebuildResult RebuildCollectionChunksAndSpans(
        Guid documentCollectionId,
        IReadOnlyList<SourceFile> orderedSourceFiles)
    {
        ArgumentNullException.ThrowIfNull(orderedSourceFiles);

        var ordered = orderedSourceFiles.OrderBy(f => f.SortOrder).ToList();
        var decodedFiles = new List<(SourceFile File, List<FileRawBlock> Blocks)>(ordered.Count);
        var rawContentParts = new List<string>(ordered.Count);

        foreach (var sf in ordered)
        {
            if (sf.ExtractionStatus != SourceExtractionStatus.Extracted
                || string.IsNullOrWhiteSpace(sf.NormalizedContent))
            {
                continue;
            }

            var blocks = ExtractDoubleNewlineBlocks(sf.NormalizedContent);
            if (blocks.Count == 0)
            {
                continue;
            }

            decodedFiles.Add((sf, blocks));
            rawContentParts.Add(sf.NormalizedContent);
        }

        var (chunks, spans) = AssembleChunksAndSpansCore(documentCollectionId, decodedFiles);
        var manifestHash = SourceManifestHasher.ComputeManifestHash(ordered);
        var combinedRaw = string.Join("\n", rawContentParts);

        return new CollectionRebuildResult(combinedRaw, chunks, spans, manifestHash);
    }

    private static MultiFileAssemblyResult BuildMultiFileResult(
        Guid documentCollectionId,
        List<(SourceFile File, List<FileRawBlock> Blocks)> decodedFiles,
        List<string> rawContentParts)
    {
        var (chunks, spans) = AssembleChunksAndSpansCore(documentCollectionId, decodedFiles);
        var sourceFiles = decodedFiles.Select(d => d.File).ToList();
        var manifestHash = SourceManifestHasher.ComputeManifestHash(sourceFiles);
        var combinedRaw = string.Join("\n", rawContentParts);

        return new MultiFileAssemblyResult(combinedRaw, sourceFiles, chunks, spans, manifestHash);
    }

    private static (List<DocumentChunk> Chunks, List<SegmentSourceSpan> Spans) AssembleChunksAndSpansCore(
        Guid documentCollectionId,
        List<(SourceFile File, List<FileRawBlock> Blocks)> decodedFiles)
    {
        if (decodedFiles.Count == 0)
        {
            return (new List<DocumentChunk>(), new List<SegmentSourceSpan>());
        }

        var openChunks = new List<PendingChunk>();
        PendingChunk? activeOpen = null;

        for (var fileIdx = 0; fileIdx < decodedFiles.Count; fileIdx++)
        {
            var (sourceFile, blocks) = decodedFiles[fileIdx];
            var normalized = sourceFile.NormalizedContent;

            for (var blockIdx = 0; blockIdx < blocks.Count; blockIdx++)
            {
                var block = blocks[blockIdx];
                var isFirstBlockInFile = blockIdx == 0;
                var isLastBlockInFile = blockIdx == blocks.Count - 1;

                if (isFirstBlockInFile && activeOpen != null)
                {
                    var prevFileText = activeOpen.Spans[^1].File.NormalizedContent;
                    var prevTailWs = prevFileText[activeOpen.PendingTailStart..];
                    var currHeadWs = normalized[..block.TrimStart];

                    var canContinue = ShouldContinueAcrossSeam(
                        activeOpen,
                        prevTailWs,
                        currHeadWs,
                        block,
                        normalized);

                    if (canContinue)
                    {
                        var lastIdx = activeOpen.Spans.Count - 1;
                        var prevSpan = activeOpen.Spans[lastIdx];
                        activeOpen.Spans[lastIdx] = prevSpan with
                        {
                            FileLength = prevFileText.Length - prevSpan.FileStartOffset
                        };

                        var endOffset = isLastBlockInFile ? normalized.Length : block.TrimEnd;
                        activeOpen.Spans.Add(new PendingSpan(
                            sourceFile,
                            FileStartOffset: 0,
                            FileLength: endOffset,
                            TrimEndLimit: block.TrimEnd));
                        activeOpen.PendingTailStart = block.TrimEnd;
                        activeOpen.EndsWithInternalDoubleNewline = !isLastBlockInFile;

                        if (!isLastBlockInFile)
                        {
                            ClosePendingChunk(activeOpen);
                            openChunks.Add(activeOpen);
                            activeOpen = null;
                        }
                        continue;
                    }
                    else
                    {
                        ClosePendingChunk(activeOpen);
                        openChunks.Add(activeOpen);
                        activeOpen = null;
                    }
                }

                var newChunk = new PendingChunk();
                var spanEnd = isLastBlockInFile ? normalized.Length : block.TrimEnd;
                newChunk.Spans.Add(new PendingSpan(
                    sourceFile,
                    FileStartOffset: block.TrimStart,
                    FileLength: spanEnd - block.TrimStart,
                    TrimEndLimit: block.TrimEnd));
                newChunk.PendingTailStart = block.TrimEnd;
                newChunk.EndsWithInternalDoubleNewline = !isLastBlockInFile;

                if (!isLastBlockInFile)
                {
                    ClosePendingChunk(newChunk);
                    openChunks.Add(newChunk);
                }
                else
                {
                    activeOpen = newChunk;
                }
            }
        }

        if (activeOpen != null)
        {
            ClosePendingChunk(activeOpen);
            openChunks.Add(activeOpen);
        }

        if (openChunks.Count > MaxChunksPerCollection)
            throw new ArgumentException($"Chunk count {openChunks.Count} exceeds maximum {MaxChunksPerCollection:N0} chunks per document collection.");

        var totalSpanCount = openChunks.Sum(s => s.Spans.Count);
        if (totalSpanCount > MaxSpansPerCollection)
            throw new ArgumentException($"Span count {totalSpanCount} exceeds maximum {MaxSpansPerCollection:N0} source spans per document collection.");

        var docIdStr = documentCollectionId.ToString("N");
        var chunks = new List<DocumentChunk>(openChunks.Count);
        var spans = new List<SegmentSourceSpan>(totalSpanCount);

        for (var order = 0; order < openChunks.Count; order++)
        {
            var built = openChunks[order];
            var sb = new StringBuilder();
            var chunkId = Guid.NewGuid();

            foreach (var sp in built.Spans)
            {
                sb.Append(sp.File.NormalizedContent, sp.FileStartOffset, sp.FileLength);
            }

            var content = sb.ToString();
            var chunk = new DocumentChunk
            {
                Id = chunkId,
                DocumentCollectionId = documentCollectionId,
                StableId = $"{docIdStr}:{order:D6}",
                Order = order,
                Content = content
            };
            chunks.Add(chunk);

            var chunkOffset = 0;
            for (var spanOrder = 0; spanOrder < built.Spans.Count; spanOrder++)
            {
                var sp = built.Spans[spanOrder];
                spans.Add(new SegmentSourceSpan
                {
                    Id = Guid.NewGuid(),
                    DocumentCollectionId = documentCollectionId,
                    ChunkId = chunkId,
                    SourceFileId = sp.File.Id,
                    SpanOrder = spanOrder,
                    ChunkStartOffset = chunkOffset,
                    ChunkLength = sp.FileLength,
                    FileStartOffset = sp.FileStartOffset,
                    FileLength = sp.FileLength
                });
                chunkOffset += sp.FileLength;
            }
        }

        return (chunks, spans);
    }

    private static SourceFileFormat ResolveTextFormat(string fileName)
        => Path.GetExtension(fileName).Equals(".md", StringComparison.OrdinalIgnoreCase)
            ? SourceFileFormat.Markdown
            : SourceFileFormat.Txt;

    public static string SanitizeOriginalFileName(string? rawName)
    {
        var rawTrimmed = (rawName ?? string.Empty).Trim();
        if (HasInvalidFileNameChars(rawTrimmed) || ContainsUnpairedSurrogates(rawTrimmed))
        {
            throw new ArgumentException("File name contains invalid control characters or unpaired surrogates.");
        }

        var nameOnly = Path.GetFileName(rawTrimmed);
        if (string.IsNullOrWhiteSpace(nameOnly))
        {
            return "file.txt";
        }

        var normalized = nameOnly.Normalize(NormalizationForm.FormKC).Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return "file.txt";
        }

        if (normalized.Contains('/') || normalized.Contains('\\') || HasInvalidFileNameChars(normalized) || ContainsUnpairedSurrogates(normalized))
        {
            throw new ArgumentException("File name contains invalid path separator or control characters after normalization.");
        }

        if (normalized.Length > MaxFileNameLength)
        {
            throw new ArgumentException($"File name length must not exceed {MaxFileNameLength} characters.");
        }

        return normalized;
    }

    public static string ValidateDisplayName(string? rawDisplayName)
    {
        if (string.IsNullOrWhiteSpace(rawDisplayName))
        {
            throw new ArgumentException("DisplayName cannot be empty.");
        }

        var trimmed = rawDisplayName.Trim();
        if (trimmed.Contains('/') || trimmed.Contains('\\') || HasInvalidFileNameChars(trimmed) || ContainsUnpairedSurrogates(trimmed))
        {
            throw new ArgumentException("DisplayName contains invalid path separator, control character, or unpaired surrogate.");
        }

        var normalized = trimmed.Normalize(NormalizationForm.FormKC).Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new ArgumentException("DisplayName cannot be empty after normalization.");
        }

        if (normalized.Contains('/') || normalized.Contains('\\') || HasInvalidFileNameChars(normalized) || ContainsUnpairedSurrogates(normalized))
        {
            throw new ArgumentException("DisplayName contains invalid path separator, control character, or unpaired surrogate after normalization.");
        }

        if (normalized.Length > MaxFileNameLength)
        {
            throw new ArgumentException($"DisplayName length must not exceed {MaxFileNameLength} normalized characters.");
        }

        return normalized;
    }

    private static bool ContainsUnpairedSurrogates(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (char.IsHighSurrogate(ch))
            {
                if (i + 1 >= value.Length || !char.IsLowSurrogate(value[i + 1])) return true;
                i++;
            }
            else if (char.IsLowSurrogate(ch))
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasInvalidFileNameChars(string value)
    {
        foreach (var ch in value)
        {
            if (ch == '\0' || char.IsControl(ch)) return true;
        }
        return false;
    }

    private static string DecodeAndNormalizeText(byte[] bytes, string? languageHint)
    {
        var decoded = TxtParser.DetectAndDecode(bytes, languageHint);
        if (decoded.Contains('\0'))
            throw new ArgumentException("The file contains invalid null characters (NUL).");
        if (decoded.Any(c => char.IsControl(c) && c != '\r' && c != '\n' && c != '\t'))
            throw new ArgumentException("The file contains invalid control characters.");
        return decoded.Replace("\r\n", "\n").Replace("\r", "\n");
    }

    private sealed record FileRawBlock(int RawStart, int RawEnd, int TrimStart, int TrimEnd);

    private static List<FileRawBlock> ExtractDoubleNewlineBlocks(string normalized)
    {
        var blocks = new List<FileRawBlock>();
        var pos = 0;

        while (pos <= normalized.Length)
        {
            var sepIdx = normalized.IndexOf("\n\n", pos, StringComparison.Ordinal);
            var rawEnd = sepIdx >= 0 ? sepIdx : normalized.Length;

            if (rawEnd > pos)
            {
                var trimStart = pos;
                var trimEnd = rawEnd;
                while (trimStart < trimEnd && char.IsWhiteSpace(normalized[trimStart])) trimStart++;
                while (trimEnd > trimStart && char.IsWhiteSpace(normalized[trimEnd - 1])) trimEnd--;

                if (trimEnd > trimStart)
                {
                    blocks.Add(new FileRawBlock(pos, rawEnd, trimStart, trimEnd));
                }
            }

            if (sepIdx < 0) break;
            pos = sepIdx + 2;
        }

        return blocks;
    }

    private sealed class PendingChunk
    {
        public List<PendingSpan> Spans { get; } = new();
        public int PendingTailStart { get; set; }
        public bool EndsWithInternalDoubleNewline { get; set; }
    }

    private sealed record PendingSpan(SourceFile File, int FileStartOffset, int FileLength, int TrimEndLimit);

    private static void ClosePendingChunk(PendingChunk pending)
    {
        var lastIdx = pending.Spans.Count - 1;
        var last = pending.Spans[lastIdx];
        var trimmedLen = Math.Max(0, last.TrimEndLimit - last.FileStartOffset);
        pending.Spans[lastIdx] = last with { FileLength = trimmedLen };
    }

    private static bool ShouldContinueAcrossSeam(
        PendingChunk openChunk,
        string prevTailWs,
        string currHeadWs,
        FileRawBlock nextFirstBlock,
        string nextFileText)
    {
        var combinedSeam = string.Concat(prevTailWs, currHeadWs);
        if (combinedSeam.Contains("\n\n", StringComparison.Ordinal))
        {
            return false;
        }

        if ((prevTailWs.EndsWith('\n') || currHeadWs.Contains('\n')) && StartsWithParagraphIndent(currHeadWs))
        {
            return false;
        }

        var nextBlockTrimmedText = nextFileText.Substring(nextFirstBlock.TrimStart, nextFirstBlock.TrimEnd - nextFirstBlock.TrimStart);
        if (IsSectionHeading(nextBlockTrimmedText))
        {
            return false;
        }

        var closedLengthSoFar = ComputeCurrentUntrimmedLength(openChunk);
        var projectedTrimmedLength = closedLengthSoFar + nextFirstBlock.TrimEnd;

        if (projectedTrimmedLength > MaxCrossFileJoinedChunkChars)
        {
            return false;
        }

        // A non-terminal final character cannot close a sentence, regardless of quote depth.
        // Inspect the existing spans before constructing and scanning the entire open chunk.
        for (var i = openChunk.Spans.Count - 1; i >= 0; i--)
        {
            var span = openChunk.Spans[i];
            var length = i == openChunk.Spans.Count - 1
                ? Math.Max(0, span.TrimEndLimit - span.FileStartOffset)
                : span.FileLength;
            if (length == 0) continue;
            if (!IsSentenceEndingCharacter(span.File.NormalizedContent[span.FileStartOffset + length - 1]))
                return true;
            break;
        }

        var openText = BuildCurrentTrimmedOpenText(openChunk);
        if (HasCompleteSentenceEndingOutsideUnclosedQuote(openText))
        {
            return false;
        }

        return true;
    }

    private static int ComputeCurrentUntrimmedLength(PendingChunk chunk)
    {
        var total = 0;
        for (var i = 0; i < chunk.Spans.Count; i++)
        {
            var sp = chunk.Spans[i];
            total += i == chunk.Spans.Count - 1
                ? (sp.File.NormalizedContent.Length - sp.FileStartOffset)
                : sp.FileLength;
        }
        return total;
    }

    private static string BuildCurrentTrimmedOpenText(PendingChunk chunk)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < chunk.Spans.Count; i++)
        {
            var sp = chunk.Spans[i];
            var len = i == chunk.Spans.Count - 1
                ? Math.Max(0, sp.TrimEndLimit - sp.FileStartOffset)
                : sp.FileLength;
            sb.Append(sp.File.NormalizedContent, sp.FileStartOffset, len);
        }
        return sb.ToString();
    }

    private static bool StartsWithParagraphIndent(string headWs)
    {
        var lastNewline = headWs.LastIndexOf('\n');
        var lineLeading = lastNewline >= 0 ? headWs[(lastNewline + 1)..] : headWs;
        if (lineLeading.Length == 0) return false;
        if (lineLeading.Contains('\t') || lineLeading.Contains('\u3000')) return true;
        return lineLeading.Length >= 2;
    }

    private static bool IsSectionHeading(string trimmedBlock)
    {
        var firstLineEnd = trimmedBlock.IndexOf('\n');
        var firstLine = (firstLineEnd >= 0 ? trimmedBlock[..firstLineEnd] : trimmedBlock).Trim();
        return SectionHeadingRegex().IsMatch(firstLine);
    }

    private static bool HasCompleteSentenceEndingOutsideUnclosedQuote(string trimmedOpenText)
    {
        if (string.IsNullOrEmpty(trimmedOpenText)) return true;

        var depth = ComputeUnclosedQuoteDepth(trimmedOpenText);
        if (depth > 0) return false;

        return IsSentenceEndingCharacter(trimmedOpenText[^1]);
    }

    private static bool IsSentenceEndingCharacter(char last)
        => last is '.' or '!' or '?' or '…' or '。' or '！' or '？'
            or '"' or '\'' or '”' or '’' or '」' or '』' or '】' or '）' or ')' or ']';

    private static int ComputeUnclosedQuoteDepth(string text)
    {
        var stack = new Stack<char>();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '“': stack.Push('”'); break;
                case '”': if (stack.Count > 0 && stack.Peek() == '”') stack.Pop(); break;
                case '‘': stack.Push('’'); break;
                case '’':
                    if (IsAsciiOrLetter(text, i - 1) && IsAsciiOrLetter(text, i + 1)) break;
                    if (stack.Count > 0 && stack.Peek() == '’') stack.Pop();
                    break;
                case '「': stack.Push('」'); break;
                case '」': if (stack.Count > 0 && stack.Peek() == '」') stack.Pop(); break;
                case '『': stack.Push('』'); break;
                case '』': if (stack.Count > 0 && stack.Peek() == '』') stack.Pop(); break;
                case '【': stack.Push('】'); break;
                case '】': if (stack.Count > 0 && stack.Peek() == '】') stack.Pop(); break;
                case '（': stack.Push('）'); break;
                case '）': if (stack.Count > 0 && stack.Peek() == '）') stack.Pop(); break;
                case '(': stack.Push(')'); break;
                case ')': if (stack.Count > 0 && stack.Peek() == ')') stack.Pop(); break;
                case '"':
                    if (stack.Count > 0 && stack.Peek() == '"') stack.Pop();
                    else stack.Push('"');
                    break;
                case '\'':
                    if (IsAsciiOrLetter(text, i - 1) && IsAsciiOrLetter(text, i + 1)) break;
                    if (stack.Count > 0 && stack.Peek() == '\'') stack.Pop();
                    else if (!IsAsciiOrLetter(text, i - 1)) stack.Push('\'');
                    break;
            }
        }
        return stack.Count;
    }

    private static bool IsAsciiOrLetter(string s, int index) =>
        index >= 0 && index < s.Length && char.IsLetterOrDigit(s[index]);

    [GeneratedRegex(@"^((Chapter|Chương|Section|Part)\s+\d+|第[0-9一二三四五六七八九十百千]+[章話節回巻]|(\*\*\*+|---|===|#+\s))", RegexOptions.IgnoreCase)]
    private static partial Regex SectionHeadingRegex();
}
