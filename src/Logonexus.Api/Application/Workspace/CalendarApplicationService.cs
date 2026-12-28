using Logonexus.Api.Application.Common;
using Logonexus.Api.Contracts;
using Logonexus.Api.Data;
using Logonexus.Core.Models;
using Logonexus.Module.Workspace.Services;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Application.Workspace;

internal sealed record CalendarEventPatchCommand(
    bool HasTitle,
    string? Title,
    bool HasDescription,
    string? Description,
    bool HasStartAt,
    DateTime? StartAt,
    bool HasEndAt,
    DateTime? EndAt,
    bool HasAllDay,
    bool? AllDay,
    bool HasProjectId,
    Guid? ProjectId,
    bool HasTaskItemId,
    Guid? TaskItemId, bool HasParentEventId = false, Guid? ParentEventId = null);

internal sealed class CalendarApplicationService(
    LogonexusDbContext db,
    WorkspaceResourceResolver resolver)
{
    public async Task<UseCaseResult<IReadOnlyList<CalendarEventDto>>> ListEventsAsync(
        Guid ownerId,
        string? ownerDisplayName,
        Guid? workspaceId,
        Guid? projectId,
        DateTime? from,
        DateTime? to,
        CancellationToken ct)
    {
        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, workspaceId, ownerDisplayName, requireWrite: false, ct);
        if (!wsResult.IsSuccess)
        {
            return UseCaseResult<IReadOnlyList<CalendarEventDto>>.PropagateError(wsResult);
        }

        var targetWorkspaceId = wsResult.Value.WorkspaceId;

        var fromUtc = WorkspaceValidation.NormalizeOptionalUtc(from);
        var toUtc = WorkspaceValidation.NormalizeOptionalUtc(to);

        if (fromUtc.HasValue && toUtc.HasValue && toUtc.Value < fromUtc.Value)
        {
            return UseCaseResult<IReadOnlyList<CalendarEventDto>>.BadRequest("'to' must be greater than or equal to 'from'.");
        }

        var query = db.CalendarEvents
            .AsNoTracking()
            .Where(e => e.WorkspaceId == targetWorkspaceId);

        if (projectId.HasValue)
        {
            query = query.Where(e => e.ProjectId == projectId.Value);
        }

        if (fromUtc.HasValue)
        {
            query = query.Where(e => e.EndAt >= fromUtc.Value);
        }

        if (toUtc.HasValue)
        {
            query = query.Where(e => e.StartAt <= toUtc.Value);
        }

        var events = await query
            .OrderBy(e => e.StartAt)
            .ThenByDescending(e => e.AllDay)
            .ThenBy(e => e.CreatedAt)
            .ToListAsync(ct);

        var projectIds = events.Where(e => e.ProjectId.HasValue).Select(e => e.ProjectId!.Value);
        var projects = await LoadProjectMetadataAsync(targetWorkspaceId, projectIds, ct);

        return UseCaseResult<IReadOnlyList<CalendarEventDto>>.Ok(
            events.Select(e =>
            {
                var proj = e.ProjectId.HasValue && projects.TryGetValue(e.ProjectId.Value, out var p) ? p : null;
                return WorkspaceDtoMapper.ToDto(e, proj?.Title, proj?.Color);
            }).ToList());
    }

    private sealed record ProjectMetadata(Guid Id, string Title, string? Color);

    private async Task<Dictionary<Guid, ProjectMetadata>> LoadProjectMetadataAsync(
        Guid workspaceId, IEnumerable<Guid> requestedProjectIds, CancellationToken ct)
    {
        // Bound the ID payload to 4 KiB (256 raw UUIDs); large sets use the original workspace query.
        const int maxFilteredProjectIds = 256;
        var projectIds = requestedProjectIds.Distinct().Take(maxFilteredProjectIds + 1).ToArray();
        if (projectIds.Length == 0) return new Dictionary<Guid, ProjectMetadata>();
        var query = db.Projects.AsNoTracking().Where(p => p.WorkspaceId == workspaceId);
        if (projectIds.Length <= maxFilteredProjectIds)
            query = query.Where(p => projectIds.Contains(p.Id));
        return await query
            .Select(p => new ProjectMetadata(p.Id, p.Title, p.Color))
            .ToDictionaryAsync(p => p.Id, ct);
    }

    public async Task<UseCaseResult<CalendarEventDto>> GetEventAsync(
        Guid ownerId,
        Guid eventId,
        CancellationToken ct)
    {
        var ev = await db.CalendarEvents
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == eventId, ct);
        if (ev is null)
        {
            return UseCaseResult<CalendarEventDto>.NotFound("Calendar event not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            ev.WorkspaceId, ownerId, requireWrite: false, "Calendar event not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<CalendarEventDto>.PropagateError(perm);
        }

        var proj = ev.ProjectId.HasValue
            ? await db.Projects
                .AsNoTracking()
                .Where(p => p.Id == ev.ProjectId.Value)
                .Select(p => new { p.Title, p.Color })
                .FirstOrDefaultAsync(ct)
            : null;

        return UseCaseResult<CalendarEventDto>.Ok(WorkspaceDtoMapper.ToDto(ev, proj?.Title, proj?.Color));
    }

    public async Task<UseCaseResult<CalendarEventDto>> CreateEventAsync(
        Guid ownerId,
        string? ownerDisplayName,
        Guid? requestedWorkspaceId,
        string? title,
        string? description,
        DateTime startAt,
        DateTime endAt,
        bool allDay,
        Guid? projectId,
        Guid? taskItemId,
        CancellationToken ct, Guid? parentEventId = null, int repeatWeeks = 1)
    {
        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, requestedWorkspaceId, ownerDisplayName, requireWrite: true, ct);
        if (!wsResult.IsSuccess)
        {
            return UseCaseResult<CalendarEventDto>.PropagateError(wsResult);
        }

        var targetWorkspaceId = wsResult.Value.WorkspaceId;

        var titleCheck = WorkspaceValidation.ValidateRequiredTitle(title, "Event title", WorkspaceValidation.MaxEventTitleLength);
        if (!titleCheck.Succeeded)
        {
            return UseCaseResult<CalendarEventDto>.BadRequest(titleCheck.ErrorMessage!);
        }

        var descCheck = WorkspaceValidation.ValidateOptionalDescription(description, "Event description", WorkspaceValidation.MaxEventDescriptionLength);
        if (!descCheck.Succeeded)
        {
            return UseCaseResult<CalendarEventDto>.BadRequest(descCheck.ErrorMessage!);
        }

        var rangeCheck = WorkspaceValidation.ValidateCalendarRange(startAt, endAt);
        if (!rangeCheck.Succeeded)
        {
            return UseCaseResult<CalendarEventDto>.BadRequest(rangeCheck.ErrorMessage!);
        }

        var projCheck = await resolver.ValidateProjectReferenceAsync(ownerId, targetWorkspaceId, projectId, ct);
        if (!projCheck.IsSuccess)
        {
            return UseCaseResult<CalendarEventDto>.PropagateError(projCheck);
        }

        var taskCheck = await resolver.ValidateTaskReferenceAsync(ownerId, targetWorkspaceId, taskItemId, ct);
        if (!taskCheck.IsSuccess)
        {
            return UseCaseResult<CalendarEventDto>.PropagateError(taskCheck);
        }


        if (repeatWeeks < 1 || repeatWeeks > 52 || (parentEventId.HasValue && repeatWeeks != 1)
            || rangeCheck.Value.EndAtUtc > DateTime.MaxValue.AddDays(-7 * (repeatWeeks - 1)))
            return UseCaseResult<CalendarEventDto>.BadRequest("Repeat weeks must be 1–52; nested events cannot repeat independently.");
        await using var calendarTx = await LockCalendarAsync(ct);
        var treeError = await ValidateTreeAsync(targetWorkspaceId, null, parentEventId, rangeCheck.Value.StartAtUtc, rangeCheck.Value.EndAtUtc, ct);
        if (treeError is not null) return UseCaseResult<CalendarEventDto>.BadRequest(treeError);
        var now = DateTime.UtcNow;
        var ev = new CalendarEvent
        {
            Id = Guid.NewGuid(),
            WorkspaceId = targetWorkspaceId,
            OwnerId = ownerId,
            ParentEventId = parentEventId,
            RecurrenceSeriesId = repeatWeeks > 1 ? Guid.NewGuid() : null,
            ProjectId = projCheck.Value?.Id,
            TaskItemId = taskCheck.Value?.Id,
            Title = titleCheck.Value!,
            Description = descCheck.Value,
            StartAt = rangeCheck.Value.StartAtUtc,
            EndAt = rangeCheck.Value.EndAtUtc,
            AllDay = allDay,
            CreatedAt = now,
            UpdatedAt = now
        };


        db.CalendarEvents.Add(ev);
        for (var week = 1; week < repeatWeeks; week++)
            db.CalendarEvents.Add(new CalendarEvent { WorkspaceId = ev.WorkspaceId, OwnerId = ownerId,
                Title = ev.Title, Description = ev.Description, StartAt = ev.StartAt.AddDays(7 * week),
                EndAt = ev.EndAt.AddDays(7 * week), AllDay = ev.AllDay, ProjectId = ev.ProjectId,
                TaskItemId = ev.TaskItemId, RecurrenceSeriesId = ev.RecurrenceSeriesId });
        await db.SaveChangesAsync(ct);

        if (calendarTx is not null) await calendarTx.CommitAsync(ct);
        return UseCaseResult<CalendarEventDto>.Created(
            $"/api/calendar/events/{ev.Id}",
            WorkspaceDtoMapper.ToDto(ev, projCheck.Value?.Title, projCheck.Value?.Color));
    }

    public async Task<UseCaseResult<CalendarEventDto>> UpdateEventAsync(
        Guid ownerId,
        Guid eventId,
        CalendarEventPatchCommand cmd,
        CancellationToken ct)
    {
        await using var calendarTx = await LockCalendarAsync(ct);
        var ev = await db.CalendarEvents
            .FirstOrDefaultAsync(e => e.Id == eventId, ct);
        if (ev is null)
        {
            return UseCaseResult<CalendarEventDto>.NotFound("Calendar event not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            ev.WorkspaceId, ownerId, requireWrite: true, "Calendar event not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<CalendarEventDto>.PropagateError(perm);
        }

        if (cmd.HasTitle)
        {
            var titleCheck = WorkspaceValidation.ValidateRequiredTitle(cmd.Title, "Event title", WorkspaceValidation.MaxEventTitleLength);
            if (!titleCheck.Succeeded)
            {
                return UseCaseResult<CalendarEventDto>.BadRequest(titleCheck.ErrorMessage!);
            }
            ev.Title = titleCheck.Value!;
        }

        if (cmd.HasDescription)
        {
            var descCheck = WorkspaceValidation.ValidateOptionalDescription(cmd.Description, "Event description", WorkspaceValidation.MaxEventDescriptionLength);
            if (!descCheck.Succeeded)
            {
                return UseCaseResult<CalendarEventDto>.BadRequest(descCheck.ErrorMessage!);
            }
            ev.Description = descCheck.Value;
        }

        if (cmd.HasStartAt && !cmd.StartAt.HasValue)
        {
            return UseCaseResult<CalendarEventDto>.BadRequest("StartAt cannot be null.");
        }

        if (cmd.HasEndAt && !cmd.EndAt.HasValue)
        {
            return UseCaseResult<CalendarEventDto>.BadRequest("EndAt cannot be null.");
        }

        if (cmd.HasStartAt || cmd.HasEndAt)
        {
            var nextStart = cmd.HasStartAt ? cmd.StartAt!.Value : ev.StartAt;
            var nextEnd = cmd.HasEndAt ? cmd.EndAt!.Value : ev.EndAt;
            var rangeCheck = WorkspaceValidation.ValidateCalendarRange(nextStart, nextEnd);
            if (!rangeCheck.Succeeded)
            {
                return UseCaseResult<CalendarEventDto>.BadRequest(rangeCheck.ErrorMessage!);
            }
            ev.StartAt = rangeCheck.Value.StartAtUtc;
            ev.EndAt = rangeCheck.Value.EndAtUtc;
        }

        if (cmd.HasAllDay)
        {
            if (!cmd.AllDay.HasValue)
            {
                return UseCaseResult<CalendarEventDto>.BadRequest("Calendar event allDay cannot be null.");
            }
            ev.AllDay = cmd.AllDay.Value;
        }

        if (cmd.HasProjectId)
        {
            var projCheck = await resolver.ValidateProjectReferenceAsync(ownerId, ev.WorkspaceId, cmd.ProjectId, ct);
            if (!projCheck.IsSuccess)
            {
                return UseCaseResult<CalendarEventDto>.PropagateError(projCheck);
            }
            ev.ProjectId = projCheck.Value?.Id;
        }

        if (cmd.HasTaskItemId)
        {
            var taskCheck = await resolver.ValidateTaskReferenceAsync(ownerId, ev.WorkspaceId, cmd.TaskItemId, ct);
            if (!taskCheck.IsSuccess)
            {
                return UseCaseResult<CalendarEventDto>.PropagateError(taskCheck);
            }
            ev.TaskItemId = taskCheck.Value?.Id;
        }


        var parentId = cmd.HasParentEventId ? cmd.ParentEventId : ev.ParentEventId;
        var treeError = await ValidateTreeAsync(ev.WorkspaceId, ev.Id, parentId, ev.StartAt, ev.EndAt, ct);
        if (treeError is not null) return UseCaseResult<CalendarEventDto>.BadRequest(treeError);
        ev.ParentEventId = parentId;
        ev.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        var proj = ev.ProjectId.HasValue
            ? await db.Projects
                .AsNoTracking()
                .Where(p => p.Id == ev.ProjectId.Value)
                .Select(p => new { p.Title, p.Color })
                .FirstOrDefaultAsync(ct)
            : null;

        if (calendarTx is not null) await calendarTx.CommitAsync(ct);
        return UseCaseResult<CalendarEventDto>.Ok(WorkspaceDtoMapper.ToDto(ev, proj?.Title, proj?.Color));
    }

    public async Task<UseCaseResult<object>> DeleteEventAsync(
        Guid ownerId,
        Guid eventId,
        CancellationToken ct)
    {
        await using var calendarTx = await LockCalendarAsync(ct);
        var ev = await db.CalendarEvents
            .FirstOrDefaultAsync(e => e.Id == eventId, ct);
        if (ev is null)
        {
            return UseCaseResult<object>.NotFound("Calendar event not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            ev.WorkspaceId, ownerId, requireWrite: true, "Calendar event not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<object>.PropagateError(perm);
        }

        if (await db.CalendarEvents.AnyAsync(e => e.ParentEventId == eventId, ct))
            return UseCaseResult<object>.Conflict("Remove or reparent child events before deleting their parent.");
        db.CalendarEvents.Remove(ev);
        await db.SaveChangesAsync(ct);
        if (calendarTx is not null) await calendarTx.CommitAsync(ct);
        return UseCaseResult<object>.Ok(new { id = eventId, deleted = true });
    }

    public async Task<UseCaseResult<AgendaResponseDto>> GetAgendaAsync(
        Guid ownerId,
        string? ownerDisplayName,
        Guid? workspaceId,
        DateTime? from,
        DateTime? to,
        CancellationToken ct,
        bool compact = false)
    {
        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, workspaceId, ownerDisplayName, requireWrite: false, ct);
        if (!wsResult.IsSuccess)
        {
            return UseCaseResult<AgendaResponseDto>.PropagateError(wsResult);
        }

        var targetWorkspaceId = wsResult.Value.WorkspaceId;

        var defaultStart = DateTime.UtcNow.Date.AddDays(-1);
        var fromUtc = WorkspaceValidation.NormalizeOptionalUtc(from) ?? defaultStart;
        var toUtc = WorkspaceValidation.NormalizeOptionalUtc(to) ?? fromUtc.AddDays(31);

        if (toUtc < fromUtc)
        {
            return UseCaseResult<AgendaResponseDto>.BadRequest("'to' must be greater than or equal to 'from'.");
        }

        if (toUtc - fromUtc > TimeSpan.FromDays(366))
        {
            return UseCaseResult<AgendaResponseDto>.BadRequest("Agenda range cannot exceed 366 days.");
        }

        var events = await db.CalendarEvents
            .AsNoTracking()
            .Where(e => e.WorkspaceId == targetWorkspaceId
                && e.EndAt >= fromUtc
                && e.StartAt <= toUtc)
            .OrderBy(e => e.StartAt)
            .ThenByDescending(e => e.AllDay)
            .ThenBy(e => e.CreatedAt)
            .ToListAsync(ct);

        var taskQuery = db.TaskItems
            .AsNoTracking()
            .Where(t => t.WorkspaceId == targetWorkspaceId
                && t.Status != TaskItemStatus.Archived
                && ((t.DueAt.HasValue && t.DueAt.Value >= fromUtc && t.DueAt.Value <= toUtc)
                    || (t.ScheduledStartAt.HasValue
                        && (t.ScheduledEndAt ?? t.ScheduledStartAt.Value) >= fromUtc
                        && t.ScheduledStartAt.Value <= toUtc)))
            .OrderBy(t => t.ScheduledStartAt ?? t.DueAt ?? DateTime.MaxValue)
            .ThenByDescending(t => t.Priority == TaskPriority.Urgent ? 3 : t.Priority == TaskPriority.High ? 2 : t.Priority == TaskPriority.Medium ? 1 : 0)
            .ThenBy(t => t.OrderIndex);

        // Calendar tiles need no body, tags, source links or checklist payloads.
        // Keep the full response available for existing API consumers.
        var tasks = compact
            ? await taskQuery.Select(t => new TaskItem
            {
                Id = t.Id, WorkspaceId = t.WorkspaceId, ProjectId = t.ProjectId,
                Title = t.Title, Status = t.Status, Priority = t.Priority,
                DueAt = t.DueAt, ScheduledStartAt = t.ScheduledStartAt,
                ScheduledEndAt = t.ScheduledEndAt, EstimatedMinutes = t.EstimatedMinutes,
                OrderIndex = t.OrderIndex, CreatedAt = t.CreatedAt, UpdatedAt = t.UpdatedAt
            }).ToListAsync(ct)
            : await taskQuery.Include(t => t.ChecklistItems).ToListAsync(ct);

        var projectIds = events.Where(e => e.ProjectId.HasValue).Select(e => e.ProjectId!.Value)
            .Concat(tasks.Where(t => t.ProjectId.HasValue).Select(t => t.ProjectId!.Value));
        var projects = await LoadProjectMetadataAsync(targetWorkspaceId, projectIds, ct);

        var assigneeIds = tasks
            .Where(t => t.AssigneeUserId.HasValue)
            .Select(t => t.AssigneeUserId!.Value)
            .Distinct()
            .ToList();
        var assigneeNames = assigneeIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Users
                .AsNoTracking()
                .Where(u => assigneeIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.DisplayName ?? u.Email ?? "User", ct);

        var eventDtos = events.Select(e =>
        {
            var proj = e.ProjectId.HasValue && projects.TryGetValue(e.ProjectId.Value, out var p) ? p : null;
            return WorkspaceDtoMapper.ToDto(e, proj?.Title, proj?.Color);
        }).ToList();

        var taskDtos = tasks.Select(t =>
        {
            var proj = t.ProjectId.HasValue && projects.TryGetValue(t.ProjectId.Value, out var p) ? p : null;
            var assigneeName = t.AssigneeUserId.HasValue && assigneeNames.TryGetValue(t.AssigneeUserId.Value, out var name) ? name : null;
            return WorkspaceDtoMapper.ToDto(t, proj?.Title, proj?.Color, assigneeName);
        }).ToList();

        return UseCaseResult<AgendaResponseDto>.Ok(
            new AgendaResponseDto(targetWorkspaceId, fromUtc, toUtc, eventDtos, taskDtos));
    }

    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> LockCalendarAsync(CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return null;
        var tx = await db.Database.BeginTransactionAsync(ct);
        try { await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(67302014)", ct); return tx; }
        catch { await tx.DisposeAsync(); throw; }
    }

    private async Task<string?> ValidateTreeAsync(Guid workspaceId, Guid? eventId, Guid? parentId, DateTime start, DateTime end, CancellationToken ct)
    {
        if (!parentId.HasValue && !eventId.HasValue) return null;
        var nodes = await db.CalendarEvents.AsNoTracking().Where(e => e.WorkspaceId == workspaceId)
            .Select(e => new { e.Id, e.ParentEventId, e.StartAt, e.EndAt }).ToDictionaryAsync(e => e.Id, ct);
        var visited = new HashSet<Guid>();
        var cursor = parentId;
        while (cursor.HasValue)
        {
            if (cursor == eventId || !visited.Add(cursor.Value)) return "Events cannot contain themselves or form a cycle.";
            if (!nodes.TryGetValue(cursor.Value, out var parent)) return "Parent event must exist in the same workspace.";
            if (start < parent.StartAt || end > parent.EndAt) return "Child event must fit entirely within its parent.";
            cursor = parent.ParentEventId;
        }
        if (eventId.HasValue)
        {
            var children = nodes.Values.ToLookup(e => e.ParentEventId);
            var pending = new Queue<Guid>(); pending.Enqueue(eventId.Value); visited.Clear();
            while (pending.Count > 0)
            {
                var id = pending.Dequeue();
                if (!visited.Add(id)) return "Event hierarchy contains a cycle.";
                foreach (var child in children[id])
                {
                    if (child.StartAt < start || child.EndAt > end) return "Parent dates must contain every descendant event.";
                    pending.Enqueue(child.Id);
                }
            }
        }
        return null;
    }
}
