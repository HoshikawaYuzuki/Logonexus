namespace Logonexus.Core.Models;

public enum ProjectStatus
{
    Active = 0,
    Archived = 1
}

public sealed class Project
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid WorkspaceId { get; init; }
    public Guid OwnerId { get; init; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Color { get; set; }
    public ProjectStatus Status { get; set; } = ProjectStatus.Active;
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Workspace? Workspace { get; init; }
    public ICollection<TaskItem> Tasks { get; init; } = new List<TaskItem>();
    public ICollection<Note> Notes { get; init; } = new List<Note>();
}
