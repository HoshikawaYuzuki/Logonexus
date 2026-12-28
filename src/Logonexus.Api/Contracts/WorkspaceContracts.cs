namespace Logonexus.Api.Contracts;

public record WorkspaceDto(
    Guid Id,
    Guid OwnerId,
    string Name,
    bool IsPersonal,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    string MyRole = "Owner",
    int MemberCount = 1);

public record CreateWorkspaceRequest(string Name);

public record UpdateWorkspaceRequest(string Name);

public record WorkspaceMemberDto(
    Guid Id,
    Guid WorkspaceId,
    Guid UserId,
    string Email,
    string DisplayName,
    string Role,
    DateTime JoinedAt);

public record InviteWorkspaceMemberRequest(string Email, string Role);

public record UpdateWorkspaceMemberRoleRequest(string Role);

public record WorkspaceQuotaDto(
    Guid WorkspaceId,
    string UsageDateUtc,
    int DailyRequestsUsed,
    int DailyRequestsLimit,
    int DailyTokensUsed,
    int DailyTokensLimit,
    bool AiServiceEnabled);

public record UpdateWorkspaceQuotaRequest(
    int DailyRequestsLimit,
    int DailyTokensLimit);

public record ProjectDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    string? Description,
    string? Color,
    string Status,
    int TaskCount,
    int NoteCount,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record UpsertProjectRequest(
    string Title,
    string? Description = null,
    string? Color = null,
    string? Status = null,
    Guid? WorkspaceId = null);

public record TaskChecklistItemDto(
    Guid Id,
    Guid TaskItemId,
    string Title,
    bool IsDone,
    int OrderIndex);

public record TaskItemDto(
    Guid Id,
    Guid WorkspaceId,
    Guid? ProjectId,
    string? ProjectTitle,
    string? ProjectColor,
    string Title,
    string? Description,
    string Status,
    string Priority,
    DateTime? DueAt,
    DateTime? ScheduledStartAt,
    DateTime? ScheduledEndAt,
    int? EstimatedMinutes,
    IReadOnlyList<string> Tags,
    Guid? SourceNoteId,
    Guid? SourceDocumentCollectionId,
    Guid? SourceKnowledgeFactId,
    int OrderIndex,
    IReadOnlyList<TaskChecklistItemDto> ChecklistItems,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    Guid? AssigneeUserId = null,
    string? AssigneeDisplayName = null);

public record CreateTaskRequest(
    string Title,
    string? Description = null,
    string? Status = null,
    string? Priority = null,
    Guid? ProjectId = null,
    Guid? WorkspaceId = null,
    DateTime? DueAt = null,
    DateTime? ScheduledStartAt = null,
    DateTime? ScheduledEndAt = null,
    int? EstimatedMinutes = null,
    IReadOnlyList<string>? Tags = null,
    Guid? SourceNoteId = null,
    Guid? SourceDocumentCollectionId = null,
    int? OrderIndex = null,
    IReadOnlyList<CreateChecklistItemInput>? ChecklistItems = null,
    Guid? AssigneeUserId = null);

public record CreateChecklistItemInput(
    string Title,
    bool IsDone = false,
    int? OrderIndex = null);

public record ChecklistItemReplaceInput(
    Guid? Id,
    string Title,
    bool IsDone = false,
    int? OrderIndex = null);

public record ReplaceTaskChecklistsRequest(IReadOnlyList<ChecklistItemReplaceInput> Items);

public record UpsertChecklistItemRequest(
    string? Title = null,
    bool? IsDone = null,
    int? OrderIndex = null);

public record NoteDto(
    Guid Id,
    Guid WorkspaceId,
    Guid? ProjectId,
    string? ProjectTitle,
    string Title,
    string Content,
    IReadOnlyList<string> Tags,
    bool IsPinned,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record UpsertNoteRequest(
    string Title,
    string? Content = null,
    IReadOnlyList<string>? Tags = null,
    Guid? ProjectId = null,
    Guid? WorkspaceId = null,
    bool IsPinned = false);

public record CalendarEventDto(
    Guid Id,
    Guid WorkspaceId,
    Guid? ProjectId,
    string? ProjectTitle,
    string? ProjectColor,
    Guid? TaskItemId,
    string Title,
    string? Description,
    DateTime StartAt,
    DateTime EndAt,
    bool AllDay,
    DateTime CreatedAt,
    DateTime UpdatedAt, Guid? ParentEventId = null, Guid? RecurrenceSeriesId = null);

public record UpsertCalendarEventRequest(
    string Title,
    DateTime StartAt,
    DateTime EndAt,
    string? Description = null,
    bool AllDay = false,
    Guid? ProjectId = null,
    Guid? TaskItemId = null,
    Guid? WorkspaceId = null, Guid? ParentEventId = null, int RepeatWeeks = 1);

public record AgendaResponseDto(
    Guid WorkspaceId,
    DateTime From,
    DateTime To,
    IReadOnlyList<CalendarEventDto> Events,
    IReadOnlyList<TaskItemDto> Tasks);

public record ConvertFactToTaskRequest(
    string? Title = null,
    string? Description = null,
    string? Priority = null,
    Guid? ProjectId = null,
    DateTime? DueAt = null,
    int? EstimatedMinutes = null,
    Guid? AssigneeUserId = null);

public record WorkspacePresenceDto(Guid UserId, string Email, string DisplayName, string Role, DateTime LastSeenAt);
public record WorkspaceMemberCandidateDto(Guid UserId, string DisplayName, string Email);
