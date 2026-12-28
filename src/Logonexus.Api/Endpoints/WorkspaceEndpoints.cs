using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Contracts;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Api.Endpoints;

internal static class WorkspaceEndpoints
{
    public static IEndpointRouteBuilder MapWorkspaceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/workspaces", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            WorkspaceApplicationService service,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var items = await service.ListWorkspacesAsync(user.Id, user.DisplayName, ct);
            return Results.Ok(items);
        }).RequireAuthorization();

        app.MapPost("/api/workspaces", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            WorkspaceApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            string? name;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "name", out _, out name, out var parseErr))
                    return Results.BadRequest(new { error = parseErr });
            }

            var result = await service.CreateWorkspaceAsync(user!.Id, name, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<CreateWorkspaceRequest>("application/json").RequireAuthorization();

        app.MapPatch("/api/workspaces/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            WorkspaceApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            string? name;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "name", out _, out name, out var parseErr))
                    return Results.BadRequest(new { error = parseErr });
            }

            var result = await service.UpdateWorkspaceAsync(user!.Id, id, name, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<UpdateWorkspaceRequest>("application/json").RequireAuthorization();

        app.MapDelete("/api/workspaces/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            WorkspaceApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await service.DeleteWorkspaceAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/workspaces/{id:guid}/member-candidates", async (
            HttpContext ctx, Guid id, string? q, UserManager<ApplicationUser> userManager,
            WorkspaceApplicationService service, CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();
            return EndpointBoundaryHelpers.ToHttpResult(await service.SearchMemberCandidatesAsync(user.Id, id, q, ct), ctx);
        }).RequireAuthorization().RequireRateLimiting("member-search");
        app.MapGet("/api/workspaces/{id:guid}/presence", async (
            HttpContext ctx, Guid id, UserManager<ApplicationUser> userManager,
            WorkspaceApplicationService service, CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();
            return EndpointBoundaryHelpers.ToHttpResult(await service.GetPresenceAsync(user.Id, id, false, ct), ctx);
        }).RequireAuthorization();
        app.MapPost("/api/workspaces/{id:guid}/presence", async (
            HttpContext ctx, Guid id, UserManager<ApplicationUser> userManager,
            WorkspaceApplicationService service, IAntiforgery antiforgery, CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();
            return EndpointBoundaryHelpers.ToHttpResult(await service.GetPresenceAsync(user.Id, id, true, ct), ctx);
        }).RequireAuthorization();
        app.MapGet("/api/workspaces/{id:guid}/members", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            WorkspaceApplicationService service,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await service.ListMembersAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapPost("/api/workspaces/{id:guid}/members", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            WorkspaceApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            string? email;
            string? role;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "email", out _, out email, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "role", out _, out role, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }
            }

            var result = await service.InviteMemberAsync(user!.Id, id, email, role, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<InviteWorkspaceMemberRequest>("application/json").RequireAuthorization().RequireRateLimiting("ai-ops");

        app.MapPatch("/api/workspaces/{id:guid}/members/{memberUserId:guid}", async (
            HttpContext ctx,
            Guid id,
            Guid memberUserId,
            UserManager<ApplicationUser> userManager,
            WorkspaceApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            string? role;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "role", out _, out role, out var parseErr))
                    return Results.BadRequest(new { error = parseErr });
            }

            var result = await service.UpdateMemberRoleAsync(user!.Id, id, memberUserId, role, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<UpdateWorkspaceMemberRoleRequest>("application/json").RequireAuthorization();

        app.MapDelete("/api/workspaces/{id:guid}/members/{memberUserId:guid}", async (
            HttpContext ctx,
            Guid id,
            Guid memberUserId,
            UserManager<ApplicationUser> userManager,
            WorkspaceApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await service.RemoveMemberAsync(user.Id, id, memberUserId, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/workspaces/{id:guid}/quota", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            WorkspaceApplicationService service,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await service.GetWorkspaceQuotaAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapPatch("/api/workspaces/{id:guid}/quota", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            WorkspaceApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            int? dailyRequestsLimit;
            int? dailyTokensLimit;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalInt(root, "dailyRequestsLimit", out var hasReq, out dailyRequestsLimit, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalInt(root, "dailyTokensLimit", out var hasTok, out dailyTokensLimit, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                if (!hasReq || !dailyRequestsLimit.HasValue || !hasTok || !dailyTokensLimit.HasValue)
                {
                    return Results.BadRequest(new { error = "Both 'dailyRequestsLimit' and 'dailyTokensLimit' integers are required." });
                }
            }

            var result = await service.UpdateWorkspaceQuotaAsync(
                user!.Id,
                id,
                dailyRequestsLimit.Value,
                dailyTokensLimit.Value,
                ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<UpdateWorkspaceQuotaRequest>("application/json").RequireAuthorization();

        return app;
    }
}
