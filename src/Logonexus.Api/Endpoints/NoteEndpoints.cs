using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Contracts;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Api.Endpoints;

internal static class NoteEndpoints
{
    public static IEndpointRouteBuilder MapNoteEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/notes", async (
            HttpContext ctx,
            string? tag,
            string? q,
            UserManager<ApplicationUser> userManager,
            NoteApplicationService service,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            if (!WorkspaceJsonHelper.TryReadQueryGuid(ctx, "workspaceId", out var workspaceId, out var qErr)
                || !WorkspaceJsonHelper.TryReadQueryGuid(ctx, "projectId", out var projectId, out qErr)
                || !WorkspaceJsonHelper.TryReadQueryBool(ctx, "pinned", out var pinned, out qErr))
            {
                return qErr!;
            }

            var result = await service.ListNotesAsync(user.Id, user.DisplayName, workspaceId, projectId, tag, pinned, q, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/notes/browser", async (HttpContext ctx, Guid? selectedId, string? q, bool? detail, int? limit, UserManager<ApplicationUser> users, NoteApplicationService service, CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, users);
            if (user is null) return Results.Unauthorized();
            if (!WorkspaceJsonHelper.TryReadQueryGuid(ctx, "workspaceId", out var ws, out var err)) return err!;
            return EndpointBoundaryHelpers.ToHttpResult(await service.BrowseNotesAsync(user.Id,user.DisplayName,ws,selectedId,q,detail ?? true,limit,ct),ctx);
        }).RequireAuthorization();

        app.MapGet("/api/notes/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            NoteApplicationService service,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await service.GetNoteAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapPost("/api/notes", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            NoteApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            string? title;
            string? content;
            IReadOnlyList<string>? tags;
            Guid? projectId;
            Guid? workspaceId;
            bool? isPinned;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "title", out _, out title, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "content", out _, out content, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalStringArray(root, "tags", out _, out tags, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "projectId", out _, out projectId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "workspaceId", out _, out workspaceId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalBool(root, "isPinned", out _, out isPinned, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }
            }

            var result = await service.CreateNoteAsync(
                user!.Id, user.DisplayName, workspaceId, title, content, tags, projectId, isPinned ?? false, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<UpsertNoteRequest>("application/json").RequireAuthorization();

        app.MapMethods("/api/notes/{id:guid}", ["PUT", "PATCH"], async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            NoteApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            NotePatchCommand cmd;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "title", out var hasTitle, out var title, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "content", out var hasContent, out var content, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalStringArray(root, "tags", out var hasTags, out var tags, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "projectId", out var hasProj, out var projId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalBool(root, "isPinned", out var hasPinned, out var isPinned, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                DateTime? expectedUpdatedAt = null;
                if (root.TryGetProperty("expectedUpdatedAt", out var version) && (version.ValueKind != System.Text.Json.JsonValueKind.String || !version.TryGetDateTime(out _)))
                    return Results.BadRequest(new { error = "expectedUpdatedAt is required." });
                if (root.TryGetProperty("expectedUpdatedAt", out version)) expectedUpdatedAt = version.GetDateTime();
                cmd = new NotePatchCommand(hasTitle, title, hasContent, content, hasTags, tags, hasProj, projId, hasPinned, isPinned, expectedUpdatedAt);
            }

            var result = await service.UpdateNoteAsync(user!.Id, id, cmd, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<UpsertNoteRequest>("application/json").RequireAuthorization();

        app.MapDelete("/api/notes/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            NoteApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await service.DeleteNoteAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapNoteHistoryEndpoints();
        return app;
    }
}
