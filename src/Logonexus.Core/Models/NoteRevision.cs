namespace Logonexus.Core.Models;

public sealed class NoteRevision
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid NoteId { get; set; }
    public Guid EditedByUserId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public string TagsJson { get; set; } = "[]";
    public bool IsPinned { get; set; }
    public Guid? ProjectId { get; set; }
    public DateTime SavedAt { get; set; } = DateTime.UtcNow;
    public DateTime NoteUpdatedAt { get; set; }
}
