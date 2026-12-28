using Logonexus.Api.Application.Assistant;
using Logonexus.Api.Services;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Api.Endpoints;

internal static class SearchEndpoints
{
    public static IEndpointRouteBuilder MapSearchEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/search", async (
            HttpContext ctx,
            string? q,
            string? scope,
            UserManager<ApplicationUser> userManager,
            WorkspaceSearchService searchService,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            if (!WorkspaceJsonHelper.TryReadQueryGuid(ctx, "workspaceId", out var workspaceId, out var err)
                || !WorkspaceJsonHelper.TryReadQueryBool(ctx, "semantic", out var semantic, out err)
                || !WorkspaceJsonHelper.TryReadQueryInt(ctx, "limit", out var limit, out err))
            {
                return err!;
            }

            var clientIp = ctx.Connection.RemoteIpAddress?.ToString();
            var result = await searchService.SearchAsync(
                user.Id,
                user.DisplayName,
                workspaceId,
                q,
                scope,
                semantic,
                limit,
                clientIp,
                ct);

            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        return app;
    }
}
