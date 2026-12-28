namespace Logonexus.Core.Models;

public sealed class CalendarEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid WorkspaceId { get; init; }
    public Guid OwnerId { get; init; }
    public Guid? ParentEventId { get; set; }
    public Guid? RecurrenceSeriesId { get; set; }
    public CalendarEvent? ParentEvent { get; set; }
    public ICollection<CalendarEvent> Children { get; set; } = new List<CalendarEvent>();
    public Guid? ProjectId { get; set; }
    public Guid? TaskItemId { get; set; }

    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime StartAt { get; set; }
    public DateTime EndAt { get; set; }
    public bool AllDay { get; set; }

    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Workspace? Workspace { get; init; }
    public Project? Project { get; init; }
    public TaskItem? TaskItem { get; init; }
}
