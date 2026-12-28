namespace Logonexus.Api.Contracts;

public record AiUsageSummaryDto(
    string ModelUsed,
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    int RequestCount);

public record PlanScheduleRequest(
    Guid? WorkspaceId = null,
    DateTime? DateFrom = null,
    DateTime? DateTo = null,
    string? WorkHoursStart = null,
    string? WorkHoursEnd = null);

public record SuggestedScheduleBlockDto(
    Guid TaskItemId,
    string Title,
    DateTime StartAt,
    DateTime EndAt,
    string Reason);

public record PlanScheduleResponseDto(
    Guid WorkspaceId,
    DateTime DateFrom,
    DateTime DateTo,
    IReadOnlyList<SuggestedScheduleBlockDto> SuggestedBlocks,
    IReadOnlyList<Guid> UnscheduledTaskIds,
    string Summary,
    AiUsageSummaryDto Usage);

public record ApplyScheduleBlockInput(
    Guid TaskItemId,
    DateTime StartAt,
    DateTime EndAt,
    string? Title = null,
    bool? CreateCalendarEvent = null);

public record ApplyScheduleRequest(
    Guid? WorkspaceId = null,
    bool CreateCalendarEvents = false,
    IReadOnlyList<ApplyScheduleBlockInput>? Blocks = null);

public record ApplyScheduleResponseDto(
    int AppliedCount,
    IReadOnlyList<TaskItemDto> UpdatedTasks,
    IReadOnlyList<CalendarEventDto> CreatedEvents);

public record TaskBreakdownRequest(
    int? MaxSubtasks = null);

public record BreakdownSubtaskDto(
    string Title,
    int? EstimatedMinutes);

public record TaskBreakdownResponseDto(
    Guid TaskItemId,
    IReadOnlyList<BreakdownSubtaskDto> Subtasks,
    AiUsageSummaryDto Usage);

public record SuggestedActionItemDto(
    string Title,
    string? Description,
    string Priority,
    DateTime? SuggestedDueDate,
    int? EstimatedMinutes);

public record NoteSummarizeResponseDto(
    Guid NoteId,
    string Summary,
    IReadOnlyList<string> KeyPoints,
    IReadOnlyList<SuggestedActionItemDto> SuggestedActionItems,
    AiUsageSummaryDto Usage);

public record SearchResultItemDto(
    string ItemType,
    Guid Id,
    Guid WorkspaceId,
    Guid? DocumentCollectionId,
    Guid? ProjectId,
    string Title,
    string Snippet,
    string? SourceFileName,
    int? ChunkOrder,
    double Score,
    DateTime UpdatedAt);

public record SearchResponseDto(
    string Query,
    string Scope,
    Guid WorkspaceId,
    bool UsedSemanticSearch,
    IReadOnlyList<SearchResultItemDto> Results);

public record QaRequest(
    Guid? WorkspaceId,
    string Question,
    Guid? ProjectId = null,
    IReadOnlyList<Guid>? DocumentIds = null,
    bool IncludeNotes = true);

public record QaCitationDto(
    string SourceType,
    Guid SourceId,
    Guid? DocumentCollectionId,
    string? SourceFileName,
    int? ChunkOrder,
    string? Title,
    string Quote);

public record QaResponseDto(
    string Answer,
    bool Grounded,
    IReadOnlyList<QaCitationDto> Citations,
    AiUsageSummaryDto Usage);
