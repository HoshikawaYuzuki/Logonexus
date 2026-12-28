using Logonexus.Api.Data;
using Logonexus.Core.Models;
using Logonexus.Module.Identity.Models;
using Logonexus.Module.Workspace.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Endpoints;

internal static class TaskCollaborationEndpoints
{
    internal sealed record CommentInput(string? Body, Guid[]? MentionUserIds);
    internal sealed record RepeatInput(int Count);
    internal sealed record ReadInput(Guid TaskItemId, string DeduplicationKey);
    internal sealed record SeenInput(string[]? DeduplicationKeys);

    private static List<UserNotification> GenerateNotifications(TaskItem task, Guid userId, DateTime now)
    {
        var result = new List<UserNotification>();
        if (task.Status == TaskItemStatus.Archived ||
            (task.AssigneeUserId != userId && (task.AssigneeUserId != null || task.OwnerId != userId))) return result;
        void Add(string kind, string key) => result.Add(new UserNotification
        {
            Id = task.Id, UserId = userId, TaskItemId = task.Id, Kind = kind,
            Message = task.Title, CreatedAt = task.UpdatedAt, DeduplicationKey = key
        });
        if (task.Status != TaskItemStatus.Done && task.DueAt is { } due && due <= now.AddHours(24))
            Add(due < now ? "Overdue" : "DueSoon",
                $"{(due < now ? "overdue" : "soon")}:{task.Id}:{due.Ticks}");
        if (task.AssigneeUserId == userId) Add("Assigned", $"assigned:{task.Id}:{task.CreatedAt:O}");
        return result;
    }

    private static async Task<List<UserNotification>> ListNotifications(
        LogonexusDbContext db, Guid userId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var accessible = db.Workspaces.Where(w => w.OwnerId == userId ||
            db.WorkspaceMembers.Any(m => m.WorkspaceId == w.Id && m.UserId == userId)).Select(w => w.Id);
        var tasks = await db.TaskItems.AsNoTracking().Where(t => accessible.Contains(t.WorkspaceId))
            .Where(t => t.AssigneeUserId == userId ||
            (t.AssigneeUserId == null && t.OwnerId == userId)).Where(t => t.Status != TaskItemStatus.Archived)
            .OrderByDescending(t => t.UpdatedAt).ThenBy(t => t.Id).Take(500).ToListAsync(ct);
        var generated = tasks.SelectMany(t => GenerateNotifications(t, userId, now)).ToList();
        var keys = generated.Select(x => x.DeduplicationKey).ToArray();
        var visible = db.Set<UserNotification>().AsNoTracking().Where(x => x.UserId == userId &&
            db.TaskItems.Any(t => t.Id == x.TaskItemId && accessible.Contains(t.WorkspaceId)));
        var markers = await visible.Where(x => keys.Contains(x.DeduplicationKey))
            .ToDictionaryAsync(x => x.DeduplicationKey, ct);
        foreach (var item in generated)
        {
            if (!markers.TryGetValue(item.DeduplicationKey, out var marker)) continue;
            item.ReadAt = marker.ReadAt;
            item.SeenAt = marker.SeenAt;
        }
        var mentions = await visible.Where(x => x.Kind == "Mention").OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id).Take(100).ToListAsync(ct);
        var combined = mentions.Concat(generated)
            .OrderByDescending(x => x.CreatedAt).ThenBy(x => x.DeduplicationKey, StringComparer.Ordinal).Take(100).ToList();
        return combined;
    }

    public static void MapTaskCollaboration(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/reminders", async (HttpContext ctx, UserManager<ApplicationUser> users, LogonexusDbContext db, CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            if (user is null) return Results.Unauthorized();
            var now = DateTime.UtcNow;
            var since = now.AddMinutes(-15);
            var until = now.AddMinutes(1);
            var accessible = db.Workspaces.Where(w => w.OwnerId == user.Id || db.WorkspaceMembers.Any(m => m.WorkspaceId == w.Id && m.UserId == user.Id)).Select(w => w.Id);
            var events = await db.CalendarEvents.AsNoTracking().Where(e => accessible.Contains(e.WorkspaceId) && !e.AllDay && e.StartAt >= since && e.StartAt <= until)
                .OrderBy(e => e.StartAt).Take(50).Select(e => new { id=e.Id, workspaceId=e.WorkspaceId, title=e.Title, at=e.StartAt, kind="event" }).ToListAsync(ct);
            var tasks = await db.TaskItems.AsNoTracking().Where(e => accessible.Contains(e.WorkspaceId) && (e.AssigneeUserId == user.Id || (e.AssigneeUserId == null && e.OwnerId == user.Id)) && e.Status != TaskItemStatus.Done && e.Status != TaskItemStatus.Archived && e.DueAt >= since && e.DueAt <= until)
                .OrderBy(e => e.DueAt).Take(50).Select(e => new { id=e.Id, workspaceId=e.WorkspaceId, title=e.Title, at=e.DueAt!.Value, kind="task" }).ToListAsync(ct);
            return Results.Ok(events.Concat(tasks).OrderBy(e=>e.at));
        }).RequireAuthorization();

        app.MapGet("/api/tasks/{id:guid}/comments", async (Guid id, HttpContext ctx, UserManager<ApplicationUser> users,
            LogonexusDbContext db, WorkspaceAccessService access, CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            if (user is null) return Results.Unauthorized();
            var task = await db.TaskItems.FindAsync([id], ct);
            if (task is null || !await access.CanAccessWorkspaceAsync(task.WorkspaceId, user.Id, ct)) return Results.NotFound();
            return Results.Ok(await db.Set<TaskComment>().AsNoTracking().Where(x => x.TaskItemId == id)
                .OrderByDescending(x => x.CreatedAt).Take(200).ToListAsync(ct));
        }).RequireAuthorization();

        app.MapPost("/api/tasks/{id:guid}/comments", async (Guid id, CommentInput input, HttpContext ctx,
            UserManager<ApplicationUser> users, IAntiforgery csrf, LogonexusDbContext db,
            WorkspaceAccessService access, CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            if (user is null) return Results.Unauthorized();
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, csrf) is { } error) return error;
            var task = await db.TaskItems.FindAsync([id], ct);
            if (task is null || !await access.CanAccessWorkspaceAsync(task.WorkspaceId, user.Id, ct)) return Results.NotFound();
            if (!await access.CanWriteWorkspaceAsync(task.WorkspaceId, user.Id, ct)) return Results.StatusCode(403);
            var body = input.Body?.Trim();
            var mentions = input.MentionUserIds?.Distinct().ToArray() ?? [];
            if (string.IsNullOrWhiteSpace(body) || body.Length > 4000 || mentions.Length > 30)
                return Results.BadRequest(new { error = "Comment must contain 1–4000 characters and at most 30 mentions." });
            foreach (var member in mentions)
                if (!await access.CanAccessWorkspaceAsync(task.WorkspaceId, member, ct))
                    return Results.BadRequest(new { error = "Mentioned user is not a workspace member." });
            var comment = new TaskComment { TaskItemId = id, AuthorId = user.Id, AuthorName = user.DisplayName, Body = body };
            db.Add(comment);
            foreach (var member in mentions.Where(x => x != user.Id))
                db.Add(new UserNotification { UserId = member, TaskItemId = id, Kind = "Mention",
                    Message = $"{user.DisplayName} mentioned you on {task.Title}"[..Math.Min(512, $"{user.DisplayName} mentioned you on {task.Title}".Length)],
                    DeduplicationKey = $"mention:{comment.Id}" });
            await db.SaveChangesAsync(ct);
            return Results.Ok(comment);
        }).RequireAuthorization().RequireRateLimiting("upload");

        app.MapPost("/api/tasks/{id:guid}/repeat", async (Guid id, RepeatInput input, HttpContext ctx,
            UserManager<ApplicationUser> users, IAntiforgery csrf, LogonexusDbContext db,
            WorkspaceAccessService access, CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            if (user is null) return Results.Unauthorized();
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, csrf) is { } error) return error;
            var task = await db.TaskItems.Include(x => x.ChecklistItems).SingleOrDefaultAsync(x => x.Id == id, ct);
            if (task is null || !await access.CanAccessWorkspaceAsync(task.WorkspaceId, user.Id, ct)) return Results.NotFound();
            if (!await access.CanWriteWorkspaceAsync(task.WorkspaceId, user.Id, ct)) return Results.StatusCode(403);
            if (input.Count is < 1 or > 52 || task.DueAt is null || task.DueAt > DateTime.MaxValue.AddDays(-7 * input.Count))
                return Results.BadRequest(new { error = "Set a due date and choose 1–52 weekly occurrences." });
            var ids = new List<Guid>();
            for (var i = 1; i <= input.Count; i++)
            {
                var copy = new TaskItem { OwnerId = user.Id, WorkspaceId = task.WorkspaceId, ProjectId = task.ProjectId,
                    Title = task.Title, Description = task.Description, Priority = task.Priority,
                    AssigneeUserId = task.AssigneeUserId, DueAt = task.DueAt.Value.AddDays(i * 7),
                    EstimatedMinutes = task.EstimatedMinutes, Tags = [..task.Tags],
                    ChecklistItems = task.ChecklistItems.Select(x => new TaskChecklistItem { Title = x.Title, OrderIndex = x.OrderIndex }).ToList() };
                db.Add(copy); ids.Add(copy.Id);
            }
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { createdTaskIds = ids });
        }).RequireAuthorization().RequireRateLimiting("upload");

        app.MapGet("/api/notifications", async (HttpContext ctx, UserManager<ApplicationUser> users,
            LogonexusDbContext db, CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            if (user is null) return Results.Unauthorized();
            var combined = await ListNotifications(db, user.Id, ct);
            var accessible = db.Workspaces.Where(w => w.OwnerId == user.Id ||
                db.WorkspaceMembers.Any(m => m.WorkspaceId == w.Id && m.UserId == user.Id)).Select(w => w.Id);
            var taskIds = combined.Select(x => x.TaskItemId).Distinct().ToArray();
            var workspaces = await db.TaskItems.Where(x => taskIds.Contains(x.Id) && accessible.Contains(x.WorkspaceId)).ToDictionaryAsync(x => x.Id, x => x.WorkspaceId, ct);
            return Results.Ok(combined.Where(x => workspaces.ContainsKey(x.TaskItemId)).Select(x => new { x.Id, x.TaskItemId, workspaceId = workspaces[x.TaskItemId],
                x.Kind, x.Message, x.CreatedAt, x.ReadAt, x.SeenAt, x.DeduplicationKey }));
        }).RequireAuthorization();

        app.MapPost("/api/notifications/seen", async (SeenInput input, HttpContext ctx,
            UserManager<ApplicationUser> users, IAntiforgery csrf, LogonexusDbContext db, CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            if (user is null) return Results.Unauthorized();
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, csrf) is { } error) return error;
            if (input.DeduplicationKeys is not { Length: <= 100 } ||
                input.DeduplicationKeys.Any(key => string.IsNullOrWhiteSpace(key) || key.Length > 128))
                return Results.BadRequest();
            var requested = input.DeduplicationKeys.ToHashSet(StringComparer.Ordinal);
            if (requested.Count == 0) return Results.NoContent();

            // Revalidate against the same visible list as GET. Unknown or stale keys
            // cannot acknowledge a future notification or another user's notification.
            var visible = await ListNotifications(db, user.Id, ct);
            var acknowledged = visible.Where(item => requested.Contains(item.DeduplicationKey)).ToList();
            if (acknowledged.Count == 0) return Results.NoContent();
            var keys = acknowledged.Select(item => item.DeduplicationKey).ToArray();
            var now = DateTime.UtcNow;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var existing = await db.Set<UserNotification>()
                    .Where(item => item.UserId == user.Id && keys.Contains(item.DeduplicationKey))
                    .ToDictionaryAsync(item => item.DeduplicationKey, ct);
                foreach (var item in acknowledged)
                {
                    if (existing.TryGetValue(item.DeduplicationKey, out var marker))
                        marker.SeenAt ??= now;
                    else
                        db.Add(new UserNotification
                        {
                            UserId = user.Id, TaskItemId = item.TaskItemId, Kind = "Read",
                            Message = item.Message[..Math.Min(512, item.Message.Length)],
                            DeduplicationKey = item.DeduplicationKey, SeenAt = now
                        });
                }
                try { await db.SaveChangesAsync(ct); return Results.NoContent(); }
                catch (DbUpdateException) when (attempt < 2)
                {
                    // A concurrent read/seen request may have inserted the unique marker.
                    db.ChangeTracker.Clear();
                }
                catch (DbUpdateException) { return Results.Conflict(); }
            }
            return Results.Conflict();
        }).RequireAuthorization().RequireRateLimiting("upload");

        app.MapPost("/api/notifications/read", async (ReadInput input, HttpContext ctx,
            UserManager<ApplicationUser> users, IAntiforgery csrf, LogonexusDbContext db,
            WorkspaceAccessService access, CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            if (user is null) return Results.Unauthorized();
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, csrf) is { } error) return error;
            var task = await db.TaskItems.FindAsync([input.TaskItemId], ct);
            if (task is null || !await access.CanAccessWorkspaceAsync(task.WorkspaceId, user.Id, ct)) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(input.DeduplicationKey) || input.DeduplicationKey.Length > 128) return Results.BadRequest();
            var now = DateTime.UtcNow;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var existing = await db.Set<UserNotification>().FirstOrDefaultAsync(
                    x => x.UserId == user.Id && x.DeduplicationKey == input.DeduplicationKey, ct);
                if (existing is not null && existing.TaskItemId != task.Id) return Results.BadRequest();
                if (existing is null && !GenerateNotifications(task, user.Id, now)
                        .Any(x => x.DeduplicationKey == input.DeduplicationKey))
                    return Results.BadRequest(new { error = "Unknown notification." });
                if (existing != null) existing.ReadAt ??= now;
                else db.Add(new UserNotification
                {
                    UserId = user.Id, TaskItemId = task.Id, Kind = "Read",
                    Message = task.Title[..Math.Min(512, task.Title.Length)],
                    DeduplicationKey = input.DeduplicationKey, ReadAt = now
                });
                try { await db.SaveChangesAsync(ct); return Results.NoContent(); }
                catch (DbUpdateException) when (attempt < 2) { db.ChangeTracker.Clear(); }
                catch (DbUpdateException) { return Results.Conflict(); }
            }
            return Results.Conflict();
        }).RequireAuthorization().RequireRateLimiting("upload");
    }
}
