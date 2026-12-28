using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Data;
using Logonexus.Core.Models;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Endpoints;

internal static class NoteHistoryEndpoints
{
    private sealed record RestoreRequest(DateTime ExpectedUpdatedAt);
    public static void MapNoteHistoryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/notes/{id:guid}/history", async (Guid id, HttpContext ctx,
            UserManager<ApplicationUser> users, NoteApplicationService service, LogonexusDbContext db, CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            if (user is null) return Results.Unauthorized();
            var access = await service.GetNoteAsync(user.Id, id, ct);
            if (!access.IsSuccess) return EndpointBoundaryHelpers.ToHttpResult(access, ctx);
            var revisions = await db.Set<NoteRevision>().AsNoTracking().Where(r => r.NoteId == id)
                .OrderByDescending(r => r.SavedAt).Take(100).ToListAsync(ct);
            return Results.Ok(revisions.Select(r => new { r.Id, r.Title, r.Content, r.EditedByUserId, r.SavedAt, r.NoteUpdatedAt,
                Tags = System.Text.Json.JsonSerializer.Deserialize<List<string>>(r.TagsJson), r.IsPinned, r.ProjectId }));
        }).RequireAuthorization();

        app.MapPost("/api/notes/{id:guid}/history/{revisionId:guid}/restore", async (Guid id, Guid revisionId,
            RestoreRequest request, HttpContext ctx, IAntiforgery antiforgery, UserManager<ApplicationUser> users,
            NoteApplicationService service, LogonexusDbContext db, CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrf) return csrf;
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            if (user is null) return Results.Unauthorized();
            var access = await service.GetNoteAsync(user.Id, id, ct);
            if (!access.IsSuccess) return EndpointBoundaryHelpers.ToHttpResult(access, ctx);
            var revision = await db.Set<NoteRevision>().AsNoTracking().FirstOrDefaultAsync(r => r.NoteId == id && r.Id == revisionId, ct);
            if (revision is null) return Results.NotFound();
            var result = await service.UpdateNoteAsync(user.Id, id, new NotePatchCommand(true, revision.Title,
                true, revision.Content, true, System.Text.Json.JsonSerializer.Deserialize<List<string>>(revision.TagsJson),
                true, revision.ProjectId, true, revision.IsPinned, request.ExpectedUpdatedAt), ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();
    }
}
