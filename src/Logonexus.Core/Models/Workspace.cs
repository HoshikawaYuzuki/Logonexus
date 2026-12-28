namespace Logonexus.Core.Models;

public enum WorkspaceRole
{
    Owner = 0,
    Editor = 1,
    Viewer = 2
}

public sealed class Workspace
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid OwnerId { get; init; }
    public string Name { get; set; } = string.Empty;
    public bool IsPersonal { get; set; } = true;
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<WorkspaceMember> Members { get; init; } = new List<WorkspaceMember>();
    public ICollection<Project> Projects { get; init; } = new List<Project>();
    public ICollection<TaskItem> Tasks { get; init; } = new List<TaskItem>();
    public ICollection<Note> Notes { get; init; } = new List<Note>();
    public ICollection<CalendarEvent> CalendarEvents { get; init; } = new List<CalendarEvent>();
    public ICollection<DocumentCollection> DocumentCollections { get; init; } = new List<DocumentCollection>();
}

public sealed class WorkspaceMember
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid WorkspaceId { get; init; }
    public Guid UserId { get; init; }
    public WorkspaceRole Role { get; set; } = WorkspaceRole.Viewer;
    public DateTime JoinedAt { get; init; } = DateTime.UtcNow;

    public Workspace? Workspace { get; init; }
}
