namespace Logonexus.Core.Models;

/// <summary>
/// Grounded knowledge entity scoped to a workspace/document/note with verified chunk evidence.
/// </summary>
public sealed class KnowledgeEntity
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid WorkspaceId { get; init; }
    public Guid OwnerId { get; init; }
    public Guid? DocumentCollectionId { get; init; }
    public Guid? NoteId { get; init; }

    public string CanonicalName { get; set; } = string.Empty;
    public string NormalizedName { get; set; } = string.Empty;
    public KnowledgeEntityCategory Category { get; set; } = KnowledgeEntityCategory.Other;
    public List<string> Aliases { get; set; } = new();
    public string? Summary { get; set; }

    public KnowledgeOrigin Origin { get; set; } = KnowledgeOrigin.Manual;
    public FactStatus Status { get; set; } = FactStatus.Provisional;
    public string? ConflictDetails { get; set; }
    public bool IsLocked { get; set; }

    public Guid? EvidenceChunkId { get; set; }
    public string? EvidenceChunkStableId { get; set; }
    public int? EvidenceChunkOrder { get; set; }
    public string? EvidenceQuote { get; set; }

    public int Version { get; set; } = 1;
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Workspace? Workspace { get; init; }
    public DocumentCollection? DocumentCollection { get; init; }
    public Note? Note { get; init; }
    public DocumentChunk? EvidenceChunk { get; init; }
}
