using Logonexus.Core.Interfaces;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Api.Endpoints;

internal static class AssistantQuotaEndpoints
{
    public static IEndpointRouteBuilder MapAssistantQuotaEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/assistant/quota", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            IAiUsageQuotaService quotaService,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var snapshot = await quotaService.GetQuotaSnapshotAsync(user.Id, ct);
            return Results.Ok(new
            {
                usageDateUtc = snapshot.UsageDateUtc.ToString("yyyy-MM-dd"),
                dailyRequestsUsed = snapshot.DailyRequestsUsed,
                dailyRequestsLimit = snapshot.DailyRequestsLimit,
                dailyTokensUsed = snapshot.DailyTokensUsed,
                dailyTokensLimit = snapshot.DailyTokensLimit,
                maxActiveJobsPerUser = snapshot.MaxActiveJobsPerUser,
                activeJobsCount = snapshot.ActiveJobsCount,
                aiServiceEnabled = snapshot.AiServiceEnabled,
                isAiAccessEnabled = snapshot.IsAiAccessEnabled
            });
        }).RequireAuthorization();

        return app;
    }
}
