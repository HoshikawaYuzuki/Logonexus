namespace Logonexus.Core.Models;

/// <summary>
/// Maps a contiguous UTF-16 slice of a DocumentChunk back to its exact verbatim range in a SourceFile.
/// Cross-file continuation chunks carry SpanOrder = 0..N-1 across adjacent source files.
/// </summary>
public sealed class SegmentSourceSpan
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>DocumentCollection ID included in composite foreign keys to guarantee same-collection integrity in PostgreSQL.</summary>
    public Guid DocumentCollectionId { get; init; }

    public Guid ChunkId { get; init; }
    public Guid SourceFileId { get; init; }

    /// <summary>Zero-based sequential span index within the parent DocumentChunk (0..N-1).</summary>
    public int SpanOrder { get; init; }

    /// <summary>Zero-based UTF-16 start offset within DocumentChunk.Content.</summary>
    public int ChunkStartOffset { get; init; }

    /// <summary>UTF-16 length of this span within DocumentChunk.Content.</summary>
    public int ChunkLength { get; init; }

    /// <summary>Zero-based UTF-16 start offset within SourceFile.NormalizedContent.</summary>
    public int FileStartOffset { get; init; }

    /// <summary>UTF-16 length of this span within SourceFile.NormalizedContent.</summary>
    public int FileLength { get; init; }

    public DocumentChunk? Chunk { get; init; }
    public SourceFile? SourceFile { get; init; }
}
