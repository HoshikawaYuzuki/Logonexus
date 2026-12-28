using Logonexus.Api.Application.Common;
using Logonexus.Api.Contracts;
using Logonexus.Api.Data;
using Logonexus.Core.Models;
using Logonexus.Module.Workspace.Services;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Application.Workspace;

internal sealed record ProjectPatchCommand(
    bool HasTitle,
    string? Title,
    bool HasDescription,
    string? Description,
    bool HasColor,
    string? Color,
    bool HasStatus,
    string? Status);

internal sealed class ProjectApplicationService(
    LogonexusDbContext db,
    WorkspaceResourceResolver resolver)
{
    public async Task<UseCaseResult<IReadOnlyList<ProjectDto>>> ListProjectsAsync(
        Guid ownerId,
        string? ownerDisplayName,
        Guid? workspaceId,
        string? statusFilter,
        CancellationToken ct)
    {
        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, workspaceId, ownerDisplayName, requireWrite: false, ct);
        if (!wsResult.IsSuccess)
        {
            return UseCaseResult<IReadOnlyList<ProjectDto>>.PropagateError(wsResult);
        }

        var query = db.Projects
            .AsNoTracking()
            .Where(p => p.WorkspaceId == wsResult.Value.WorkspaceId);

        if (!string.IsNullOrWhiteSpace(statusFilter))
        {
            if (!WorkspaceValidation.TryParseProjectStatus(statusFilter, out var parsedStatus))
            {
                return UseCaseResult<IReadOnlyList<ProjectDto>>.BadRequest($"Invalid project status '{statusFilter}'.");
            }
            query = query.Where(p => p.Status == parsedStatus);
        }

        var projects = await query
            .OrderBy(p => p.Status)
            .ThenBy(p => p.Title)
            .ThenBy(p => p.CreatedAt)
            .Select(p => new
            {
                Project = p,
                TaskCount = p.Tasks.Count(t => t.Status != TaskItemStatus.Archived),
                NoteCount = p.Notes.Count()
            })
            .ToListAsync(ct);

        return UseCaseResult<IReadOnlyList<ProjectDto>>.Ok(
            projects.Select(x => WorkspaceDtoMapper.ToDto(x.Project, x.TaskCount, x.NoteCount)).ToList());
    }

    public async Task<UseCaseResult<ProjectDto>> GetProjectAsync(
        Guid ownerId,
        Guid projectId,
        CancellationToken ct)
    {
        var row = await db.Projects
            .AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => new
            {
                Project = p,
                TaskCount = p.Tasks.Count(t => t.Status != TaskItemStatus.Archived),
                NoteCount = p.Notes.Count()
            })
            .FirstOrDefaultAsync(ct);

        if (row is null)
        {
            return UseCaseResult<ProjectDto>.NotFound("Project not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            row.Project.WorkspaceId, ownerId, requireWrite: false, "Project not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<ProjectDto>.PropagateError(perm);
        }

        return UseCaseResult<ProjectDto>.Ok(WorkspaceDtoMapper.ToDto(row.Project, row.TaskCount, row.NoteCount));
    }

    public async Task<UseCaseResult<ProjectDto>> CreateProjectAsync(
        Guid ownerId,
        string? ownerDisplayName,
        Guid? requestedWorkspaceId,
        string? title,
        string? description,
        string? color,
        string? statusRaw,
        CancellationToken ct)
    {
        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, requestedWorkspaceId, ownerDisplayName, requireWrite: true, ct);
        if (!wsResult.IsSuccess)
        {
            return UseCaseResult<ProjectDto>.PropagateError(wsResult);
        }

        var titleCheck = WorkspaceValidation.ValidateRequiredTitle(
            title,
            "Project title",
            WorkspaceValidation.MaxProjectTitleLength);
        if (!titleCheck.Succeeded)
        {
            return UseCaseResult<ProjectDto>.BadRequest(titleCheck.ErrorMessage!);
        }

        var descCheck = WorkspaceValidation.ValidateOptionalDescription(
            description,
            "Project description",
            WorkspaceValidation.MaxProjectDescriptionLength);
        if (!descCheck.Succeeded)
        {
            return UseCaseResult<ProjectDto>.BadRequest(descCheck.ErrorMessage!);
        }

        var colorCheck = WorkspaceValidation.ValidateProjectColor(color);
        if (!colorCheck.Succeeded)
        {
            return UseCaseResult<ProjectDto>.BadRequest(colorCheck.ErrorMessage!);
        }

        var status = ProjectStatus.Active;
        if (!string.IsNullOrWhiteSpace(statusRaw))
        {
            if (!WorkspaceValidation.TryParseProjectStatus(statusRaw, out status))
            {
                return UseCaseResult<ProjectDto>.BadRequest($"Invalid project status '{statusRaw}'.");
            }
        }

        var now = DateTime.UtcNow;
        var project = new Project
        {
            Id = Guid.NewGuid(),
            WorkspaceId = wsResult.Value.WorkspaceId,
            OwnerId = ownerId,
            Title = titleCheck.Value!,
            Description = descCheck.Value,
            Color = colorCheck.Value,
            Status = status,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.Projects.Add(project);
        await db.SaveChangesAsync(ct);

        var dto = WorkspaceDtoMapper.ToDto(project, 0, 0);
        return UseCaseResult<ProjectDto>.Created($"/api/projects/{project.Id}", dto);
    }

    public async Task<UseCaseResult<ProjectDto>> UpdateProjectAsync(
        Guid ownerId,
        Guid projectId,
        ProjectPatchCommand cmd,
        CancellationToken ct)
    {
        var project = await db.Projects
            .FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project is null)
        {
            return UseCaseResult<ProjectDto>.NotFound("Project not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            project.WorkspaceId, ownerId, requireWrite: true, "Project not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<ProjectDto>.PropagateError(perm);
        }

        if (cmd.HasTitle)
        {
            var titleCheck = WorkspaceValidation.ValidateRequiredTitle(
                cmd.Title,
                "Project title",
                WorkspaceValidation.MaxProjectTitleLength);
            if (!titleCheck.Succeeded)
            {
                return UseCaseResult<ProjectDto>.BadRequest(titleCheck.ErrorMessage!);
            }
            project.Title = titleCheck.Value!;
        }

        if (cmd.HasDescription)
        {
            var descCheck = WorkspaceValidation.ValidateOptionalDescription(
                cmd.Description,
                "Project description",
                WorkspaceValidation.MaxProjectDescriptionLength);
            if (!descCheck.Succeeded)
            {
                return UseCaseResult<ProjectDto>.BadRequest(descCheck.ErrorMessage!);
            }
            project.Description = descCheck.Value;
        }

        if (cmd.HasColor)
        {
            var colorCheck = WorkspaceValidation.ValidateProjectColor(cmd.Color);
            if (!colorCheck.Succeeded)
            {
                return UseCaseResult<ProjectDto>.BadRequest(colorCheck.ErrorMessage!);
            }
            project.Color = colorCheck.Value;
        }

        if (cmd.HasStatus)
        {
            if (string.IsNullOrWhiteSpace(cmd.Status) ||
                !WorkspaceValidation.TryParseProjectStatus(cmd.Status, out var parsedStatus))
            {
                return UseCaseResult<ProjectDto>.BadRequest($"Invalid project status '{cmd.Status}'.");
            }
            project.Status = parsedStatus;
        }

        project.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        var counts = await db.Projects
            .AsNoTracking()
            .Where(p => p.Id == project.Id)
            .Select(p => new
            {
                TaskCount = p.Tasks.Count(t => t.Status != TaskItemStatus.Archived),
                NoteCount = p.Notes.Count()
            })
            .FirstAsync(ct);

        return UseCaseResult<ProjectDto>.Ok(WorkspaceDtoMapper.ToDto(project, counts.TaskCount, counts.NoteCount));
    }

    public async Task<UseCaseResult<object>> DeleteProjectAsync(
        Guid ownerId,
        Guid projectId,
        CancellationToken ct)
    {
        var project = await db.Projects
            .FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project is null)
        {
            return UseCaseResult<object>.NotFound("Project not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            project.WorkspaceId, ownerId, requireWrite: true, "Project not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<object>.PropagateError(perm);
        }

        if (!db.Database.IsRelational())
        {
            // Keep EF InMemory behavior consistent with PostgreSQL ON DELETE SET NULL.
            var tasks = await db.TaskItems.Where(t => t.ProjectId == projectId).ToListAsync(ct);
            foreach (var t in tasks) t.ProjectId = null;
            var notes = await db.Notes.Where(n => n.ProjectId == projectId).ToListAsync(ct);
            foreach (var n in notes) n.ProjectId = null;
            var events = await db.CalendarEvents.Where(e => e.ProjectId == projectId).ToListAsync(ct);
            foreach (var e in events) e.ProjectId = null;
            var docs = await db.DocumentCollections.Where(d => d.ProjectId == projectId).ToListAsync(ct);
            foreach (var d in docs) d.ProjectId = null;
        }

        db.Projects.Remove(project);
        await db.SaveChangesAsync(ct);
        return UseCaseResult<object>.Ok(new { id = projectId, deleted = true });
    }
}
