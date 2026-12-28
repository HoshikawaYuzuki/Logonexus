namespace Logonexus.Api.Contracts;

public record TestSignInRequest(string GoogleId);

public record CreateProcessingJobRequest(
    Guid? DocumentCollectionId = null,
    string? JobType = null,
    int? MaxTotalTokens = null,
    int? MaxRequests = null,
    Guid? WorkspaceId = null);

public record UpdateJobBudgetRequest(int MaxTotalTokens, int MaxRequests, long ExpectedBudgetRevision);

public record RenameFileRequest(string DisplayName);
public record RenameFileItem(Guid FileId, string DisplayName);
public record BatchRenameFilesRequest(IReadOnlyList<RenameFileItem> Items);

public record SourceFileDto(
    Guid Id,
    string OriginalFileName,
    string DisplayName,
    string MimeType,
    string Format,
    int SortOrder,
    int OriginalOrder,
    string ContentHash,
    long ByteLength,
    int CharLength,
    string ExtractionStatus,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record ChunkSpanDto(
    Guid SourceFileId,
    int SpanOrder,
    int ChunkStartOffset,
    int ChunkLength,
    int FileStartOffset,
    int FileLength);

public record UpsertKnowledgeEntityRequest(
    string CanonicalName,
    string? Category = null,
    IReadOnlyList<string>? Aliases = null,
    string? Summary = null,
    string? Status = null,
    string? ConflictDetails = null,
    bool? IsLocked = null,
    Guid? EvidenceChunkId = null,
    string? EvidenceQuote = null,
    int? ExpectedVersion = null,
    Guid? DocumentCollectionId = null);

public record UpsertKnowledgeFactRequest(
    string FactKey,
    string? FactType = null,
    string Summary = "",
    DateTime? SuggestedDueDate = null,
    string? Status = null,
    string? ConflictDetails = null,
    bool? IsLocked = null,
    Guid? EvidenceChunkId = null,
    string? EvidenceQuote = null,
    int? ExpectedVersion = null,
    Guid? DocumentCollectionId = null);

public record ExtractKnowledgeWindowRequest(
    int? StartOrder = null,
    int? EndOrder = null,
    IReadOnlyList<Guid>? ChunkIds = null);
