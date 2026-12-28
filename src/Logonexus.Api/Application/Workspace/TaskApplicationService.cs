using Logonexus.Api.Application.Common;
using Logonexus.Api.Contracts;
using Logonexus.Api.Data;
using Logonexus.Core.Models;
using Logonexus.Core.Services;
using Logonexus.Module.Workspace.Services;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Application.Workspace;

internal sealed record TaskPatchCommand(
    bool HasTitle,
    string? Title,
    bool HasDescription,
    string? Description,
    bool HasStatus,
    string? Status,
    bool HasPriority,
    string? Priority,
    bool HasProjectId,
    Guid? ProjectId,
    bool HasDueAt,
    DateTime? DueAt,
    bool HasScheduledStartAt,
    DateTime? ScheduledStartAt,
    bool HasScheduledEndAt,
    DateTime? ScheduledEndAt,
    bool HasEstimatedMinutes,
    int? EstimatedMinutes,
    bool HasTags,
    IReadOnlyList<string>? Tags,
    bool HasOrderIndex,
    int? OrderIndex,
    bool HasSourceNoteId,
    Guid? SourceNoteId,
    bool HasSourceDocumentCollectionId,
    Guid? SourceDocumentCollectionId,
    bool HasAssigneeUserId = false,
    Guid? AssigneeUserId = null);

internal sealed class TaskApplicationService(
    LogonexusDbContext db,
    WorkspaceResourceResolver resolver)
{
    public const int MaxChecklistItemsPerTask = 100;

    public async Task<UseCaseResult<IReadOnlyList<CalendarTaskSummaryDto>>> ListTaskSummariesAsync(
        Guid userId, string? displayName, Guid workspaceId, CancellationToken ct)
    {
        var access = await resolver.ResolveWorkspaceAccessAsync(userId, workspaceId, displayName, requireWrite: false, ct);
        if (!access.IsSuccess)
            return UseCaseResult<IReadOnlyList<CalendarTaskSummaryDto>>.PropagateError(access);
        var rows = await (
            from task in db.TaskItems.AsNoTracking()
            where task.WorkspaceId == access.Value.WorkspaceId
            join project in db.Projects.AsNoTracking().Where(p => p.WorkspaceId == workspaceId)
                on task.ProjectId equals (Guid?)project.Id into projects
            from project in projects.DefaultIfEmpty()
            orderby (task.Status == TaskItemStatus.Todo ? 0 : task.Status == TaskItemStatus.InProgress ? 1 : task.Status == TaskItemStatus.Done ? 2 : 3),
                task.OrderIndex, task.DueAt ?? DateTime.MaxValue,
                (task.Priority == TaskPriority.Urgent ? 3 : task.Priority == TaskPriority.High ? 2 : task.Priority == TaskPriority.Medium ? 1 : 0) descending,
                task.CreatedAt descending
            select new CalendarTaskSummaryDto(task.Id, task.WorkspaceId, task.ProjectId,
                project == null ? null : project.Title, project == null ? null : project.Color,
                task.Title, task.Status.ToString(), task.Priority.ToString(), task.DueAt,
                task.ScheduledStartAt, task.ScheduledEndAt, task.EstimatedMinutes,
                task.OrderIndex, task.CreatedAt, task.UpdatedAt)
        ).ToListAsync(ct);
        return UseCaseResult<IReadOnlyList<CalendarTaskSummaryDto>>.Ok(rows);
    }

    public async Task<UseCaseResult<IReadOnlyList<TaskItemDto>>> ListTasksAsync(
        Guid ownerId,
        string? ownerDisplayName,
        Guid? workspaceId,
        Guid? projectId,
        string? statusFilter,
        string? priorityFilter,
        string? tagFilter,
        DateTime? dueFrom,
        DateTime? dueTo,
        string? searchQuery,
        CancellationToken ct,
        Guid? assigneeUserId = null)
    {
        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, workspaceId, ownerDisplayName, requireWrite: false, ct);
        if (!wsResult.IsSuccess)
        {
            return UseCaseResult<IReadOnlyList<TaskItemDto>>.PropagateError(wsResult);
        }

        var targetWorkspaceId = wsResult.Value.WorkspaceId;

        TaskItemStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(statusFilter))
        {
            if (!WorkspaceValidation.TryParseTaskStatus(statusFilter, out var st))
            {
                return UseCaseResult<IReadOnlyList<TaskItemDto>>.BadRequest($"Invalid task status '{statusFilter}'.");
            }
            parsedStatus = st;
        }

        TaskPriority? parsedPriority = null;
        if (!string.IsNullOrWhiteSpace(priorityFilter))
        {
            if (!WorkspaceValidation.TryParseTaskPriority(priorityFilter, out var pr))
            {
                return UseCaseResult<IReadOnlyList<TaskItemDto>>.BadRequest($"Invalid task priority '{priorityFilter}'.");
            }
            parsedPriority = pr;
        }

        var dueFromUtc = WorkspaceValidation.NormalizeOptionalUtc(dueFrom);
        var dueToUtc = WorkspaceValidation.NormalizeOptionalUtc(dueTo);
        if (dueFromUtc.HasValue && dueToUtc.HasValue && dueToUtc.Value < dueFromUtc.Value)
        {
            return UseCaseResult<IReadOnlyList<TaskItemDto>>.BadRequest("'dueTo' must be greater than or equal to 'dueFrom'.");
        }

        var query = db.TaskItems
            .AsNoTracking()
            .Include(t => t.ChecklistItems)
            .Where(t => t.WorkspaceId == targetWorkspaceId);

        if (projectId.HasValue)
        {
            query = query.Where(t => t.ProjectId == projectId.Value);
        }

        if (assigneeUserId.HasValue)
        {
            query = query.Where(t => t.AssigneeUserId == assigneeUserId.Value);
        }

        if (parsedStatus.HasValue)
        {
            query = query.Where(t => t.Status == parsedStatus.Value);
        }

        if (parsedPriority.HasValue)
        {
            query = query.Where(t => t.Priority == parsedPriority.Value);
        }

        if (dueFromUtc.HasValue)
        {
            query = query.Where(t => t.DueAt.HasValue && t.DueAt.Value >= dueFromUtc.Value);
        }

        if (dueToUtc.HasValue)
        {
            query = query.Where(t => t.DueAt.HasValue && t.DueAt.Value <= dueToUtc.Value);
        }

        var tasks = await query.ToListAsync(ct);

        var normalizedTag = string.IsNullOrWhiteSpace(tagFilter) ? null : TextNormalizationHelpers.NormalizeKey(tagFilter);
        var normalizedQuery = WorkspaceValidation.NormalizeSearchQuery(searchQuery);
        var normalizedSearchKey = normalizedQuery is null ? null : TextNormalizationHelpers.NormalizeKey(normalizedQuery);

        if (normalizedTag is not null || normalizedSearchKey is not null)
        {
            tasks = tasks.Where(t =>
            {
                if (normalizedTag is not null && !t.Tags.Any(x => TextNormalizationHelpers.NormalizeKey(x) == normalizedTag))
                {
                    return false;
                }

                if (normalizedSearchKey is not null)
                {
                    var match = TextNormalizationHelpers.NormalizeKey(t.Title).Contains(normalizedSearchKey, StringComparison.Ordinal)
                        || (t.Description != null && TextNormalizationHelpers.NormalizeKey(t.Description).Contains(normalizedSearchKey, StringComparison.Ordinal))
                        || t.Tags.Any(x => TextNormalizationHelpers.NormalizeKey(x).Contains(normalizedSearchKey, StringComparison.Ordinal));
                    if (!match) return false;
                }

                return true;
            }).ToList();
        }

        tasks = tasks
            .OrderBy(t => t.Status)
            .ThenBy(t => t.OrderIndex)
            .ThenBy(t => t.DueAt ?? DateTime.MaxValue)
            .ThenByDescending(t => t.Priority)
            .ThenByDescending(t => t.CreatedAt)
            .ToList();

        var projectIds = tasks.Where(t => t.ProjectId.HasValue).Select(t => t.ProjectId!.Value).Distinct().ToArray();
        var projects = await db.Projects
            .AsNoTracking()
            .Where(p => p.WorkspaceId == targetWorkspaceId && projectIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Title, p.Color })
            .ToDictionaryAsync(p => p.Id, ct);

        var assigneeNames = await LoadAssigneeDisplayNamesAsync(tasks, ct);

        return UseCaseResult<IReadOnlyList<TaskItemDto>>.Ok(
            tasks.Select(t =>
            {
                var proj = t.ProjectId.HasValue && projects.TryGetValue(t.ProjectId.Value, out var p) ? p : null;
                var assigneeName = t.AssigneeUserId.HasValue && assigneeNames.TryGetValue(t.AssigneeUserId.Value, out var name) ? name : null;
                return WorkspaceDtoMapper.ToDto(t, proj?.Title, proj?.Color, assigneeName);
            }).ToList());
    }

    public async Task<UseCaseResult<TaskItemDto>> GetTaskAsync(
        Guid ownerId,
        Guid taskId,
        CancellationToken ct)
    {
        var task = await db.TaskItems
            .AsNoTracking()
            .Include(t => t.ChecklistItems)
            .FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            return UseCaseResult<TaskItemDto>.NotFound("Task not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            task.WorkspaceId, ownerId, requireWrite: false, "Task not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<TaskItemDto>.PropagateError(perm);
        }

        return UseCaseResult<TaskItemDto>.Ok(await MapWithProjectAsync(task, ct));
    }

    public async Task<UseCaseResult<TaskItemDto>> CreateTaskAsync(
        Guid ownerId,
        string? ownerDisplayName,
        CreateTaskRequest req,
        CancellationToken ct)
    {
        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, req.WorkspaceId, ownerDisplayName, requireWrite: true, ct);
        if (!wsResult.IsSuccess)
        {
            return UseCaseResult<TaskItemDto>.PropagateError(wsResult);
        }

        var targetWorkspaceId = wsResult.Value.WorkspaceId;

        var titleCheck = WorkspaceValidation.ValidateRequiredTitle(req.Title, "Task title", WorkspaceValidation.MaxTaskTitleLength);
        if (!titleCheck.Succeeded)
        {
            return UseCaseResult<TaskItemDto>.BadRequest(titleCheck.ErrorMessage!);
        }

        var descCheck = WorkspaceValidation.ValidateOptionalDescription(req.Description, "Task description", WorkspaceValidation.MaxTaskDescriptionLength);
        if (!descCheck.Succeeded)
        {
            return UseCaseResult<TaskItemDto>.BadRequest(descCheck.ErrorMessage!);
        }

        var status = TaskItemStatus.Todo;
        if (!string.IsNullOrWhiteSpace(req.Status) && !WorkspaceValidation.TryParseTaskStatus(req.Status, out status))
        {
            return UseCaseResult<TaskItemDto>.BadRequest($"Invalid task status '{req.Status}'.");
        }

        var priority = TaskPriority.Medium;
        if (!string.IsNullOrWhiteSpace(req.Priority) && !WorkspaceValidation.TryParseTaskPriority(req.Priority, out priority))
        {
            return UseCaseResult<TaskItemDto>.BadRequest($"Invalid task priority '{req.Priority}'.");
        }

        var scheduleCheck = WorkspaceValidation.ValidateTaskSchedule(
            req.DueAt,
            req.ScheduledStartAt,
            req.ScheduledEndAt,
            req.EstimatedMinutes,
            req.OrderIndex ?? 0);
        if (!scheduleCheck.Succeeded)
        {
            return UseCaseResult<TaskItemDto>.BadRequest(scheduleCheck.ErrorMessage!);
        }

        var tagsCheck = WorkspaceValidation.NormalizeTags(req.Tags);
        if (!tagsCheck.Succeeded)
        {
            return UseCaseResult<TaskItemDto>.BadRequest(tagsCheck.ErrorMessage!);
        }

        var projCheck = await resolver.ValidateProjectReferenceAsync(ownerId, targetWorkspaceId, req.ProjectId, ct);
        if (!projCheck.IsSuccess)
        {
            return UseCaseResult<TaskItemDto>.PropagateError(projCheck);
        }

        var noteCheck = await resolver.ValidateNoteReferenceAsync(ownerId, targetWorkspaceId, req.SourceNoteId, ct);
        if (!noteCheck.IsSuccess)
        {
            return UseCaseResult<TaskItemDto>.PropagateError(noteCheck);
        }

        var docCheck = await resolver.ValidateDocumentReferenceAsync(ownerId, targetWorkspaceId, req.SourceDocumentCollectionId, ct);
        if (!docCheck.IsSuccess)
        {
            return UseCaseResult<TaskItemDto>.PropagateError(docCheck);
        }

        var assigneeCheck = await resolver.ValidateAssigneeMembershipAsync(targetWorkspaceId, req.AssigneeUserId, ct);
        if (!assigneeCheck.IsSuccess)
        {
            return UseCaseResult<TaskItemDto>.PropagateError(assigneeCheck);
        }

        if (req.ChecklistItems is not null && req.ChecklistItems.Count > MaxChecklistItemsPerTask)
        {
            return UseCaseResult<TaskItemDto>.BadRequest($"No more than {MaxChecklistItemsPerTask} checklist items are allowed per task.");
        }

        var validatedChecklist = new List<(string Title, bool IsDone, int OrderIndex)>();
        if (req.ChecklistItems is not null)
        {
            for (var i = 0; i < req.ChecklistItems.Count; i++)
            {
                var item = req.ChecklistItems[i];
                var itemTitleCheck = WorkspaceValidation.ValidateRequiredTitle(item.Title, "Checklist item title", WorkspaceValidation.MaxChecklistTitleLength);
                if (!itemTitleCheck.Succeeded)
                {
                    return UseCaseResult<TaskItemDto>.BadRequest(itemTitleCheck.ErrorMessage!);
                }

                var itemOrder = item.OrderIndex ?? i;
                if (itemOrder < 0)
                {
                    return UseCaseResult<TaskItemDto>.BadRequest("Checklist item orderIndex cannot be negative.");
                }

                validatedChecklist.Add((itemTitleCheck.Value!, item.IsDone, itemOrder));
            }
        }

        var orderIndex = req.OrderIndex ?? await GetNextOrderIndexAsync(targetWorkspaceId, status, ct);
        var now = DateTime.UtcNow;
        var task = new TaskItem
        {
            Id = Guid.NewGuid(),
            WorkspaceId = targetWorkspaceId,
            OwnerId = ownerId,
            AssigneeUserId = assigneeCheck.Value,
            ProjectId = projCheck.Value?.Id,
            Title = titleCheck.Value!,
            Description = descCheck.Value,
            Status = status,
            Priority = priority,
            DueAt = scheduleCheck.Value.DueAtUtc,
            ScheduledStartAt = scheduleCheck.Value.ScheduledStartAtUtc,
            ScheduledEndAt = scheduleCheck.Value.ScheduledEndAtUtc,
            EstimatedMinutes = scheduleCheck.Value.EstimatedMinutes,
            Tags = tagsCheck.Value!,
            SourceNoteId = noteCheck.Value,
            SourceDocumentCollectionId = docCheck.Value,
            OrderIndex = orderIndex,
            CreatedAt = now,
            UpdatedAt = now
        };

        foreach (var item in validatedChecklist)
        {
            task.ChecklistItems.Add(new TaskChecklistItem
            {
                Id = Guid.NewGuid(),
                TaskItemId = task.Id,
                Title = item.Title,
                IsDone = item.IsDone,
                OrderIndex = item.OrderIndex
            });
        }

        db.TaskItems.Add(task);
        await db.SaveChangesAsync(ct);

        var assigneeName = await LoadUserDisplayNameAsync(task.AssigneeUserId, ct);
        var dto = WorkspaceDtoMapper.ToDto(task, projCheck.Value?.Title, projCheck.Value?.Color, assigneeName);
        return UseCaseResult<TaskItemDto>.Created($"/api/tasks/{task.Id}", dto);
    }

    public async Task<UseCaseResult<TaskItemDto>> UpdateTaskAsync(
        Guid ownerId,
        Guid taskId,
        TaskPatchCommand cmd,
        CancellationToken ct)
    {
        var task = await db.TaskItems
            .Include(t => t.ChecklistItems)
            .FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            return UseCaseResult<TaskItemDto>.NotFound("Task not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            task.WorkspaceId, ownerId, requireWrite: true, "Task not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<TaskItemDto>.PropagateError(perm);
        }

        if (cmd.HasTitle)
        {
            var titleCheck = WorkspaceValidation.ValidateRequiredTitle(cmd.Title, "Task title", WorkspaceValidation.MaxTaskTitleLength);
            if (!titleCheck.Succeeded)
            {
                return UseCaseResult<TaskItemDto>.BadRequest(titleCheck.ErrorMessage!);
            }
            task.Title = titleCheck.Value!;
        }

        if (cmd.HasDescription)
        {
            var descCheck = WorkspaceValidation.ValidateOptionalDescription(cmd.Description, "Task description", WorkspaceValidation.MaxTaskDescriptionLength);
            if (!descCheck.Succeeded)
            {
                return UseCaseResult<TaskItemDto>.BadRequest(descCheck.ErrorMessage!);
            }
            task.Description = descCheck.Value;
        }

        if (cmd.HasStatus)
        {
            if (string.IsNullOrWhiteSpace(cmd.Status) || !WorkspaceValidation.TryParseTaskStatus(cmd.Status, out var status))
            {
                return UseCaseResult<TaskItemDto>.BadRequest($"Invalid task status '{cmd.Status}'.");
            }
            task.Status = status;
        }

        if (cmd.HasPriority)
        {
            if (string.IsNullOrWhiteSpace(cmd.Priority) || !WorkspaceValidation.TryParseTaskPriority(cmd.Priority, out var priority))
            {
                return UseCaseResult<TaskItemDto>.BadRequest($"Invalid task priority '{cmd.Priority}'.");
            }
            task.Priority = priority;
        }

        if (cmd.HasProjectId)
        {
            var projCheck = await resolver.ValidateProjectReferenceAsync(ownerId, task.WorkspaceId, cmd.ProjectId, ct);
            if (!projCheck.IsSuccess)
            {
                return UseCaseResult<TaskItemDto>.PropagateError(projCheck);
            }
            task.ProjectId = projCheck.Value?.Id;
        }

        if (cmd.HasSourceNoteId)
        {
            var noteCheck = await resolver.ValidateNoteReferenceAsync(ownerId, task.WorkspaceId, cmd.SourceNoteId, ct);
            if (!noteCheck.IsSuccess)
            {
                return UseCaseResult<TaskItemDto>.PropagateError(noteCheck);
            }
            task.SourceNoteId = noteCheck.Value;
        }

        if (cmd.HasSourceDocumentCollectionId)
        {
            var docCheck = await resolver.ValidateDocumentReferenceAsync(ownerId, task.WorkspaceId, cmd.SourceDocumentCollectionId, ct);
            if (!docCheck.IsSuccess)
            {
                return UseCaseResult<TaskItemDto>.PropagateError(docCheck);
            }
            task.SourceDocumentCollectionId = docCheck.Value;
        }

        if (cmd.HasAssigneeUserId)
        {
            var assigneeCheck = await resolver.ValidateAssigneeMembershipAsync(task.WorkspaceId, cmd.AssigneeUserId, ct);
            if (!assigneeCheck.IsSuccess)
            {
                return UseCaseResult<TaskItemDto>.PropagateError(assigneeCheck);
            }
            task.AssigneeUserId = assigneeCheck.Value;
        }

        var nextDueAt = cmd.HasDueAt ? cmd.DueAt : task.DueAt;
        var nextScheduledStart = cmd.HasScheduledStartAt ? cmd.ScheduledStartAt : task.ScheduledStartAt;
        var nextScheduledEnd = cmd.HasScheduledEndAt ? cmd.ScheduledEndAt : task.ScheduledEndAt;
        var nextEstimatedMinutes = cmd.HasEstimatedMinutes ? cmd.EstimatedMinutes : task.EstimatedMinutes;
        var nextOrderIndex = cmd.HasOrderIndex ? (cmd.OrderIndex ?? -1) : task.OrderIndex;

        var scheduleCheck = WorkspaceValidation.ValidateTaskSchedule(
            nextDueAt,
            nextScheduledStart,
            nextScheduledEnd,
            nextEstimatedMinutes,
            nextOrderIndex);
        if (!scheduleCheck.Succeeded)
        {
            return UseCaseResult<TaskItemDto>.BadRequest(scheduleCheck.ErrorMessage!);
        }

        if (cmd.HasTags)
        {
            var tagsCheck = WorkspaceValidation.NormalizeTags(cmd.Tags);
            if (!tagsCheck.Succeeded)
            {
                return UseCaseResult<TaskItemDto>.BadRequest(tagsCheck.ErrorMessage!);
            }
            task.Tags = tagsCheck.Value!;
        }

        task.DueAt = scheduleCheck.Value.DueAtUtc;
        task.ScheduledStartAt = scheduleCheck.Value.ScheduledStartAtUtc;
        task.ScheduledEndAt = scheduleCheck.Value.ScheduledEndAtUtc;
        task.EstimatedMinutes = scheduleCheck.Value.EstimatedMinutes;
        task.OrderIndex = scheduleCheck.Value.OrderIndex;
        task.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);

        return UseCaseResult<TaskItemDto>.Ok(await MapWithProjectAsync(task, ct));
    }

    public async Task<UseCaseResult<object>> DeleteTaskAsync(
        Guid ownerId,
        Guid taskId,
        CancellationToken ct)
    {
        var task = await db.TaskItems
            .Include(t => t.ChecklistItems)
            .FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            return UseCaseResult<object>.NotFound("Task not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            task.WorkspaceId, ownerId, requireWrite: true, "Task not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<object>.PropagateError(perm);
        }

        if (!db.Database.IsRelational())
        {
            var events = await db.CalendarEvents.Where(e => e.TaskItemId == taskId).ToListAsync(ct);
            foreach (var e in events) e.TaskItemId = null;

            var facts = await db.KnowledgeFacts.Where(f => f.ConvertedTaskItemId == taskId).ToListAsync(ct);
            foreach (var f in facts) f.ConvertedTaskItemId = null;
        }

        db.TaskItems.Remove(task);
        await db.SaveChangesAsync(ct);
        return UseCaseResult<object>.Ok(new { id = taskId, deleted = true });
    }

    public async Task<UseCaseResult<TaskItemDto>> ReplaceChecklistsAsync(
        Guid ownerId,
        Guid taskId,
        IReadOnlyList<ChecklistItemReplaceInput> items,
        CancellationToken ct)
    {
        if (items.Count > MaxChecklistItemsPerTask)
        {
            return UseCaseResult<TaskItemDto>.BadRequest(
                $"No more than {MaxChecklistItemsPerTask} checklist items are allowed per task.");
        }

        var validated = new List<(string Title, bool IsDone, int OrderIndex)>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var titleCheck = WorkspaceValidation.ValidateRequiredTitle(
                item.Title,
                "Checklist item title",
                WorkspaceValidation.MaxChecklistTitleLength);
            if (!titleCheck.Succeeded)
            {
                return UseCaseResult<TaskItemDto>.BadRequest(titleCheck.ErrorMessage!);
            }

            var order = item.OrderIndex ?? i;
            if (order < 0)
            {
                return UseCaseResult<TaskItemDto>.BadRequest("Checklist item orderIndex cannot be negative.");
            }

            validated.Add((titleCheck.Value!, item.IsDone, order));
        }

        await using var tx = await DatabaseTransactionHelper.BeginTransactionIfRelationalAsync(db, ct);

        var task = await db.TaskItems
            .Include(t => t.ChecklistItems)
            .FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            return UseCaseResult<TaskItemDto>.NotFound("Task not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            task.WorkspaceId, ownerId, requireWrite: true, "Task not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<TaskItemDto>.PropagateError(perm);
        }

        if (task.ChecklistItems.Count > 0)
        {
            var existing = task.ChecklistItems.ToList();
            db.TaskChecklistItems.RemoveRange(existing);
            task.ChecklistItems.Clear();
        }

        foreach (var entry in validated)
        {
            var createdItem = new TaskChecklistItem
            {
                Id = Guid.NewGuid(),
                TaskItemId = task.Id,
                Title = entry.Title,
                IsDone = entry.IsDone,
                OrderIndex = entry.OrderIndex
            };
            db.TaskChecklistItems.Add(createdItem);
        }

        task.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        if (tx is not null)
        {
            await tx.CommitAsync(ct);
        }

        return UseCaseResult<TaskItemDto>.Ok(await MapWithProjectAsync(task, ct));
    }

    public async Task<UseCaseResult<TaskChecklistItemDto>> AddChecklistItemAsync(
        Guid ownerId,
        Guid taskId,
        UpsertChecklistItemRequest req,
        CancellationToken ct)
    {
        var task = await db.TaskItems
            .Include(t => t.ChecklistItems)
            .FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            return UseCaseResult<TaskChecklistItemDto>.NotFound("Task not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            task.WorkspaceId, ownerId, requireWrite: true, "Task not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<TaskChecklistItemDto>.PropagateError(perm);
        }

        if (task.ChecklistItems.Count >= MaxChecklistItemsPerTask)
        {
            return UseCaseResult<TaskChecklistItemDto>.BadRequest(
                $"No more than {MaxChecklistItemsPerTask} checklist items are allowed per task.");
        }

        var titleCheck = WorkspaceValidation.ValidateRequiredTitle(
            req.Title,
            "Checklist item title",
            WorkspaceValidation.MaxChecklistTitleLength);
        if (!titleCheck.Succeeded)
        {
            return UseCaseResult<TaskChecklistItemDto>.BadRequest(titleCheck.ErrorMessage!);
        }

        var nextOrder = req.OrderIndex ?? (task.ChecklistItems.Count == 0
            ? 0
            : task.ChecklistItems.Max(c => c.OrderIndex) + 1);
        if (nextOrder < 0)
        {
            return UseCaseResult<TaskChecklistItemDto>.BadRequest("Checklist item orderIndex cannot be negative.");
        }

        var item = new TaskChecklistItem
        {
            Id = Guid.NewGuid(),
            TaskItemId = task.Id,
            Title = titleCheck.Value!,
            IsDone = req.IsDone ?? false,
            OrderIndex = nextOrder
        };

        db.TaskChecklistItems.Add(item);
        task.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        var dto = WorkspaceDtoMapper.ToDto(item);
        return UseCaseResult<TaskChecklistItemDto>.Created($"/api/tasks/{task.Id}/checklists/{item.Id}", dto);
    }

    public async Task<UseCaseResult<TaskChecklistItemDto>> UpdateChecklistItemAsync(
        Guid ownerId,
        Guid taskId,
        Guid itemId,
        UpsertChecklistItemRequest req,
        CancellationToken ct)
    {
        var task = await db.TaskItems
            .FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            return UseCaseResult<TaskChecklistItemDto>.NotFound("Task not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            task.WorkspaceId, ownerId, requireWrite: true, "Task not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<TaskChecklistItemDto>.PropagateError(perm);
        }

        var item = await db.TaskChecklistItems
            .FirstOrDefaultAsync(c => c.Id == itemId && c.TaskItemId == taskId, ct);
        if (item is null)
        {
            return UseCaseResult<TaskChecklistItemDto>.NotFound("Checklist item not found.");
        }

        if (req.Title is not null)
        {
            var titleCheck = WorkspaceValidation.ValidateRequiredTitle(
                req.Title,
                "Checklist item title",
                WorkspaceValidation.MaxChecklistTitleLength);
            if (!titleCheck.Succeeded)
            {
                return UseCaseResult<TaskChecklistItemDto>.BadRequest(titleCheck.ErrorMessage!);
            }
            item.Title = titleCheck.Value!;
        }

        if (req.IsDone.HasValue)
        {
            item.IsDone = req.IsDone.Value;
        }

        if (req.OrderIndex.HasValue)
        {
            if (req.OrderIndex.Value < 0)
            {
                return UseCaseResult<TaskChecklistItemDto>.BadRequest("Checklist item orderIndex cannot be negative.");
            }
            item.OrderIndex = req.OrderIndex.Value;
        }

        task.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        return UseCaseResult<TaskChecklistItemDto>.Ok(WorkspaceDtoMapper.ToDto(item));
    }

    public async Task<UseCaseResult<object>> DeleteChecklistItemAsync(
        Guid ownerId,
        Guid taskId,
        Guid itemId,
        CancellationToken ct)
    {
        var task = await db.TaskItems
            .FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            return UseCaseResult<object>.NotFound("Task not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            task.WorkspaceId, ownerId, requireWrite: true, "Task not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<object>.PropagateError(perm);
        }

        var item = await db.TaskChecklistItems
            .FirstOrDefaultAsync(c => c.Id == itemId && c.TaskItemId == taskId, ct);
        if (item is null)
        {
            return UseCaseResult<object>.NotFound("Checklist item not found.");
        }

        db.TaskChecklistItems.Remove(item);
        task.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        return UseCaseResult<object>.Ok(new { id = itemId, taskId, deleted = true });
    }

    public async Task<UseCaseResult<TaskItemDto>> ConvertKnowledgeFactToTaskAsync(
        Guid ownerId,
        Guid factId,
        ConvertFactToTaskRequest? req,
        CancellationToken ct)
    {
        await using var tx = await DatabaseTransactionHelper.BeginTransactionIfRelationalAsync(db, ct);

        var fact = await db.KnowledgeFacts
            .FirstOrDefaultAsync(f => f.Id == factId, ct);
        if (fact is null)
        {
            return UseCaseResult<TaskItemDto>.NotFound("Knowledge fact not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            fact.WorkspaceId, ownerId, requireWrite: true, "Knowledge fact not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<TaskItemDto>.PropagateError(perm);
        }

        if (fact.ConvertedTaskItemId.HasValue)
        {
            var existingStillPresent = await db.TaskItems
                .AsNoTracking()
                .AnyAsync(t => t.Id == fact.ConvertedTaskItemId.Value, ct);
            if (existingStillPresent)
            {
                return UseCaseResult<TaskItemDto>.Conflict(new
                {
                    error = "This knowledge fact has already been converted to a task.",
                    errorCode = "FactAlreadyConverted",
                    taskItemId = fact.ConvertedTaskItemId.Value
                });
            }
        }

        var rawTitle = string.IsNullOrWhiteSpace(req?.Title) ? fact.FactKey : req!.Title!;
        var titleCheck = WorkspaceValidation.ValidateRequiredTitle(
            TextNormalizationHelpers.TruncateSurrogateSafe(rawTitle, WorkspaceValidation.MaxTaskTitleLength),
            "Task title",
            WorkspaceValidation.MaxTaskTitleLength);
        if (!titleCheck.Succeeded)
        {
            return UseCaseResult<TaskItemDto>.BadRequest(titleCheck.ErrorMessage!);
        }

        string? rawDescription = req?.Description;
        if (rawDescription is null)
        {
            rawDescription = string.IsNullOrWhiteSpace(fact.EvidenceQuote)
                ? fact.Summary
                : $"{fact.Summary}\n\nSource quote: \"{fact.EvidenceQuote}\"";
            rawDescription = TextNormalizationHelpers.TruncateSurrogateSafe(
                rawDescription,
                WorkspaceValidation.MaxTaskDescriptionLength);
        }

        var descCheck = WorkspaceValidation.ValidateOptionalDescription(
            rawDescription,
            "Task description",
            WorkspaceValidation.MaxTaskDescriptionLength);
        if (!descCheck.Succeeded)
        {
            return UseCaseResult<TaskItemDto>.BadRequest(descCheck.ErrorMessage!);
        }

        var priority = fact.FactType == KnowledgeFactType.ActionItem
            ? TaskPriority.High
            : TaskPriority.Medium;
        if (!string.IsNullOrWhiteSpace(req?.Priority))
        {
            if (!WorkspaceValidation.TryParseTaskPriority(req!.Priority, out priority))
            {
                return UseCaseResult<TaskItemDto>.BadRequest($"Invalid task priority '{req.Priority}'.");
            }
        }

        var scheduleCheck = WorkspaceValidation.ValidateTaskSchedule(
            req?.DueAt ?? fact.SuggestedDueDate,
            null,
            null,
            req?.EstimatedMinutes,
            orderIndex: 0);
        if (!scheduleCheck.Succeeded)
        {
            return UseCaseResult<TaskItemDto>.BadRequest(scheduleCheck.ErrorMessage!);
        }

        var projCheck = await resolver.ValidateProjectReferenceAsync(ownerId, fact.WorkspaceId, req?.ProjectId, ct);
        if (!projCheck.IsSuccess)
        {
            return UseCaseResult<TaskItemDto>.PropagateError(projCheck);
        }

        var assigneeCheck = await resolver.ValidateAssigneeMembershipAsync(fact.WorkspaceId, req?.AssigneeUserId, ct);
        if (!assigneeCheck.IsSuccess)
        {
            return UseCaseResult<TaskItemDto>.PropagateError(assigneeCheck);
        }

        var nextOrder = await GetNextOrderIndexAsync(fact.WorkspaceId, TaskItemStatus.Todo, ct);
        var now = DateTime.UtcNow;

        var task = new TaskItem
        {
            Id = Guid.NewGuid(),
            WorkspaceId = fact.WorkspaceId,
            OwnerId = ownerId,
            AssigneeUserId = assigneeCheck.Value,
            ProjectId = projCheck.Value?.Id,
            Title = titleCheck.Value!,
            Description = descCheck.Value,
            Status = TaskItemStatus.Todo,
            Priority = priority,
            DueAt = scheduleCheck.Value.DueAtUtc,
            EstimatedMinutes = scheduleCheck.Value.EstimatedMinutes,
            Tags = [fact.FactType.ToString()],
            SourceNoteId = fact.NoteId,
            SourceDocumentCollectionId = fact.DocumentCollectionId,
            SourceKnowledgeFactId = fact.Id,
            OrderIndex = nextOrder,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.TaskItems.Add(task);
        fact.ConvertedTaskItemId = task.Id;
        fact.Version += 1;
        fact.UpdatedAt = now;

        try
        {
            await db.SaveChangesAsync(ct);
            if (tx is not null)
            {
                await tx.CommitAsync(ct);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            return UseCaseResult<TaskItemDto>.Conflict(new
            {
                error = "Knowledge fact was modified concurrently.",
                errorCode = "FactConcurrencyConflict"
            });
        }

        var assigneeName = await LoadUserDisplayNameAsync(task.AssigneeUserId, ct);
        var dto = WorkspaceDtoMapper.ToDto(task, projCheck.Value?.Title, projCheck.Value?.Color, assigneeName);
        return UseCaseResult<TaskItemDto>.Created($"/api/tasks/{task.Id}", dto);
    }

    private async Task<int> GetNextOrderIndexAsync(
        Guid workspaceId,
        TaskItemStatus status,
        CancellationToken ct)
    {
        var maxOrder = await db.TaskItems
            .AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && t.Status == status)
            .Select(t => (int?)t.OrderIndex)
            .MaxAsync(ct);
        return maxOrder.HasValue ? maxOrder.Value + 1 : 0;
    }

    private async Task<TaskItemDto> MapWithProjectAsync(TaskItem task, CancellationToken ct)
    {
        var proj = task.ProjectId.HasValue
            ? await db.Projects
                .AsNoTracking()
                .Where(p => p.Id == task.ProjectId.Value)
                .Select(p => new { p.Title, p.Color })
                .FirstOrDefaultAsync(ct)
            : null;
        var assigneeName = await LoadUserDisplayNameAsync(task.AssigneeUserId, ct);
        return WorkspaceDtoMapper.ToDto(task, proj?.Title, proj?.Color, assigneeName);
    }

    private async Task<Dictionary<Guid, string>> LoadAssigneeDisplayNamesAsync(
        IEnumerable<TaskItem> tasks,
        CancellationToken ct)
    {
        var assigneeIds = tasks
            .Where(t => t.AssigneeUserId.HasValue)
            .Select(t => t.AssigneeUserId!.Value)
            .Distinct()
            .ToList();
        if (assigneeIds.Count == 0)
        {
            return [];
        }

        return await db.Users
            .AsNoTracking()
            .Where(u => assigneeIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName ?? u.Email ?? "User", ct);
    }

    private async Task<string?> LoadUserDisplayNameAsync(Guid? userId, CancellationToken ct)
    {
        if (!userId.HasValue)
        {
            return null;
        }

        var user = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId.Value)
            .Select(u => new { u.DisplayName, u.Email })
            .FirstOrDefaultAsync(ct);
        return user is null ? null : (user.DisplayName ?? user.Email ?? "User");
    }
}
