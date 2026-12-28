using Logonexus.Api.Application.Common;
using Logonexus.Api.Contracts;
using Logonexus.Api.Data;
using Logonexus.Core.Models;
using Logonexus.Core.Services;
using Logonexus.Module.Workspace.Services;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Application.Workspace;

internal sealed record NotePatchCommand(
    bool HasTitle,
    string? Title,
    bool HasContent,
    string? Content,
    bool HasTags,
    IReadOnlyList<string>? Tags,
    bool HasProjectId,
    Guid? ProjectId,
    bool HasIsPinned,
    bool? IsPinned,
    DateTime? ExpectedUpdatedAt = null);

internal sealed class NoteApplicationService(
    LogonexusDbContext db,
    WorkspaceResourceResolver resolver)
{
    public async Task<UseCaseResult<IReadOnlyList<NoteDto>>> ListNotesAsync(
        Guid ownerId,
        string? ownerDisplayName,
        Guid? workspaceId,
        Guid? projectId,
        string? tagFilter,
        bool? pinnedFilter,
        string? searchQuery,
        CancellationToken ct)
    {
        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, workspaceId, ownerDisplayName, requireWrite: false, ct);
        if (!wsResult.IsSuccess)
        {
            return UseCaseResult<IReadOnlyList<NoteDto>>.PropagateError(wsResult);
        }

        var query = db.Notes
            .AsNoTracking()
            .Where(n => n.WorkspaceId == wsResult.Value.WorkspaceId);

        if (projectId.HasValue)
        {
            query = query.Where(n => n.ProjectId == projectId.Value);
        }

        if (pinnedFilter.HasValue)
        {
            query = query.Where(n => n.IsPinned == pinnedFilter.Value);
        }

        var notes = await query
            .OrderByDescending(n => n.IsPinned)
            .ThenByDescending(n => n.UpdatedAt)
            .ThenByDescending(n => n.CreatedAt)
            // List output and local Unicode-normalized filtering never use embedding payloads.
            .Select(n => new Note
            {
                Id = n.Id, WorkspaceId = n.WorkspaceId, OwnerId = n.OwnerId,
                ProjectId = n.ProjectId, Title = n.Title, Content = n.Content, Tags = n.Tags,
                IsPinned = n.IsPinned, CreatedAt = n.CreatedAt, UpdatedAt = n.UpdatedAt
            })
            .ToListAsync(ct);

        var normalizedTag = string.IsNullOrWhiteSpace(tagFilter) ? null : TextNormalizationHelpers.NormalizeKey(tagFilter);
        var normalizedQuery = WorkspaceValidation.NormalizeSearchQuery(searchQuery);
        var normalizedSearchKey = normalizedQuery is null ? null : TextNormalizationHelpers.NormalizeKey(normalizedQuery);

        if (normalizedTag is not null || normalizedSearchKey is not null)
        {
            notes = notes.Where(n =>
            {
                if (normalizedTag is not null && !n.Tags.Any(t => TextNormalizationHelpers.NormalizeKey(t) == normalizedTag))
                {
                    return false;
                }

                if (normalizedSearchKey is not null)
                {
                    var match = TextNormalizationHelpers.NormalizeKey(n.Title).Contains(normalizedSearchKey, StringComparison.Ordinal)
                        || TextNormalizationHelpers.NormalizeKey(n.Content).Contains(normalizedSearchKey, StringComparison.Ordinal)
                        || n.Tags.Any(t => TextNormalizationHelpers.NormalizeKey(t).Contains(normalizedSearchKey, StringComparison.Ordinal));
                    if (!match) return false;
                }

                return true;
            }).ToList();
        }

        var projectIds = notes.Where(n => n.ProjectId.HasValue).Select(n => n.ProjectId!.Value).Distinct().ToArray();
        var projectTitles = await db.Projects
            .AsNoTracking()
            .Where(p => p.WorkspaceId == wsResult.Value.WorkspaceId && projectIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Title })
            .ToDictionaryAsync(p => p.Id, p => p.Title, ct);

        return UseCaseResult<IReadOnlyList<NoteDto>>.Ok(
            notes.Select(n => WorkspaceDtoMapper.ToDto(
                n,
                n.ProjectId.HasValue && projectTitles.TryGetValue(n.ProjectId.Value, out var pt) ? pt : null))
            .ToList());
    }

    public async Task<UseCaseResult<NoteBrowserDto>> BrowseNotesAsync(Guid userId, string? displayName, Guid? workspaceId, Guid? selectedId, string? q, bool detail, int? limit, CancellationToken ct)
    {
        var access = await resolver.ResolveWorkspaceAccessAsync(userId, workspaceId, displayName, false, ct);
        if (!access.IsSuccess) return UseCaseResult<NoteBrowserDto>.PropagateError(access);
        var ws = access.Value.WorkspaceId;
        var query = db.Notes.AsNoTracking().Where(n => n.WorkspaceId == ws);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var key = TextNormalizationHelpers.NormalizeKey(WorkspaceValidation.NormalizeSearchQuery(q));
            // Stream only search fields. Do not retain every note body or repeat access checks.
            var matches = new List<Guid>();
            await foreach (var n in query.Select(n => new { n.Id, n.Title, n.Content, n.Tags }).AsAsyncEnumerable().WithCancellation(ct))
                if (TextNormalizationHelpers.NormalizeKey(n.Title).Contains(key, StringComparison.Ordinal)
                    || TextNormalizationHelpers.NormalizeKey(n.Content).Contains(key, StringComparison.Ordinal)
                    || n.Tags.Any(tag => TextNormalizationHelpers.NormalizeKey(tag).Contains(key, StringComparison.Ordinal)))
                    matches.Add(n.Id);
            query = query.Where(n => matches.Contains(n.Id));
        }
        var summaryQuery = from n in query
            join p in db.Projects.AsNoTracking().Where(p => p.WorkspaceId == ws) on n.ProjectId equals (Guid?)p.Id into projects
            from p in projects.DefaultIfEmpty()
            orderby n.IsPinned descending, n.UpdatedAt descending, n.CreatedAt descending
            select new NoteSummaryDto(n.Id,n.WorkspaceId,n.ProjectId,p == null ? null : p.Title,n.Title,n.Tags,n.IsPinned,n.CreatedAt,n.UpdatedAt);
        if (limit.HasValue) summaryQuery = summaryQuery.Take(Math.Clamp(limit.Value, 1, 200));
        var summaries = await summaryQuery.ToListAsync(ct);
        NoteDto? selected = null;
        var id = selectedId.HasValue && summaries.Any(n => n.Id == selectedId.Value) ? selectedId : summaries.FirstOrDefault()?.Id;
        if (detail && id.HasValue)
        {
            selected = await NoteDetails(ws, id.Value).FirstOrDefaultAsync(ct);
        }
        return UseCaseResult<NoteBrowserDto>.Ok(new(summaries,selected));
    }

    public async Task<UseCaseResult<NoteDto>> GetNoteAsync(
        Guid ownerId,
        Guid noteId,
        CancellationToken ct)
    {
        var ws = await db.Notes.AsNoTracking().Where(n => n.Id == noteId).Select(n => (Guid?)n.WorkspaceId).FirstOrDefaultAsync(ct);
        if (!ws.HasValue) return UseCaseResult<NoteDto>.NotFound("Note not found.");
        var permission = await resolver.EnsureWorkspacePermissionAsync(ws.Value, ownerId, false, "Note not found.", ct);
        if (!permission.IsSuccess) return UseCaseResult<NoteDto>.PropagateError(permission);
        var detail = await NoteDetails(ws.Value, noteId).FirstOrDefaultAsync(ct);
        return detail is null ? UseCaseResult<NoteDto>.NotFound("Note not found.") : UseCaseResult<NoteDto>.Ok(detail);
    }

    private IQueryable<NoteDto> NoteDetails(Guid workspaceId, Guid noteId) =>
        from n in db.Notes.AsNoTracking()
        where n.WorkspaceId == workspaceId && n.Id == noteId
        join p in db.Projects.AsNoTracking().Where(p => p.WorkspaceId == workspaceId) on n.ProjectId equals (Guid?)p.Id into projects
        from p in projects.DefaultIfEmpty()
        select new NoteDto(n.Id,n.WorkspaceId,n.ProjectId,p == null ? null : p.Title,n.Title,n.Content,n.Tags,n.IsPinned,n.CreatedAt,n.UpdatedAt);

    public async Task<UseCaseResult<NoteDto>> CreateNoteAsync(
        Guid ownerId,
        string? ownerDisplayName,
        Guid? requestedWorkspaceId,
        string? title,
        string? content,
        IReadOnlyList<string>? tags,
        Guid? projectId,
        bool isPinned,
        CancellationToken ct)
    {
        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, requestedWorkspaceId, ownerDisplayName, requireWrite: true, ct);
        if (!wsResult.IsSuccess)
        {
            return UseCaseResult<NoteDto>.PropagateError(wsResult);
        }

        var titleCheck = WorkspaceValidation.ValidateRequiredTitle(title, "Note title", WorkspaceValidation.MaxNoteTitleLength);
        if (!titleCheck.Succeeded)
        {
            return UseCaseResult<NoteDto>.BadRequest(titleCheck.ErrorMessage!);
        }

        var contentCheck = WorkspaceValidation.ValidateNoteContent(content);
        if (!contentCheck.Succeeded)
        {
            return UseCaseResult<NoteDto>.BadRequest(contentCheck.ErrorMessage!);
        }

        var tagsCheck = WorkspaceValidation.NormalizeTags(tags);
        if (!tagsCheck.Succeeded)
        {
            return UseCaseResult<NoteDto>.BadRequest(tagsCheck.ErrorMessage!);
        }

        var projCheck = await resolver.ValidateProjectReferenceAsync(ownerId, wsResult.Value.WorkspaceId, projectId, ct);
        if (!projCheck.IsSuccess)
        {
            return UseCaseResult<NoteDto>.PropagateError(projCheck);
        }

        var now = DatabaseTimestamp();
        var note = new Note
        {
            Id = Guid.NewGuid(),
            WorkspaceId = wsResult.Value.WorkspaceId,
            OwnerId = ownerId,
            ProjectId = projCheck.Value?.Id,
            Title = titleCheck.Value!,
            Content = contentCheck.Value!,
            Tags = tagsCheck.Value!,
            IsPinned = isPinned,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.Notes.Add(note);
        await db.SaveChangesAsync(ct);

        return UseCaseResult<NoteDto>.Created(
            $"/api/notes/{note.Id}",
            WorkspaceDtoMapper.ToDto(note, projCheck.Value?.Title));
    }

    public async Task<UseCaseResult<NoteDto>> UpdateNoteAsync(
        Guid ownerId,
        Guid noteId,
        NotePatchCommand cmd,
        CancellationToken ct)
    {
        var note = await db.Notes
            .FirstOrDefaultAsync(n => n.Id == noteId, ct);
        if (note is null)
        {
            return UseCaseResult<NoteDto>.NotFound("Note not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            note.WorkspaceId, ownerId, requireWrite: true, "Note not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<NoteDto>.PropagateError(perm);
        }

        if (cmd.ExpectedUpdatedAt is null || note.UpdatedAt != cmd.ExpectedUpdatedAt.Value)
            return UseCaseResult<NoteDto>.Conflict("This note changed. Reload it before saving.", "NoteVersionConflict");
        var revision = new NoteRevision { NoteId = note.Id, EditedByUserId = ownerId, Title = note.Title,
            Content = note.Content, TagsJson = System.Text.Json.JsonSerializer.Serialize(note.Tags),
            ProjectId = note.ProjectId, IsPinned = note.IsPinned, NoteUpdatedAt = note.UpdatedAt };

        if (cmd.HasTitle)
        {
            var titleCheck = WorkspaceValidation.ValidateRequiredTitle(cmd.Title, "Note title", WorkspaceValidation.MaxNoteTitleLength);
            if (!titleCheck.Succeeded)
            {
                return UseCaseResult<NoteDto>.BadRequest(titleCheck.ErrorMessage!);
            }
            if (!string.Equals(note.Title, titleCheck.Value, StringComparison.Ordinal))
            {
                note.Title = titleCheck.Value!;
                ClearNoteEmbedding(note);
            }
        }

        if (cmd.HasContent)
        {
            var contentCheck = WorkspaceValidation.ValidateNoteContent(cmd.Content);
            if (!contentCheck.Succeeded)
            {
                return UseCaseResult<NoteDto>.BadRequest(contentCheck.ErrorMessage!);
            }
            if (!string.Equals(note.Content, contentCheck.Value, StringComparison.Ordinal))
            {
                note.Content = contentCheck.Value!;
                ClearNoteEmbedding(note);
            }
        }

        if (cmd.HasTags)
        {
            var tagsCheck = WorkspaceValidation.NormalizeTags(cmd.Tags);
            if (!tagsCheck.Succeeded)
            {
                return UseCaseResult<NoteDto>.BadRequest(tagsCheck.ErrorMessage!);
            }
            note.Tags = tagsCheck.Value!;
        }

        if (cmd.HasProjectId)
        {
            var projCheck = await resolver.ValidateProjectReferenceAsync(ownerId, note.WorkspaceId, cmd.ProjectId, ct);
            if (!projCheck.IsSuccess)
            {
                return UseCaseResult<NoteDto>.PropagateError(projCheck);
            }
            note.ProjectId = projCheck.Value?.Id;
        }

        if (cmd.HasIsPinned)
        {
            if (!cmd.IsPinned.HasValue)
            {
                return UseCaseResult<NoteDto>.BadRequest("Note isPinned cannot be null.");
            }
            note.IsPinned = cmd.IsPinned.Value;
        }

        var updated = DatabaseTimestamp();
        note.UpdatedAt = updated > note.UpdatedAt ? updated : note.UpdatedAt.AddTicks(10);
        db.Set<NoteRevision>().Add(revision);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) {
            return UseCaseResult<NoteDto>.Conflict("This note changed. Reload it before saving.", "NoteVersionConflict");
        }

        string? projectTitle = null;
        if (note.ProjectId.HasValue)
        {
            projectTitle = await db.Projects
                .AsNoTracking()
                .Where(p => p.Id == note.ProjectId.Value && p.WorkspaceId == note.WorkspaceId)
                .Select(p => p.Title)
                .FirstOrDefaultAsync(ct);
        }

        return UseCaseResult<NoteDto>.Ok(WorkspaceDtoMapper.ToDto(note, projectTitle));
    }

    private static void ClearNoteEmbedding(Note note)
    {
        note.Embedding = null;
        note.EmbeddingModel = null;
        note.EmbeddingUpdatedAt = null;
    }

    public async Task<UseCaseResult<object>> DeleteNoteAsync(
        Guid ownerId,
        Guid noteId,
        CancellationToken ct)
    {
        var note = await db.Notes
            .FirstOrDefaultAsync(n => n.Id == noteId, ct);
        if (note is null)
        {
            return UseCaseResult<object>.NotFound("Note not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            note.WorkspaceId, ownerId, requireWrite: true, "Note not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<object>.PropagateError(perm);
        }

        if (!db.Database.IsRelational())
        {
            var entities = await db.KnowledgeEntities.Where(e => e.NoteId == noteId).ToListAsync(ct);
            foreach (var e in entities)
            {
                db.Entry(e).Property(x => x.NoteId).CurrentValue = null;
            }
            var facts = await db.KnowledgeFacts.Where(f => f.NoteId == noteId).ToListAsync(ct);
            foreach (var f in facts)
            {
                db.Entry(f).Property(x => x.NoteId).CurrentValue = null;
            }
        }

        db.Notes.Remove(note);
        await db.SaveChangesAsync(ct);
        return UseCaseResult<object>.Ok(new { id = noteId, deleted = true });
    }
    // PostgreSQL stores timestamps at microsecond precision. Return the same version that a subsequent read sees.
    private static DateTime DatabaseTimestamp()
    {
        var utc = DateTime.UtcNow;
        return utc.AddTicks(-(utc.Ticks % 10));
    }
}
