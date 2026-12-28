using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Contracts;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Api.Endpoints;

internal static class ProjectEndpoints
{
    public static IEndpointRouteBuilder MapProjectEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/projects", async (
            HttpContext ctx,
            string? status,
            UserManager<ApplicationUser> userManager,
            ProjectApplicationService service,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            if (!WorkspaceJsonHelper.TryReadQueryGuid(ctx, "workspaceId", out var workspaceId, out var qErr))
                return qErr!;

            var result = await service.ListProjectsAsync(user.Id, user.DisplayName, workspaceId, status, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/projects/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            ProjectApplicationService service,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await service.GetProjectAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapPost("/api/projects", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            ProjectApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            string? title;
            string? description;
            string? color;
            string? status;
            Guid? workspaceId;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "title", out _, out title, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "description", out _, out description, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "color", out _, out color, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "status", out _, out status, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "workspaceId", out _, out workspaceId, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }
            }

            var result = await service.CreateProjectAsync(
                user!.Id, user.DisplayName, workspaceId, title, description, color, status, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<UpsertProjectRequest>("application/json").RequireAuthorization();

        app.MapMethods("/api/projects/{id:guid}", ["PUT", "PATCH"], async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            ProjectApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            ProjectPatchCommand cmd;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "title", out var hasTitle, out var title, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "description", out var hasDesc, out var desc, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "color", out var hasColor, out var color, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "status", out var hasStatus, out var status, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                cmd = new ProjectPatchCommand(hasTitle, title, hasDesc, desc, hasColor, color, hasStatus, status);
            }

            var result = await service.UpdateProjectAsync(user!.Id, id, cmd, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<UpsertProjectRequest>("application/json").RequireAuthorization();

        app.MapDelete("/api/projects/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            ProjectApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await service.DeleteProjectAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        return app;
    }
}
