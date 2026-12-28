namespace Logonexus.Core.Models;

public enum SourceFileFormat
{
    Txt = 0,
    Markdown = 1,
    Pdf = 2,
    Docx = 3,
    Xlsx = 4,
    Image = 5
}

public enum SourceExtractionStatus
{
    Extracted = 0,
    PendingOcr = 1,
    Failed = 2
}

/// <summary>
/// Represents an immutable uploaded source file belonging to a DocumentCollection (ADR-006).
/// DisplayName is mutable presentation metadata only; OriginalFileName, SortOrder, and content remain locked.
/// </summary>
public sealed class SourceFile
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>The user who owns this source file (references ApplicationUser.Id).</summary>
    public Guid OwnerId { get; init; }

    public Guid DocumentCollectionId { get; init; }

    /// <summary>Sanitized original filename preserved verbatim for user reference (max 256 NFKC chars).</summary>
    public string OriginalFileName { get; init; } = string.Empty;

    /// <summary>Mutable display label; never alters hashes or AI prompts.</summary>
    public string DisplayName { get; set; } = string.Empty;

    public string MimeType { get; init; } = "text/plain";
    public SourceFileFormat Format { get; init; } = SourceFileFormat.Txt;
    public string? StorageKey { get; set; }

    /// <summary>Zero-based confirmed reading order finalized in staging prior to upload.</summary>
    public int SortOrder { get; init; }

    /// <summary>Zero-based original reception/selection order preserved for sort restoration and tie-breaking.</summary>
    public int OriginalOrder { get; init; }

    /// <summary>Lowercase 64-char SHA-256 hex digest of UTF-8 bytes of NormalizedContent.</summary>
    public string ContentHash { get; set; } = string.Empty;

    public long ByteLength { get; init; }

    /// <summary>UTF-16 code-unit length of NormalizedContent.</summary>
    public int CharLength { get; set; }

    /// <summary>Decoded source text after CRLF/CR normalization to LF.</summary>
    public string NormalizedContent { get; set; } = string.Empty;

    public SourceExtractionStatus ExtractionStatus { get; set; } = SourceExtractionStatus.Extracted;

    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public DocumentCollection? DocumentCollection { get; init; }
    public ICollection<SegmentSourceSpan> ChunkSpans { get; init; } = new List<SegmentSourceSpan>();
}
