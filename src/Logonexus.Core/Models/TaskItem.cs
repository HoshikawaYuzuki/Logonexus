namespace Logonexus.Core.Models;

public enum TaskItemStatus
{
    Todo = 0,
    InProgress = 1,
    Done = 2,
    Archived = 3
}

public enum TaskPriority
{
    Low = 0,
    Medium = 1,
    High = 2,
    Urgent = 3
}

public sealed class TaskItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid WorkspaceId { get; init; }
    public Guid OwnerId { get; init; }
    public Guid? ProjectId { get; set; }
    public Guid? AssigneeUserId { get; set; }

    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public TaskItemStatus Status { get; set; } = TaskItemStatus.Todo;
    public TaskPriority Priority { get; set; } = TaskPriority.Medium;

    public DateTime? DueAt { get; set; }
    public DateTime? ScheduledStartAt { get; set; }
    public DateTime? ScheduledEndAt { get; set; }
    public int? EstimatedMinutes { get; set; }

    public List<string> Tags { get; set; } = new();

    public Guid? SourceNoteId { get; set; }
    public Guid? SourceDocumentCollectionId { get; set; }
    public Guid? SourceKnowledgeFactId { get; set; }

    public int OrderIndex { get; set; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Workspace? Workspace { get; init; }
    public Project? Project { get; init; }
    public ICollection<TaskChecklistItem> ChecklistItems { get; init; } = new List<TaskChecklistItem>();
}

public sealed class TaskChecklistItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid TaskItemId { get; init; }
    public string Title { get; set; } = string.Empty;
    public bool IsDone { get; set; }
    public int OrderIndex { get; set; }

    public TaskItem? TaskItem { get; init; }
}
