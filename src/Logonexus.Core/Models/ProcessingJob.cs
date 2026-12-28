namespace Logonexus.Core.Models;

/// <summary>
/// Persistent PostgreSQL-backed background job for document ingestion, OCR, knowledge extraction, summarization, and indexing.
/// </summary>
public sealed class ProcessingJob
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public Guid WorkspaceId { get; init; }
    public Guid OwnerId { get; init; }
    public Guid? DocumentCollectionId { get; init; }

    public ProcessingJobType JobType { get; set; } = ProcessingJobType.DocumentIngest;

    /// <summary>Operator-configured AI provider recorded at job creation/execution ("Gemini", "OpenAI", "Mock").</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>Operator-configured default model identifier.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Actual AI model version returned in provider responses.</summary>
    public string? ActualModel { get; set; }

    public int RequestCount { get; set; }
    public long? ProcessingDurationMs { get; set; }

    /// <summary>Internal worker claim generation token used to fence stale workers across lease loss and cancellation.</summary>
    public Guid? ActiveClaimId { get; set; }

    /// <summary>Snapshot of DocumentCollection.SourceManifestHash at job creation.</summary>
    public string? SourceManifestHash { get; set; }

    public JobStatus Status { get; set; } = JobStatus.Created;

    public int TotalItems { get; set; }
    public int CompletedItems { get; set; }

    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public int TotalTokens { get; set; }

    /// <summary>Maximum total tokens allowed for this job (default 100,000, bounded by UserAiQuota).</summary>
    public int MaxTotalTokens { get; set; } = 100_000;

    /// <summary>Maximum provider requests allowed for this job (default 200, bounded by UserAiQuota).</summary>
    public int MaxRequests { get; set; } = 200;

    /// <summary>Optimistic concurrency revision incremented on every budget increase.</summary>
    public long BudgetRevision { get; set; } = 0;

    public int TransientRetryCount { get; set; } = 0;
    public int RepairCount { get; set; } = 0;

    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }

    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Workspace? Workspace { get; init; }
    public DocumentCollection? DocumentCollection { get; init; }
}
