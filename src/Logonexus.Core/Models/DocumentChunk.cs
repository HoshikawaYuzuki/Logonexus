namespace Logonexus.Core.Models;

/// <summary>
/// Normalized document chunk / paragraph belonging to a DocumentCollection (ADR-006).
/// </summary>
public sealed class DocumentChunk
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid DocumentCollectionId { get; init; }

    /// <summary>
    /// Stable, human-readable identifier: "{documentCollectionId:N}:{order:D6}".
    /// </summary>
    public string StableId { get; init; } = string.Empty;

    /// <summary>Zero-based position within the DocumentCollection.</summary>
    public int Order { get; init; }

    /// <summary>Trimmed paragraph/chunk text.</summary>
    public string Content { get; set; } = string.Empty;

    public float[]? Embedding { get; set; }
    public string? EmbeddingModel { get; set; }
    public DateTime? EmbeddingUpdatedAt { get; set; }

    public DocumentCollection? DocumentCollection { get; init; }
    public ICollection<SegmentSourceSpan> SourceSpans { get; init; } = new List<SegmentSourceSpan>();
}
