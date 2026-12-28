using Logonexus.Api.Application.Jobs;
using Logonexus.Api.Contracts;
using Logonexus.Api.Services;
using Logonexus.Core.Models;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Api.Endpoints;

internal static class JobEndpoints
{
    public static IEndpointRouteBuilder MapJobEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/documents/{id:guid}/jobs", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            JobQueryService jobService,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await jobService.GetJobsForDocumentAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapPost("/api/jobs", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            JobQueryService jobService,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var (root, jsonDoc, bodyErr) = await JobBudgetHelpers.ReadJsonObjectAsync(ctx.Request, allowEmptyBody: false, ct);
            if (bodyErr is not null) return bodyErr;

            using (jsonDoc)
            {
                if (JobBudgetHelpers.HasForbiddenClientAiOverride(root, out var forbiddenField))
                {
                    return Results.BadRequest(new
                    {
                        error = $"Client-supplied '{forbiddenField}' is not allowed. AI provider, model, and keys are managed exclusively by the server.",
                        errorCode = "ClientAiOverrideNotAllowed"
                    });
                }

                var rawJobType = JobBudgetHelpers.TryReadOptionalString(root, "jobType", out var jobTypeErr);
                if (jobTypeErr is not null) return Results.BadRequest(new { error = jobTypeErr });

                var isIndexEmbeddings = string.Equals(
                    rawJobType?.Trim(),
                    nameof(ProcessingJobType.IndexEmbeddings),
                    StringComparison.OrdinalIgnoreCase);

                Guid? documentCollectionId = null;
                if (!isIndexEmbeddings)
                {
                    if (!JobBudgetHelpers.TryReadRequiredGuid(root, "documentCollectionId", out var requiredDocId, out var docIdErr))
                        return Results.BadRequest(new { error = docIdErr });
                    documentCollectionId = requiredDocId;
                }
                else if (!WorkspaceJsonHelper.TryReadOptionalGuid(root, "documentCollectionId", out _, out documentCollectionId, out var optDocErr))
                {
                    return Results.BadRequest(new { error = optDocErr });
                }

                if (!WorkspaceJsonHelper.TryReadOptionalGuid(root, "workspaceId", out _, out var workspaceId, out var wsErr))
                    return Results.BadRequest(new { error = wsErr });

                if (!JobBudgetHelpers.TryParseCreateQuotaLimits(root, out var maxTotalTokens, out var maxRequests, out var hasCustomMaxTotalTokens, out var hasCustomMaxRequests, out var quotaErr))
                    return Results.BadRequest(new { error = quotaErr });

                var result = await jobService.CreateJobAsync(
                    user.Id,
                    new CreateProcessingJobCommand(documentCollectionId, rawJobType, maxTotalTokens, maxRequests, hasCustomMaxTotalTokens, hasCustomMaxRequests, workspaceId),
                    ct);

                return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
            }
        }).Accepts<CreateProcessingJobRequest>("application/json").RequireAuthorization().RequireRateLimiting("ai-ops");

        app.MapGet("/api/jobs", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            JobQueryService jobService,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            if (!WorkspaceJsonHelper.TryReadQueryGuid(ctx, "workspaceId", out var workspaceId, out var qErr))
            {
                return qErr!;
            }

            var result = await jobService.GetJobsForOwnerAsync(user.Id, ct, workspaceId);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/jobs/{id:guid}/status", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            JobQueryService jobService,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await jobService.GetJobStatusSnapshotAsync(user.Id, id, ct);
            if (!result.IsSuccess || result.Value is null)
                return EndpointBoundaryHelpers.ToHttpResult(result, ctx);

            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers.ETag = result.Value.ETag;

            if (JobBudgetHelpers.MatchesIfNoneMatch(ctx.Request.Headers, result.Value.ETag))
            {
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }

            return Results.Ok(result.Value.Payload);
        }).RequireAuthorization();

        app.MapGet("/api/jobs/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            JobQueryService jobService,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await jobService.GetJobDetailAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapPost("/api/jobs/{id:guid}/retry", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            JobTransitionService transitions,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var (root, jsonDoc, bodyErr) = await JobBudgetHelpers.ReadJsonObjectAsync(ctx.Request, allowEmptyBody: true, ct);
            if (bodyErr is not null) return bodyErr;

            using (jsonDoc)
            {
                if (jsonDoc is not null && JobBudgetHelpers.HasForbiddenClientAiOverride(root, out var forbiddenField))
                {
                    return Results.BadRequest(new
                    {
                        error = $"Client-supplied '{forbiddenField}' is not allowed. AI provider, model, and keys are managed exclusively by the server.",
                        errorCode = "ClientAiOverrideNotAllowed"
                    });
                }
            }

            var result = await transitions.RetryJobAsync(id, user.Id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization().RequireRateLimiting("ai-ops");

        app.MapPatch("/api/jobs/{id:guid}/budget", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            JobTransitionService transitions,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var (root, jsonDoc, bodyErr) = await JobBudgetHelpers.ReadJsonObjectAsync(ctx.Request, allowEmptyBody: false, ct);
            if (bodyErr is not null) return bodyErr;
            using (jsonDoc)
            {
                if (!JobBudgetHelpers.TryParseUpdateBudgetBody(
                        root,
                        out var maxTotalTokens,
                        out var maxRequests,
                        out var expectedBudgetRevision,
                        out var parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                var result = await transitions.UpdateJobBudgetAsync(id, user.Id, maxTotalTokens, maxRequests, expectedBudgetRevision, ct);
                return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
            }
        }).Accepts<UpdateJobBudgetRequest>("application/json").RequireAuthorization();

        app.MapPost("/api/jobs/{id:guid}/cancel", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            JobTransitionService transitions,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await transitions.CancelJobAsync(id, user.Id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        return app;
    }
}
