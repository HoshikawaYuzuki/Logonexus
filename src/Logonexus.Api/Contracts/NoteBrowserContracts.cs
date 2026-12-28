namespace Logonexus.Api.Contracts;
public record NoteSummaryDto(Guid Id, Guid WorkspaceId, Guid? ProjectId, string? ProjectTitle, string Title, IReadOnlyList<string> Tags, bool IsPinned, DateTime CreatedAt, DateTime UpdatedAt);
public record NoteBrowserDto(IReadOnlyList<NoteSummaryDto> Notes, NoteDto? Selected);
