using System.Text.Json;
using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Contracts;
using Logonexus.Api.Services;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Api.Endpoints;

internal static class TaskEndpoints
{
    public static IEndpointRouteBuilder MapTaskEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapTaskCollaboration();
        app.MapGet("/api/tasks/summaries", async (
            HttpContext ctx, Guid workspaceId, UserManager<ApplicationUser> userManager,
            TaskApplicationService service, CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();
            return EndpointBoundaryHelpers.ToHttpResult(
                await service.ListTaskSummariesAsync(user.Id, user.DisplayName, workspaceId, ct), ctx);
        }).RequireAuthorization();

        app.MapGet("/api/tasks", async (
            HttpContext ctx,
            string? status,
            string? priority,
            string? tag,
            string? q,
            string? search,
            UserManager<ApplicationUser> userManager,
            TaskApplicationService service,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            if (!WorkspaceJsonHelper.TryReadQueryGuid(ctx, "workspaceId", out var workspaceId, out var qErr)
                || !WorkspaceJsonHelper.TryReadQueryGuid(ctx, "projectId", out var projectId, out qErr)
                || !WorkspaceJsonHelper.TryReadQueryGuid(ctx, "assigneeUserId", out var assigneeUserId, out qErr)
                || !WorkspaceJsonHelper.TryReadQueryDateTime(ctx, "dueFrom", out var dueFrom, out qErr)
                || !WorkspaceJsonHelper.TryReadQueryDateTime(ctx, "dueTo", out var dueTo, out qErr)
                || !WorkspaceJsonHelper.TryReadQueryDateTime(ctx, "dueBefore", out var dueBefore, out qErr))
            {
                return qErr!;
            }

            var result = await service.ListTasksAsync(
                user.Id,
                user.DisplayName,
                workspaceId,
                projectId,
                status,
                priority,
                tag,
                dueFrom,
                dueTo ?? dueBefore,
                string.IsNullOrWhiteSpace(q) ? search : q,
                ct,
                assigneeUserId);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/tasks/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            TaskApplicationService service,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await service.GetTaskAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapPost("/api/tasks", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            TaskApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            CreateTaskRequest req;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "title", out _, out var title, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "description", out _, out var desc, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "status", out _, out var status, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "priority", out _, out var priority, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "projectId", out _, out var projectId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "workspaceId", out _, out var workspaceId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "dueAt", out _, out var dueAt, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "scheduledStartAt", out _, out var scheduledStart, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "scheduledEndAt", out _, out var scheduledEnd, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalInt(root, "estimatedMinutes", out _, out var estMinutes, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalStringArray(root, "tags", out _, out var tags, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "sourceNoteId", out _, out var sourceNoteId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "sourceDocumentCollectionId", out _, out var sourceDocId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "assigneeUserId", out _, out var assigneeUserId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalInt(root, "orderIndex", out _, out var orderIndex, out parseErr)
                    || !TryReadChecklistCreateInputs(root, out var checklistItems, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                req = new CreateTaskRequest(
                    title ?? string.Empty,
                    desc,
                    status,
                    priority,
                    projectId,
                    workspaceId,
                    dueAt,
                    scheduledStart,
                    scheduledEnd,
                    estMinutes,
                    tags,
                    sourceNoteId,
                    sourceDocId,
                    orderIndex,
                    checklistItems,
                    assigneeUserId);
            }

            var result = await service.CreateTaskAsync(user!.Id, user.DisplayName, req, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<CreateTaskRequest>("application/json").RequireAuthorization();

        app.MapMethods("/api/tasks/{id:guid}", ["PUT", "PATCH"], async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            TaskApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            TaskPatchCommand cmd;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "title", out var hasTitle, out var title, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "description", out var hasDesc, out var desc, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "status", out var hasStatus, out var status, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "priority", out var hasPriority, out var priority, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "projectId", out var hasProj, out var projId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "dueAt", out var hasDue, out var dueAt, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "scheduledStartAt", out var hasStart, out var startAt, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "scheduledEndAt", out var hasEnd, out var endAt, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalInt(root, "estimatedMinutes", out var hasEst, out var est, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalStringArray(root, "tags", out var hasTags, out var tags, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalInt(root, "orderIndex", out var hasOrder, out var orderIndex, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "sourceNoteId", out var hasNote, out var sourceNoteId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "sourceDocumentCollectionId", out var hasDoc, out var sourceDocId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "assigneeUserId", out var hasAssignee, out var assigneeUserId, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                cmd = new TaskPatchCommand(
                    hasTitle, title,
                    hasDesc, desc,
                    hasStatus, status,
                    hasPriority, priority,
                    hasProj, projId,
                    hasDue, dueAt,
                    hasStart, startAt,
                    hasEnd, endAt,
                    hasEst, est,
                    hasTags, tags,
                    hasOrder, orderIndex,
                    hasNote, sourceNoteId,
                    hasDoc, sourceDocId,
                    hasAssignee, assigneeUserId);
            }

            var result = await service.UpdateTaskAsync(user!.Id, id, cmd, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<CreateTaskRequest>("application/json").RequireAuthorization();

        app.MapDelete("/api/tasks/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            TaskApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await service.DeleteTaskAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapPut("/api/tasks/{id:guid}/checklists", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            TaskApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            List<ChecklistItemReplaceInput> items;
            using (jsonDoc)
            {
                if (!TryReadChecklistReplaceInputs(root, out items, out var parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }
            }

            var result = await service.ReplaceChecklistsAsync(user!.Id, id, items, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<ReplaceTaskChecklistsRequest>("application/json").RequireAuthorization();

        app.MapPost("/api/tasks/{id:guid}/checklists", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            TaskApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            UpsertChecklistItemRequest req;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "title", out _, out var title, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalBool(root, "isDone", out _, out var isDone, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalInt(root, "orderIndex", out _, out var orderIndex, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                req = new UpsertChecklistItemRequest(title, isDone, orderIndex);
            }

            var result = await service.AddChecklistItemAsync(user!.Id, id, req, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<UpsertChecklistItemRequest>("application/json").RequireAuthorization();

        app.MapPatch("/api/tasks/{id:guid}/checklists/{itemId:guid}", async (
            HttpContext ctx,
            Guid id,
            Guid itemId,
            UserManager<ApplicationUser> userManager,
            TaskApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            UpsertChecklistItemRequest req;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "title", out _, out var title, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalBool(root, "isDone", out _, out var isDone, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalInt(root, "orderIndex", out _, out var orderIndex, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                req = new UpsertChecklistItemRequest(title, isDone, orderIndex);
            }

            var result = await service.UpdateChecklistItemAsync(user!.Id, id, itemId, req, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<UpsertChecklistItemRequest>("application/json").RequireAuthorization();

        app.MapDelete("/api/tasks/{id:guid}/checklists/{itemId:guid}", async (
            HttpContext ctx,
            Guid id,
            Guid itemId,
            UserManager<ApplicationUser> userManager,
            TaskApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await service.DeleteChecklistItemAsync(user.Id, id, itemId, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        return app;
    }

    private static bool TryReadChecklistCreateInputs(
        JsonElement root,
        out IReadOnlyList<CreateChecklistItemInput>? items,
        out string? error)
    {
        items = null;
        error = null;
        if (!JobBudgetHelpers.TryGetPropertyIgnoreCase(root, "checklistItems", out var prop)
            || prop.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.Array)
        {
            error = "'checklistItems' must be an array.";
            return false;
        }

        var list = new List<CreateChecklistItemInput>();
        foreach (var elem in prop.EnumerateArray())
        {
            if (elem.ValueKind != JsonValueKind.Object)
            {
                error = "Each checklist item must be a JSON object.";
                return false;
            }

            if (!WorkspaceJsonHelper.TryReadOptionalString(elem, "title", out _, out var title, out error)
                || !WorkspaceJsonHelper.TryReadOptionalBool(elem, "isDone", out _, out var isDone, out error)
                || !WorkspaceJsonHelper.TryReadOptionalInt(elem, "orderIndex", out _, out var orderIndex, out error))
            {
                return false;
            }

            list.Add(new CreateChecklistItemInput(title ?? string.Empty, isDone ?? false, orderIndex));
        }

        items = list;
        return true;
    }

    private static bool TryReadChecklistReplaceInputs(
        JsonElement root,
        out List<ChecklistItemReplaceInput> items,
        out string? error)
    {
        items = [];
        error = null;
        if (!JobBudgetHelpers.TryGetPropertyIgnoreCase(root, "items", out var prop)
            || prop.ValueKind != JsonValueKind.Array)
        {
            error = "'items' array is required.";
            return false;
        }

        foreach (var elem in prop.EnumerateArray())
        {
            if (elem.ValueKind != JsonValueKind.Object)
            {
                error = "Each checklist item must be a JSON object.";
                return false;
            }

            if (!WorkspaceJsonHelper.TryReadOptionalGuid(elem, "id", out _, out var id, out error)
                || !WorkspaceJsonHelper.TryReadOptionalString(elem, "title", out _, out var title, out error)
                || !WorkspaceJsonHelper.TryReadOptionalBool(elem, "isDone", out _, out var isDone, out error)
                || !WorkspaceJsonHelper.TryReadOptionalInt(elem, "orderIndex", out _, out var orderIndex, out error))
            {
                return false;
            }

            items.Add(new ChecklistItemReplaceInput(id, title ?? string.Empty, isDone ?? false, orderIndex));
        }

        return true;
    }
}
