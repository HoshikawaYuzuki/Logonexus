namespace Logonexus.Core.Models;

/// <summary>
/// Grounded knowledge fact, decision, constraint, or suggested action item backed by chunk evidence.
/// </summary>
public sealed class KnowledgeFact
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid WorkspaceId { get; init; }
    public Guid OwnerId { get; init; }
    public Guid? DocumentCollectionId { get; init; }
    public Guid? NoteId { get; init; }

    public string FactKey { get; set; } = string.Empty;
    public string NormalizedFactKey { get; set; } = string.Empty;
    public KnowledgeFactType FactType { get; set; } = KnowledgeFactType.Other;
    public string Summary { get; set; } = string.Empty;

    public DateTime? SuggestedDueDate { get; set; }
    public Guid? ConvertedTaskItemId { get; set; }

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
    public TaskItem? ConvertedTaskItem { get; init; }
}
