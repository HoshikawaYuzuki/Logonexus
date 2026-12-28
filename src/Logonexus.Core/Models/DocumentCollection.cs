namespace Logonexus.Core.Models;

public enum DocumentProcessingStatus
{
    Ready = 0,
    Processing = 1,
    PartiallyFailed = 2,
    Failed = 3
}

public sealed class DocumentCollection
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid WorkspaceId { get; init; }
    public Guid OwnerId { get; init; }
    public Guid? ProjectId { get; set; }

    public string Title { get; set; } = string.Empty;
    public string CombinedRawContent { get; set; } = string.Empty;
    public int SourceCount { get; set; } = 1;
    public string? SourceManifestHash { get; set; }
    public bool IsSourceLocked { get; set; }
    public bool IsSourceMappingComplete { get; set; } = true;
    public DocumentProcessingStatus ProcessingStatus { get; set; } = DocumentProcessingStatus.Ready;

    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Workspace? Workspace { get; init; }
    public Project? Project { get; init; }
    public ICollection<SourceFile> SourceFiles { get; init; } = new List<SourceFile>();
    public ICollection<DocumentChunk> Chunks { get; init; } = new List<DocumentChunk>();
    public ICollection<KnowledgeEntity> KnowledgeEntities { get; init; } = new List<KnowledgeEntity>();
    public ICollection<KnowledgeFact> KnowledgeFacts { get; init; } = new List<KnowledgeFact>();
}
