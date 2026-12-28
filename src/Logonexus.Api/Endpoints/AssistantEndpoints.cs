using System.Text.Json;
using Logonexus.Api.Application.Assistant;
using Logonexus.Api.Contracts;
using Logonexus.Api.Services;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Api.Endpoints;

internal static class AssistantEndpoints
{
    public static IEndpointRouteBuilder MapAssistantEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/assistant/plan-schedule", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            AssistantApplicationService assistant,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: true, ct);
            if (err is not null) return err;

            PlanScheduleRequest req = new();
            using (jsonDoc)
            {
                if (jsonDoc is not null)
                {
                    if (JobBudgetHelpers.HasForbiddenClientAiOverride(root, out var forbiddenField))
                    {
                        return CreateOverrideForbiddenResult(forbiddenField!);
                    }

                    if (!WorkspaceJsonHelper.TryReadOptionalGuid(root, "workspaceId", out _, out var workspaceId, out var parseErr)
                        || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "dateFrom", out _, out var dateFrom, out parseErr)
                        || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "dateTo", out _, out var dateTo, out parseErr)
                        || !WorkspaceJsonHelper.TryReadOptionalString(root, "workHoursStart", out _, out var workStart, out parseErr)
                        || !WorkspaceJsonHelper.TryReadOptionalString(root, "workHoursEnd", out _, out var workEnd, out parseErr))
                    {
                        return Results.BadRequest(new { error = parseErr });
                    }

                    req = new PlanScheduleRequest(workspaceId, dateFrom, dateTo, workStart, workEnd);
                }
            }

            var clientIp = ctx.Connection.RemoteIpAddress?.ToString();
            var result = await assistant.PlanScheduleAsync(user!.Id, user.DisplayName, req, clientIp, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<PlanScheduleRequest>("application/json").RequireAuthorization().RequireRateLimiting("ai-ops");

        app.MapPost("/api/assistant/plan-schedule/apply", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            AssistantApplicationService assistant,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            ApplyScheduleRequest req;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalGuid(root, "workspaceId", out _, out var workspaceId, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalBool(root, "createCalendarEvents", out _, out var createEvents, out parseErr)
                    || !TryReadApplyBlocks(root, out var blocks, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                req = new ApplyScheduleRequest(workspaceId, createEvents ?? false, blocks);
            }

            var result = await assistant.ApplySchedulePlanAsync(user!.Id, user.DisplayName, req, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<ApplyScheduleRequest>("application/json").RequireAuthorization();

        app.MapPost("/api/tasks/{id:guid}/ai-breakdown", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            AssistantApplicationService assistant,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: true, ct);
            if (err is not null) return err;

            TaskBreakdownRequest? req = null;
            using (jsonDoc)
            {
                if (jsonDoc is not null)
                {
                    if (JobBudgetHelpers.HasForbiddenClientAiOverride(root, out var forbiddenField))
                    {
                        return CreateOverrideForbiddenResult(forbiddenField!);
                    }

                    if (!WorkspaceJsonHelper.TryReadOptionalInt(root, "maxSubtasks", out _, out var maxSubtasks, out var parseErr))
                    {
                        return Results.BadRequest(new { error = parseErr });
                    }

                    req = new TaskBreakdownRequest(maxSubtasks);
                }
            }

            var clientIp = ctx.Connection.RemoteIpAddress?.ToString();
            var result = await assistant.BreakdownTaskAsync(user!.Id, id, req, clientIp, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<TaskBreakdownRequest>("application/json").RequireAuthorization().RequireRateLimiting("ai-ops");

        app.MapPost("/api/notes/{id:guid}/ai-summarize", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            AssistantApplicationService assistant,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: true, ct);
            if (err is not null) return err;

            using (jsonDoc)
            {
                if (jsonDoc is not null && JobBudgetHelpers.HasForbiddenClientAiOverride(root, out var forbiddenField))
                {
                    return CreateOverrideForbiddenResult(forbiddenField!);
                }
            }

            var clientIp = ctx.Connection.RemoteIpAddress?.ToString();
            var result = await assistant.SummarizeNoteAsync(user!.Id, id, clientIp, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization().RequireRateLimiting("ai-ops");

        app.MapPost("/api/assistant/qa", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            AssistantApplicationService assistant,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            QaRequest req;
            using (jsonDoc)
            {
                if (JobBudgetHelpers.HasForbiddenClientAiOverride(root, out var forbiddenField))
                {
                    return CreateOverrideForbiddenResult(forbiddenField!);
                }

                if (!WorkspaceJsonHelper.TryReadOptionalGuid(root, "workspaceId", out _, out var workspaceId, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "question", out _, out var question, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "projectId", out _, out var projectId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuidArray(root, "documentIds", out _, out var documentIds, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalBool(root, "includeNotes", out _, out var includeNotes, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                req = new QaRequest(
                    WorkspaceId: workspaceId,
                    Question: question ?? string.Empty,
                    ProjectId: projectId,
                    DocumentIds: documentIds,
                    IncludeNotes: includeNotes ?? true);
            }

            var clientIp = ctx.Connection.RemoteIpAddress?.ToString();
            var result = await assistant.AskQuestionAsync(user!.Id, user.DisplayName, req, clientIp, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<QaRequest>("application/json").RequireAuthorization().RequireRateLimiting("ai-ops");

        return app;
    }

    private static IResult CreateOverrideForbiddenResult(string forbiddenField)
        => Results.BadRequest(new
        {
            error = $"Client-supplied '{forbiddenField}' is not allowed. AI provider, model, and keys are managed exclusively by the server.",
            errorCode = "ClientAiOverrideNotAllowed"
        });

    private static bool TryReadApplyBlocks(
        JsonElement root,
        out IReadOnlyList<ApplyScheduleBlockInput> blocks,
        out string? error)
    {
        blocks = Array.Empty<ApplyScheduleBlockInput>();
        error = null;

        if (!JobBudgetHelpers.TryGetPropertyIgnoreCase(root, "blocks", out var prop)
            || prop.ValueKind != JsonValueKind.Array)
        {
            error = "'blocks' array is required.";
            return false;
        }

        var list = new List<ApplyScheduleBlockInput>();
        foreach (var elem in prop.EnumerateArray())
        {
            if (elem.ValueKind != JsonValueKind.Object)
            {
                error = "Each element in 'blocks' must be a JSON object.";
                return false;
            }

            if (!WorkspaceJsonHelper.TryReadOptionalGuid(elem, "taskItemId", out _, out var taskId, out error)
                || !taskId.HasValue)
            {
                error ??= "'blocks[].taskItemId' must be a valid non-empty GUID.";
                return false;
            }

            if (!WorkspaceJsonHelper.TryReadOptionalDateTime(elem, "startAt", out _, out var startAt, out error)
                || !startAt.HasValue)
            {
                error ??= "'blocks[].startAt' is required and must be a valid ISO-8601 timestamp.";
                return false;
            }

            if (!WorkspaceJsonHelper.TryReadOptionalDateTime(elem, "endAt", out _, out var endAt, out error)
                || !endAt.HasValue)
            {
                error ??= "'blocks[].endAt' is required and must be a valid ISO-8601 timestamp.";
                return false;
            }

            if (!WorkspaceJsonHelper.TryReadOptionalString(elem, "title", out _, out var title, out error)
                || !WorkspaceJsonHelper.TryReadOptionalBool(elem, "createCalendarEvent", out _, out var createEv, out error))
            {
                return false;
            }

            list.Add(new ApplyScheduleBlockInput(taskId.Value, startAt.Value, endAt.Value, title, createEv));
        }

        blocks = list;
        return true;
    }
}
