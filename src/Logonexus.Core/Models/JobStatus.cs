namespace Logonexus.Core.Models;

/// <summary>
/// Lifecycle states for background processing jobs (ADR-004 / ADR-005).
/// </summary>
public enum JobStatus
{
    Created = 0,
    Queued = 1,
    Processing = 2,
    Completed = 4,
    Failed = 5,
    Cancelled = 6
}

public enum ProcessingJobType
{
    DocumentIngest = 0,
    DocumentOcr = 1,
    KnowledgeExtract = 2,
    DocumentSummarize = 3,
    IndexEmbeddings = 4
}

public enum ProcessingItemStatus
{
    Pending = 0,
    Processing = 1,
    Completed = 2,
    Failed = 3
}
