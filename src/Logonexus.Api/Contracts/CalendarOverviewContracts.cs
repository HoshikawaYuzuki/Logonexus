namespace Logonexus.Api.Contracts;

// Read model for calendar tiles. Detailed task APIs retain their complete contract.
public record CalendarTaskSummaryDto(
    Guid Id, Guid WorkspaceId, Guid? ProjectId, string? ProjectTitle, string? ProjectColor,
    string Title, string Status, string Priority, DateTime? DueAt,
    DateTime? ScheduledStartAt, DateTime? ScheduledEndAt, int? EstimatedMinutes,
    int OrderIndex, DateTime CreatedAt, DateTime UpdatedAt);

public record CalendarOverviewDto(
    Guid WorkspaceId, DateTime From, DateTime To,
    IReadOnlyList<CalendarEventDto> Events, IReadOnlyList<CalendarTaskSummaryDto> Tasks);
