using System.Text.Json;
using Logonexus.Api.Application.Knowledge;
using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Contracts;
using Logonexus.Api.Services;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Api.Endpoints;

internal static class KnowledgeEndpoints
{
    public static IEndpointRouteBuilder MapKnowledgeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/knowledge/entities", async (
            HttpContext ctx,
            string? category,
            string? status,
            string? search,
            UserManager<ApplicationUser> userManager,
            KnowledgeApplicationService knowledge,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            if (!WorkspaceJsonHelper.TryReadQueryGuid(ctx, "documentCollectionId", out var docId, out var qErr)
                || !WorkspaceJsonHelper.TryReadQueryGuid(ctx, "workspaceId", out var workspaceId, out qErr))
            {
                return qErr!;
            }

            var result = await knowledge.ListEntitiesAsync(user.Id, docId, workspaceId, category, status, search, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/documents/{id:guid}/knowledge/entities", async (
            HttpContext ctx,
            Guid id,
            string? category,
            string? status,
            string? search,
            UserManager<ApplicationUser> userManager,
            KnowledgeApplicationService knowledge,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await knowledge.ListEntitiesAsync(user.Id, id, category, status, search, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapPost("/api/knowledge/entities", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            KnowledgeApplicationService knowledge,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
            await HandleCreateEntityAsync(ctx, null, userManager, knowledge, antiforgery, ct))
            .RequireAuthorization();

        app.MapPost("/api/documents/{id:guid}/knowledge/entities", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            KnowledgeApplicationService knowledge,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
            await HandleCreateEntityAsync(ctx, id, userManager, knowledge, antiforgery, ct))
            .RequireAuthorization();

        app.MapPut("/api/knowledge/entities/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            KnowledgeApplicationService knowledge,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalInt(root, "expectedVersion", out _, out var expectedVersion, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "canonicalName", out var hasName, out var canonicalName, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "category", out var hasCat, out var category, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalStringArray(root, "aliases", out var hasAliases, out var aliases, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "summary", out var hasSummary, out var summary, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "status", out var hasStatus, out var status, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "conflictDetails", out var hasConflict, out var conflictDetails, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalBool(root, "isLocked", out var hasLocked, out var isLocked, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "evidenceChunkId", out var hasChunkId, out var evidenceChunkId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "evidenceQuote", out var hasQuote, out var evidenceQuote, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                var cmd = new UpdateKnowledgeEntityCommand(
                    expectedVersion,
                    hasName, canonicalName,
                    hasCat, category,
                    hasAliases, aliases,
                    hasSummary, summary,
                    hasStatus, status,
                    hasConflict, conflictDetails,
                    hasLocked, isLocked,
                    hasChunkId, evidenceChunkId,
                    hasQuote, evidenceQuote);

                var result = await knowledge.UpdateEntityAsync(user!.Id, id, cmd, ct);
                return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
            }
        }).RequireAuthorization();

        app.MapDelete("/api/knowledge/entities/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            KnowledgeApplicationService knowledge,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await knowledge.DeleteEntityAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/knowledge/facts", async (
            HttpContext ctx,
            string? factType,
            string? status,
            UserManager<ApplicationUser> userManager,
            KnowledgeApplicationService knowledge,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            if (!WorkspaceJsonHelper.TryReadQueryGuid(ctx, "documentCollectionId", out var docId, out var qErr)
                || !WorkspaceJsonHelper.TryReadQueryGuid(ctx, "workspaceId", out var workspaceId, out qErr))
            {
                return qErr!;
            }

            var result = await knowledge.ListFactsAsync(user.Id, docId, workspaceId, factType, status, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/documents/{id:guid}/knowledge/facts", async (
            HttpContext ctx,
            Guid id,
            string? factType,
            string? status,
            UserManager<ApplicationUser> userManager,
            KnowledgeApplicationService knowledge,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await knowledge.ListFactsAsync(user.Id, id, factType, status, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapPost("/api/knowledge/facts", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            KnowledgeApplicationService knowledge,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
            await HandleCreateFactAsync(ctx, null, userManager, knowledge, antiforgery, ct))
            .RequireAuthorization();

        app.MapPost("/api/documents/{id:guid}/knowledge/facts", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            KnowledgeApplicationService knowledge,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
            await HandleCreateFactAsync(ctx, id, userManager, knowledge, antiforgery, ct))
            .RequireAuthorization();

        app.MapPut("/api/knowledge/facts/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            KnowledgeApplicationService knowledge,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalInt(root, "expectedVersion", out _, out var expectedVersion, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "factKey", out var hasKey, out var factKey, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "factType", out var hasType, out var factType, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "summary", out var hasSummary, out var summary, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "suggestedDueDate", out var hasDue, out var suggestedDueDate, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "status", out var hasStatus, out var status, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "conflictDetails", out var hasConflict, out var conflictDetails, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalBool(root, "isLocked", out var hasLocked, out var isLocked, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "evidenceChunkId", out var hasChunkId, out var evidenceChunkId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "evidenceQuote", out var hasQuote, out var evidenceQuote, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                var cmd = new UpdateKnowledgeFactCommand(
                    expectedVersion,
                    hasKey, factKey,
                    hasType, factType,
                    hasSummary, summary,
                    hasDue, suggestedDueDate,
                    hasStatus, status,
                    hasConflict, conflictDetails,
                    hasLocked, isLocked,
                    hasChunkId, evidenceChunkId,
                    hasQuote, evidenceQuote);

                var result = await knowledge.UpdateFactAsync(user!.Id, id, cmd, ct);
                return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
            }
        }).RequireAuthorization();

        app.MapDelete("/api/knowledge/facts/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            KnowledgeApplicationService knowledge,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await knowledge.DeleteFactAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapPost("/api/documents/{id:guid}/knowledge/extract", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            KnowledgeApplicationService knowledge,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var (root, jsonDoc, bodyErr) = await JobBudgetHelpers.ReadJsonObjectAsync(ctx.Request, allowEmptyBody: true, ct);
            if (bodyErr is not null) return bodyErr;

            ExtractKnowledgeWindowRequest? req = null;
            using (jsonDoc)
            {
                if (jsonDoc is not null)
                {
                    if (JobBudgetHelpers.HasForbiddenClientAiOverride(root, out var forbiddenField))
                    {
                        return Results.BadRequest(new
                        {
                            error = $"Client-supplied '{forbiddenField}' is not allowed. AI provider, model, and keys are managed exclusively by the server.",
                            errorCode = "ClientAiOverrideNotAllowed"
                        });
                    }

                    if (!TryParseExtractWindowRequest(root, out req, out var parseErr))
                    {
                        return Results.BadRequest(new { error = parseErr });
                    }
                }
            }

            var result = await knowledge.ExtractForDocumentAsync(user.Id, id, req, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<ExtractKnowledgeWindowRequest>("application/json").RequireAuthorization().RequireRateLimiting("ai-ops");

        app.MapPost("/api/knowledge/facts/{factId:guid}/convert-to-task", async (
            HttpContext ctx,
            Guid factId,
            UserManager<ApplicationUser> userManager,
            TaskApplicationService tasks,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: true, ct);
            if (err is not null) return err;

            ConvertFactToTaskRequest? req = null;
            using (jsonDoc)
            {
                if (jsonDoc is not null)
                {
                    if (!WorkspaceJsonHelper.TryReadOptionalString(root, "title", out _, out var title, out var parseErr)
                        || !WorkspaceJsonHelper.TryReadOptionalString(root, "description", out _, out var desc, out parseErr)
                        || !WorkspaceJsonHelper.TryReadOptionalString(root, "priority", out _, out var priority, out parseErr)
                        || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "projectId", out _, out var projectId, out parseErr)
                        || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "dueAt", out _, out var dueAt, out parseErr)
                        || !WorkspaceJsonHelper.TryReadOptionalInt(root, "estimatedMinutes", out _, out var estMinutes, out parseErr)
                        || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "assigneeUserId", out _, out var assigneeUserId, out parseErr))
                    {
                        return Results.BadRequest(new { error = parseErr });
                    }

                    req = new ConvertFactToTaskRequest(title, desc, priority, projectId, dueAt, estMinutes, assigneeUserId);
                }
            }

            var result = await tasks.ConvertKnowledgeFactToTaskAsync(user!.Id, factId, req, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<ConvertFactToTaskRequest>("application/json").RequireAuthorization();

        return app;
    }

    private static async Task<IResult> HandleCreateEntityAsync(
        HttpContext ctx,
        Guid? routeDocumentCollectionId,
        UserManager<ApplicationUser> userManager,
        KnowledgeApplicationService knowledge,
        IAntiforgery antiforgery,
        CancellationToken ct)
    {
        var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
            ctx, antiforgery, userManager, allowEmptyBody: false, ct);
        if (err is not null) return err;

        using (jsonDoc)
        {
            if (!WorkspaceJsonHelper.TryReadOptionalGuid(root, "documentCollectionId", out _, out var bodyDocId, out var parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "workspaceId", out _, out var workspaceId, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalString(root, "canonicalName", out _, out var canonicalName, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalString(root, "category", out _, out var category, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalStringArray(root, "aliases", out _, out var aliases, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalString(root, "summary", out _, out var summary, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalString(root, "status", out _, out var status, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalBool(root, "isLocked", out _, out var isLocked, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "evidenceChunkId", out _, out var evidenceChunkId, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalString(root, "evidenceQuote", out _, out var evidenceQuote, out parseErr))
            {
                return Results.BadRequest(new { error = parseErr });
            }

            var cmd = new CreateKnowledgeEntityCommand(
                routeDocumentCollectionId ?? bodyDocId,
                workspaceId,
                canonicalName ?? string.Empty,
                category,
                aliases,
                summary,
                status,
                isLocked,
                evidenceChunkId,
                evidenceQuote);

            var result = await knowledge.CreateEntityAsync(user!.Id, cmd, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }
    }

    private static async Task<IResult> HandleCreateFactAsync(
        HttpContext ctx,
        Guid? routeDocumentCollectionId,
        UserManager<ApplicationUser> userManager,
        KnowledgeApplicationService knowledge,
        IAntiforgery antiforgery,
        CancellationToken ct)
    {
        var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
            ctx, antiforgery, userManager, allowEmptyBody: false, ct);
        if (err is not null) return err;

        using (jsonDoc)
        {
            if (!WorkspaceJsonHelper.TryReadOptionalGuid(root, "documentCollectionId", out _, out var bodyDocId, out var parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "workspaceId", out _, out var workspaceId, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalString(root, "factKey", out _, out var factKey, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalString(root, "factType", out _, out var factType, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalString(root, "summary", out _, out var summary, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "suggestedDueDate", out _, out var suggestedDueDate, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalString(root, "status", out _, out var status, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalBool(root, "isLocked", out _, out var isLocked, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "evidenceChunkId", out _, out var evidenceChunkId, out parseErr)
                || !WorkspaceJsonHelper.TryReadOptionalString(root, "evidenceQuote", out _, out var evidenceQuote, out parseErr))
            {
                return Results.BadRequest(new { error = parseErr });
            }

            var cmd = new CreateKnowledgeFactCommand(
                routeDocumentCollectionId ?? bodyDocId,
                workspaceId,
                factKey ?? string.Empty,
                factType,
                summary ?? string.Empty,
                suggestedDueDate,
                status,
                isLocked,
                evidenceChunkId,
                evidenceQuote);

            var result = await knowledge.CreateFactAsync(user!.Id, cmd, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }
    }

    private static bool TryParseExtractWindowRequest(
        JsonElement root,
        out ExtractKnowledgeWindowRequest? request,
        out string? error)
    {
        request = null;
        error = null;

        if (!TryReadOptionalInt(root, "startOrder", out var startOrder, out error)
            || !TryReadOptionalInt(root, "endOrder", out var endOrder, out error))
        {
            return false;
        }

        List<Guid>? chunkIds = null;
        if (JobBudgetHelpers.TryGetPropertyIgnoreCase(root, "chunkIds", out var chunkIdsProp)
            && chunkIdsProp.ValueKind != JsonValueKind.Null)
        {
            if (chunkIdsProp.ValueKind != JsonValueKind.Array)
            {
                error = "'chunkIds' must be an array of GUIDs.";
                return false;
            }

            chunkIds = [];
            foreach (var elem in chunkIdsProp.EnumerateArray())
            {
                if (elem.ValueKind != JsonValueKind.String || !Guid.TryParse(elem.GetString(), out var parsedId))
                {
                    error = "Each element in 'chunkIds' must be a valid GUID string.";
                    return false;
                }
                chunkIds.Add(parsedId);
            }
        }

        request = new ExtractKnowledgeWindowRequest(startOrder, endOrder, chunkIds);
        return true;
    }

    private static bool TryReadOptionalInt(JsonElement root, string name, out int? value, out string? error)
    {
        value = null;
        error = null;
        if (!JobBudgetHelpers.TryGetPropertyIgnoreCase(root, name, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var parsed))
        {
            error = $"'{name}' must be an integer.";
            return false;
        }

        value = parsed;
        return true;
    }
}
