using Logonexus.Api.Application.Common;
using Logonexus.Api.Contracts;
using Logonexus.Api.Data;
using Logonexus.Core.Models;
using Logonexus.Module.Workspace.Services;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Application.Workspace;

internal sealed class WorkspaceResourceResolver(
    LogonexusDbContext db,
    WorkspaceProvisioner provisioner,
    WorkspaceAccessService accessService)
{
    public const string ViewerDeniedErrorCode = "WorkspacePermissionDenied";
    public const string ViewerDeniedMessage = "Viewer role has read-only access to this workspace.";

    public async Task<UseCaseResult<Guid>> ResolveWorkspaceIdAsync(
        Guid userId,
        Guid? requestedWorkspaceId,
        string? ownerDisplayName,
        CancellationToken ct)
    {
        var res = await ResolveWorkspaceAccessAsync(userId, requestedWorkspaceId, ownerDisplayName, requireWrite: false, ct);
        return res.IsSuccess
            ? UseCaseResult<Guid>.Ok(res.Value.WorkspaceId)
            : UseCaseResult<Guid>.PropagateError(res);
    }

    public async Task<UseCaseResult<(Guid WorkspaceId, WorkspaceRole Role)>> ResolveWorkspaceAccessAsync(
        Guid userId,
        Guid? requestedWorkspaceId,
        string? ownerDisplayName,
        bool requireWrite,
        CancellationToken ct)
    {
        if (requestedWorkspaceId.HasValue)
        {
            if (requestedWorkspaceId.Value == Guid.Empty)
            {
                return UseCaseResult<(Guid WorkspaceId, WorkspaceRole Role)>.BadRequest("Invalid workspaceId.");
            }

            var role = await accessService.GetMemberRoleAsync(requestedWorkspaceId.Value, userId, ct);
            if (role is null)
            {
                return UseCaseResult<(Guid WorkspaceId, WorkspaceRole Role)>.NotFound("Workspace not found.");
            }

            if (requireWrite && role == WorkspaceRole.Viewer)
            {
                return UseCaseResult<(Guid WorkspaceId, WorkspaceRole Role)>.Forbidden(ViewerDeniedMessage, ViewerDeniedErrorCode);
            }

            return UseCaseResult<(Guid WorkspaceId, WorkspaceRole Role)>.Ok((requestedWorkspaceId.Value, role.Value));
        }

        var personal = await provisioner.EnsurePersonalWorkspaceAsync(userId, ownerDisplayName, ct);
        return UseCaseResult<(Guid WorkspaceId, WorkspaceRole Role)>.Ok((personal.Id, WorkspaceRole.Owner));
    }

    public async Task<UseCaseResult<WorkspaceRole>> EnsureWorkspacePermissionAsync(
        Guid workspaceId,
        Guid userId,
        bool requireWrite,
        string notFoundMessage,
        CancellationToken ct)
    {
        var role = await accessService.GetMemberRoleAsync(workspaceId, userId, ct);
        if (role is null)
        {
            return UseCaseResult<WorkspaceRole>.NotFound(notFoundMessage);
        }

        if (requireWrite && role == WorkspaceRole.Viewer)
        {
            return UseCaseResult<WorkspaceRole>.Forbidden(ViewerDeniedMessage, ViewerDeniedErrorCode);
        }

        return UseCaseResult<WorkspaceRole>.Ok(role.Value);
    }

    public async Task<UseCaseResult<Guid?>> ValidateAssigneeMembershipAsync(
        Guid workspaceId,
        Guid? assigneeUserId,
        CancellationToken ct)
    {
        if (!assigneeUserId.HasValue)
        {
            return UseCaseResult<Guid?>.Ok(null);
        }

        if (assigneeUserId.Value == Guid.Empty)
        {
            return UseCaseResult<Guid?>.BadRequest("Invalid assigneeUserId.");
        }

        var role = await accessService.GetMemberRoleAsync(workspaceId, assigneeUserId.Value, ct);
        if (role is null)
        {
            return UseCaseResult<Guid?>.BadRequest(
                "Assignee must be a member of the task's workspace.",
                errorCode: "AssigneeNotWorkspaceMember");
        }

        return UseCaseResult<Guid?>.Ok(assigneeUserId.Value);
    }

    public async Task<UseCaseResult<Project?>> ValidateProjectReferenceAsync(
        Guid userId,
        Guid workspaceId,
        Guid? projectId,
        CancellationToken ct)
    {
        if (!projectId.HasValue)
        {
            return UseCaseResult<Project?>.Ok(null);
        }

        var project = await db.Projects
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == projectId.Value, ct);
        if (project is null)
        {
            return UseCaseResult<Project?>.NotFound("Project not found.");
        }

        var role = await accessService.GetMemberRoleAsync(project.WorkspaceId, userId, ct);
        if (role is null)
        {
            return UseCaseResult<Project?>.NotFound("Project not found.");
        }

        if (project.WorkspaceId != workspaceId)
        {
            return UseCaseResult<Project?>.BadRequest("Project does not belong to the target workspace.");
        }

        return UseCaseResult<Project?>.Ok(project);
    }

    public async Task<UseCaseResult<TaskItem?>> ValidateTaskReferenceAsync(
        Guid userId,
        Guid workspaceId,
        Guid? taskItemId,
        CancellationToken ct)
    {
        if (!taskItemId.HasValue)
        {
            return UseCaseResult<TaskItem?>.Ok(null);
        }

        var task = await db.TaskItems
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == taskItemId.Value, ct);
        if (task is null)
        {
            return UseCaseResult<TaskItem?>.NotFound("Task not found.");
        }

        var role = await accessService.GetMemberRoleAsync(task.WorkspaceId, userId, ct);
        if (role is null)
        {
            return UseCaseResult<TaskItem?>.NotFound("Task not found.");
        }

        if (task.WorkspaceId != workspaceId)
        {
            return UseCaseResult<TaskItem?>.BadRequest("Task does not belong to the target workspace.");
        }

        return UseCaseResult<TaskItem?>.Ok(task);
    }

    public async Task<UseCaseResult<Guid?>> ValidateNoteReferenceAsync(
        Guid userId,
        Guid workspaceId,
        Guid? noteId,
        CancellationToken ct)
    {
        if (!noteId.HasValue)
        {
            return UseCaseResult<Guid?>.Ok(null);
        }

        var note = await db.Notes
            .AsNoTracking()
            .Where(n => n.Id == noteId.Value)
            .Select(n => new { n.Id, n.WorkspaceId })
            .FirstOrDefaultAsync(ct);
        if (note is null)
        {
            return UseCaseResult<Guid?>.NotFound("Source note not found.");
        }

        var role = await accessService.GetMemberRoleAsync(note.WorkspaceId, userId, ct);
        if (role is null)
        {
            return UseCaseResult<Guid?>.NotFound("Source note not found.");
        }

        if (note.WorkspaceId != workspaceId)
        {
            return UseCaseResult<Guid?>.BadRequest("Source note does not belong to the target workspace.");
        }

        return UseCaseResult<Guid?>.Ok(note.Id);
    }

    public async Task<UseCaseResult<Guid?>> ValidateDocumentReferenceAsync(
        Guid userId,
        Guid workspaceId,
        Guid? documentCollectionId,
        CancellationToken ct)
    {
        if (!documentCollectionId.HasValue)
        {
            return UseCaseResult<Guid?>.Ok(null);
        }

        var doc = await db.DocumentCollections
            .AsNoTracking()
            .Where(d => d.Id == documentCollectionId.Value)
            .Select(d => new { d.Id, d.WorkspaceId })
            .FirstOrDefaultAsync(ct);
        if (doc is null)
        {
            return UseCaseResult<Guid?>.NotFound("Source document collection not found.");
        }

        var role = await accessService.GetMemberRoleAsync(doc.WorkspaceId, userId, ct);
        if (role is null)
        {
            return UseCaseResult<Guid?>.NotFound("Source document collection not found.");
        }

        if (doc.WorkspaceId != workspaceId)
        {
            return UseCaseResult<Guid?>.BadRequest("Source document collection does not belong to the target workspace.");
        }

        return UseCaseResult<Guid?>.Ok(doc.Id);
    }
}

internal static class WorkspaceDtoMapper
{
    public static WorkspaceDto ToDto(
        Core.Models.Workspace w,
        WorkspaceRole myRole = WorkspaceRole.Owner,
        int memberCount = 1) => new(
        w.Id,
        w.OwnerId,
        w.Name,
        w.IsPersonal,
        w.CreatedAt,
        w.UpdatedAt,
        myRole.ToString(),
        memberCount);

    public static ProjectDto ToDto(Project p, int taskCount, int noteCount) => new(
        p.Id,
        p.WorkspaceId,
        p.Title,
        p.Description,
        p.Color,
        p.Status.ToString(),
        taskCount,
        noteCount,
        p.CreatedAt,
        p.UpdatedAt);

    public static TaskChecklistItemDto ToDto(TaskChecklistItem item) => new(
        item.Id,
        item.TaskItemId,
        item.Title,
        item.IsDone,
        item.OrderIndex);

    public static TaskItemDto ToDto(
        TaskItem t,
        string? projectTitle,
        string? projectColor,
        string? assigneeDisplayName = null) => new(
        t.Id,
        t.WorkspaceId,
        t.ProjectId,
        projectTitle,
        projectColor,
        t.Title,
        t.Description,
        t.Status.ToString(),
        t.Priority.ToString(),
        t.DueAt,
        t.ScheduledStartAt,
        t.ScheduledEndAt,
        t.EstimatedMinutes,
        t.Tags,
        t.SourceNoteId,
        t.SourceDocumentCollectionId,
        t.SourceKnowledgeFactId,
        t.OrderIndex,
        t.ChecklistItems
            .OrderBy(c => c.OrderIndex)
            .ThenBy(c => c.Id)
            .Select(ToDto)
            .ToList(),
        t.CreatedAt,
        t.UpdatedAt,
        t.AssigneeUserId,
        assigneeDisplayName);

    public static NoteDto ToDto(Note n, string? projectTitle) => new(
        n.Id,
        n.WorkspaceId,
        n.ProjectId,
        projectTitle,
        n.Title,
        n.Content,
        n.Tags,
        n.IsPinned,
        n.CreatedAt,
        n.UpdatedAt);

    public static CalendarEventDto ToDto(CalendarEvent e, string? projectTitle, string? projectColor) => new(
        e.Id,
        e.WorkspaceId,
        e.ProjectId,
        projectTitle,
        projectColor,
        e.TaskItemId,
        e.Title,
        e.Description,
        e.StartAt,
        e.EndAt,
        e.AllDay,
        e.CreatedAt,
        e.UpdatedAt, e.ParentEventId, e.RecurrenceSeriesId);
}
