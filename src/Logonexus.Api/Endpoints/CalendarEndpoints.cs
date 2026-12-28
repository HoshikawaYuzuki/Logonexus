using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Contracts;
using Logonexus.Module.Identity.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace Logonexus.Api.Endpoints;

internal static class CalendarEndpoints
{
    public static IEndpointRouteBuilder MapCalendarEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/calendar/events", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            CalendarApplicationService service,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            if (!WorkspaceJsonHelper.TryReadQueryGuid(ctx, "workspaceId", out var workspaceId, out var qErr)
                || !WorkspaceJsonHelper.TryReadQueryGuid(ctx, "projectId", out var projectId, out qErr)
                || !WorkspaceJsonHelper.TryReadQueryDateTime(ctx, "from", out var from, out qErr)
                || !WorkspaceJsonHelper.TryReadQueryDateTime(ctx, "to", out var to, out qErr))
            {
                return qErr!;
            }

            var result = await service.ListEventsAsync(user.Id, user.DisplayName, workspaceId, projectId, from, to, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/calendar/events/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            CalendarApplicationService service,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await service.GetEventAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapPost("/api/calendar/events", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            CalendarApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            string? title;
            string? description;
            DateTime? startAt;
            DateTime? endAt;
            bool? allDay;
            Guid? projectId;
            Guid? taskItemId;
            Guid? workspaceId;
            Guid? parentEventId;
            int repeatWeeks;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "title", out _, out title, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "description", out _, out description, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "startAt", out var hasStart, out startAt, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "endAt", out var hasEnd, out endAt, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalBool(root, "allDay", out _, out allDay, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "projectId", out _, out projectId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "taskItemId", out _, out taskItemId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "workspaceId", out _, out workspaceId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "parentEventId", out _, out parentEventId, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                repeatWeeks = 1;
                if (root.TryGetProperty("repeatWeeks", out var repeat) && (repeat.ValueKind != System.Text.Json.JsonValueKind.Number || !repeat.TryGetInt32(out repeatWeeks) || repeatWeeks < 1 || repeatWeeks > 52))
                    return Results.BadRequest(new { error = "Repeat weeks must be 1–52." });
                if (!hasStart || !startAt.HasValue)
                    return Results.BadRequest(new { error = "Calendar event startAt is required." });
                if (!hasEnd || !endAt.HasValue)
                    return Results.BadRequest(new { error = "Calendar event endAt is required." });
            }

            var result = await service.CreateEventAsync(
                user!.Id,
                user.DisplayName,
                workspaceId,
                title,
                description,
                startAt.Value,
                endAt.Value,
                allDay ?? false,
                projectId,
                taskItemId,
                ct, parentEventId, repeatWeeks);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<UpsertCalendarEventRequest>("application/json").RequireAuthorization();

        app.MapMethods("/api/calendar/events/{id:guid}", ["PUT", "PATCH"], async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            CalendarApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            var (user, root, jsonDoc, err) = await WorkspaceJsonHelper.PrepareMutationAsync(
                ctx, antiforgery, userManager, allowEmptyBody: false, ct);
            if (err is not null) return err;

            CalendarEventPatchCommand cmd;
            using (jsonDoc)
            {
                if (!WorkspaceJsonHelper.TryReadOptionalString(root, "title", out var hasTitle, out var title, out var parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalString(root, "description", out var hasDesc, out var desc, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "startAt", out var hasStart, out var startAt, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalDateTime(root, "endAt", out var hasEnd, out var endAt, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalBool(root, "allDay", out var hasAllDay, out var allDay, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "projectId", out var hasProj, out var projId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "taskItemId", out var hasTask, out var taskId, out parseErr)
                    || !WorkspaceJsonHelper.TryReadOptionalGuid(root, "parentEventId", out var hasParent, out var parentId, out parseErr))
                {
                    return Results.BadRequest(new { error = parseErr });
                }

                cmd = new CalendarEventPatchCommand(
                    hasTitle, title, hasDesc, desc, hasStart, startAt, hasEnd, endAt, hasAllDay, allDay, hasProj, projId, hasTask, taskId, hasParent, parentId);
            }

            var result = await service.UpdateEventAsync(user!.Id, id, cmd, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).Accepts<UpsertCalendarEventRequest>("application/json").RequireAuthorization();

        app.MapDelete("/api/calendar/events/{id:guid}", async (
            HttpContext ctx,
            Guid id,
            UserManager<ApplicationUser> userManager,
            CalendarApplicationService service,
            IAntiforgery antiforgery,
            CancellationToken ct) =>
        {
            if (await EndpointBoundaryHelpers.TryValidateAntiforgeryAsync(ctx, antiforgery) is { } csrfErr)
                return csrfErr;

            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            var result = await service.DeleteEventAsync(user.Id, id, ct);
            return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
        }).RequireAuthorization();

        app.MapGet("/api/calendar/agenda", async (
            HttpContext ctx,
            UserManager<ApplicationUser> userManager,
            CalendarApplicationService service,
            CancellationToken ct) =>
        {
            var user = await EndpointBoundaryHelpers.ResolveAuthenticatedUserAsync(ctx, userManager);
            if (user is null) return Results.Unauthorized();

            if (!WorkspaceJsonHelper.TryReadQueryGuid(ctx, "workspaceId", out var workspaceId, out var qErr)
                || !WorkspaceJsonHelper.TryReadQueryDateTime(ctx, "from", out var from, out qErr)
                || !WorkspaceJsonHelper.TryReadQueryDateTime(ctx, "to", out var to, out qErr))
            {
                return qErr!;
            }

            var compact = bool.TryParse(ctx.Request.Query["compact"], out var requestedCompact) && requestedCompact;
            var result = await service.GetAgendaAsync(user.Id, user.DisplayName, workspaceId, from, to, ct, compact);
            if (!compact || !result.IsSuccess)
                return EndpointBoundaryHelpers.ToHttpResult(result, ctx);
            var agenda = result.Value!;
            return Results.Ok(new CalendarOverviewDto(agenda.WorkspaceId, agenda.From, agenda.To, agenda.Events,
                agenda.Tasks.Select(t => new CalendarTaskSummaryDto(t.Id, t.WorkspaceId, t.ProjectId,
                    t.ProjectTitle, t.ProjectColor, t.Title, t.Status, t.Priority, t.DueAt,
                    t.ScheduledStartAt, t.ScheduledEndAt, t.EstimatedMinutes, t.OrderIndex, t.CreatedAt, t.UpdatedAt)).ToList()));
        }).RequireAuthorization();

        return app;
    }
}
