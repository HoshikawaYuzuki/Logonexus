using System.Globalization;
using Logonexus.Api.Application.Common;
using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Contracts;
using Logonexus.Api.Data;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Core.Services;
using Logonexus.Module.Ai.Providers;
using Logonexus.Module.Ai.Services;
using Logonexus.Module.Workspace.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Logonexus.Api.Application.Assistant;

internal sealed class AssistantApplicationService(
    LogonexusDbContext db,
    WorkspaceResourceResolver resolver,
    IAiProviderFactory providerFactory,
    ISystemAiCredentialProvider credentialProvider,
    IAiUsageQuotaService quotaService,
    IOptionsMonitor<AiServiceOptions> aiOptions,
    IAiPlannerService plannerService,
    IAiTaskBreakdownService breakdownService,
    IAiSummarizerService summarizerService,
    IKnowledgeQaService knowledgeQaService,
    WorkspaceSearchService searchService,
    TimeProvider timeProvider)
{
    public const int MaxPlanWindowDays = 31;
    public const int MaxApplyBlocks = 50;

    public async Task<UseCaseResult<PlanScheduleResponseDto>> PlanScheduleAsync(
        Guid ownerId,
        string? ownerDisplayName,
        PlanScheduleRequest req,
        string? clientIp,
        CancellationToken ct)
    {
        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, req.WorkspaceId, ownerDisplayName, requireWrite: true, ct);
        if (!wsResult.IsSuccess)
        {
            return UseCaseResult<PlanScheduleResponseDto>.PropagateError(wsResult);
        }

        var targetWorkspaceId = wsResult.Value.WorkspaceId;

        if (!TryNormalizeWindowBounds(req.DateFrom, req.DateTo, out var windowStartUtc, out var windowEndUtc, out var dateErr))
        {
            return UseCaseResult<PlanScheduleResponseDto>.BadRequest(dateErr!);
        }

        if (!TryParseWorkHours(req.WorkHoursStart, req.WorkHoursEnd, out var workStart, out var workEnd, out var hoursErr))
        {
            return UseCaseResult<PlanScheduleResponseDto>.BadRequest(hoursErr!);
        }

        var cred = credentialProvider.ResolveActiveCredential();
        if (!cred.Succeeded)
        {
            return UseCaseResult<PlanScheduleResponseDto>.ServiceUnavailable(
                cred.ErrorMessage ?? "AI service is unavailable.",
                cred.ErrorCode ?? "AiProviderUnavailable");
        }

        var rawTasks = await db.TaskItems
            .AsNoTracking()
            .Where(t => t.WorkspaceId == targetWorkspaceId
                && (t.Status == TaskItemStatus.Todo || t.Status == TaskItemStatus.InProgress))
            .ToListAsync(ct);

        var openTasks = rawTasks
            .OrderByDescending(t => t.Priority)
            .ThenBy(t => t.DueAt ?? DateTime.MaxValue)
            .ThenBy(t => t.OrderIndex)
            .Take(AiPlannerService.MaxCandidateTasks)
            .Select(t => new PlannerTaskInput(
                t.Id,
                t.Title,
                t.Priority.ToString(),
                t.EstimatedMinutes,
                t.DueAt,
                t.ScheduledStartAt,
                t.ScheduledEndAt))
            .ToList();

        if (openTasks.Count == 0)
        {
            var availCheck = await quotaService.CheckAvailabilityAsync(ownerId, checkActiveJobCap: false, estimatedTokens: 0, targetWorkspaceId, ct);
            if (!availCheck.Allowed)
            {
                return PropagateQuotaFailure<PlanScheduleResponseDto>(availCheck);
            }

            return UseCaseResult<PlanScheduleResponseDto>.Ok(
                new PlanScheduleResponseDto(
                    targetWorkspaceId,
                    windowStartUtc,
                    windowEndUtc,
                    Array.Empty<SuggestedScheduleBlockDto>(),
                    Array.Empty<Guid>(),
                    "No active Todo or InProgress tasks found to schedule in this workspace.",
                    new AiUsageSummaryDto(cred.Model, 0, 0, 0, 0)));
        }

        var busyEvents = await db.CalendarEvents
            .AsNoTracking()
            .Where(e => e.WorkspaceId == targetWorkspaceId
                && e.EndAt >= windowStartUtc
                && e.StartAt <= windowEndUtc)
            .OrderBy(e => e.StartAt)
            .Take(AiPlannerService.MaxBusySlots)
            .Select(e => new PlannerBusySlotInput(e.StartAt, e.EndAt, e.Title, e.AllDay))
            .ToListAsync(ct);

        var planInput = new SchedulePlanRequestInput(
            windowStartUtc,
            windowEndUtc,
            workStart,
            workEnd,
            openTasks,
            busyEvents);

        return await ExecuteUserAiCallAsync(
            ownerId,
            targetWorkspaceId,
            operationType: "AiPlanSchedule",
            estimatedTokens: 1200,
            clientIp,
            cred,
            async (provider, model, maxTokens, temperature, token) =>
            {
                var generated = await plannerService.GeneratePlanAsync(provider, model, planInput, maxTokens, temperature, token);
                var dto = new PlanScheduleResponseDto(
                    targetWorkspaceId,
                    windowStartUtc,
                    windowEndUtc,
                    generated.SuggestedBlocks
                        .Select(b => new SuggestedScheduleBlockDto(b.TaskItemId, b.Title, b.StartAtUtc, b.EndAtUtc, b.Reason))
                        .ToList(),
                    generated.UnscheduledTaskIds,
                    generated.Summary,
                    new AiUsageSummaryDto(
                        generated.ModelUsed,
                        generated.PromptTokens,
                        generated.CompletionTokens,
                        generated.TotalTokens,
                        generated.RequestCount));
                return (dto, generated.ModelUsed, generated.PromptTokens, generated.CompletionTokens, generated.TotalTokens);
            },
            ct);
    }

    public async Task<UseCaseResult<ApplyScheduleResponseDto>> ApplySchedulePlanAsync(
        Guid ownerId,
        string? ownerDisplayName,
        ApplyScheduleRequest req,
        CancellationToken ct)
    {
        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, req.WorkspaceId, ownerDisplayName, requireWrite: true, ct);
        if (!wsResult.IsSuccess)
        {
            return UseCaseResult<ApplyScheduleResponseDto>.PropagateError(wsResult);
        }

        var targetWorkspaceId = wsResult.Value.WorkspaceId;

        if (req.Blocks is null || req.Blocks.Count == 0)
        {
            return UseCaseResult<ApplyScheduleResponseDto>.BadRequest("At least one schedule block must be selected to apply.");
        }

        if (req.Blocks.Count > MaxApplyBlocks)
        {
            return UseCaseResult<ApplyScheduleResponseDto>.BadRequest($"Cannot apply more than {MaxApplyBlocks} blocks at once.");
        }

        var normalizedBlocks = new List<(Guid TaskItemId, DateTime StartAtUtc, DateTime EndAtUtc, string? EventTitle, bool CreateCalendarEvent)>(req.Blocks.Count);
        var requestedTaskIds = new HashSet<Guid>();

        foreach (var block in req.Blocks)
        {
            if (block.TaskItemId == Guid.Empty)
            {
                return UseCaseResult<ApplyScheduleResponseDto>.BadRequest("Each schedule block requires a valid taskItemId.");
            }

            if (!requestedTaskIds.Add(block.TaskItemId))
            {
                return UseCaseResult<ApplyScheduleResponseDto>.BadRequest($"Duplicate taskItemId '{block.TaskItemId}' in apply payload.");
            }

            var startUtc = WorkspaceValidation.NormalizeUtc(block.StartAt);
            var endUtc = WorkspaceValidation.NormalizeUtc(block.EndAt);
            if (endUtc <= startUtc)
            {
                return UseCaseResult<ApplyScheduleResponseDto>.BadRequest("Schedule block endAt must be strictly greater than startAt.");
            }

            string? cleanEventTitle = null;
            if (!string.IsNullOrWhiteSpace(block.Title))
            {
                var titleCheck = WorkspaceValidation.ValidateRequiredTitle(block.Title, "Block title", WorkspaceValidation.MaxEventTitleLength);
                if (!titleCheck.Succeeded)
                {
                    return UseCaseResult<ApplyScheduleResponseDto>.BadRequest(titleCheck.ErrorMessage!);
                }
                cleanEventTitle = titleCheck.Value;
            }

            normalizedBlocks.Add((
                block.TaskItemId,
                startUtc,
                endUtc,
                cleanEventTitle,
                block.CreateCalendarEvent ?? req.CreateCalendarEvents));
        }

        await using var tx = await DatabaseTransactionHelper.BeginTransactionIfRelationalAsync(db, ct);

        var accessibleWorkspaceIds = db.AccessibleWorkspaceIds(ownerId);
        var accessibleTasks = await db.TaskItems
            .AsTracking()
            .Include(t => t.ChecklistItems)
            .Where(t => accessibleWorkspaceIds.Contains(t.WorkspaceId) && requestedTaskIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, ct);

        foreach (var item in normalizedBlocks)
        {
            if (!accessibleTasks.TryGetValue(item.TaskItemId, out var task))
            {
                return UseCaseResult<ApplyScheduleResponseDto>.NotFound("One or more referenced tasks were not found.");
            }

            if (task.WorkspaceId != targetWorkspaceId)
            {
                return UseCaseResult<ApplyScheduleResponseDto>.BadRequest("All scheduled tasks must belong to the target workspace.");
            }
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var updatedTasks = new List<TaskItem>();
        var createdEvents = new List<CalendarEvent>();

        foreach (var item in normalizedBlocks)
        {
            var task = accessibleTasks[item.TaskItemId];
            task.ScheduledStartAt = item.StartAtUtc;
            task.ScheduledEndAt = item.EndAtUtc;
            task.UpdatedAt = now;
            updatedTasks.Add(task);

            if (item.CreateCalendarEvent)
            {
                var ev = new CalendarEvent
                {
                    Id = Guid.NewGuid(),
                    WorkspaceId = task.WorkspaceId,
                    OwnerId = ownerId,
                    ProjectId = task.ProjectId,
                    TaskItemId = task.Id,
                    Title = item.EventTitle ?? task.Title,
                    Description = task.Description is null
                        ? "Scheduled via AI Planner"
                        : TextNormalizationHelpers.TruncateSurrogateSafe(task.Description, WorkspaceValidation.MaxEventDescriptionLength),
                    StartAt = item.StartAtUtc,
                    EndAt = item.EndAtUtc,
                    AllDay = false,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                db.CalendarEvents.Add(ev);
                createdEvents.Add(ev);
            }
        }

        await db.SaveChangesAsync(ct);

        if (tx is not null)
        {
            await tx.CommitAsync(ct);
        }

        var projects = await db.Projects
            .AsNoTracking()
            .Where(p => p.WorkspaceId == targetWorkspaceId)
            .Select(p => new { p.Id, p.Title, p.Color })
            .ToDictionaryAsync(p => p.Id, ct);

        var assigneeIds = updatedTasks
            .Where(t => t.AssigneeUserId.HasValue)
            .Select(t => t.AssigneeUserId!.Value)
            .Distinct()
            .ToList();
        var assigneeNames = assigneeIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Users
                .AsNoTracking()
                .Where(u => assigneeIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.DisplayName ?? u.Email ?? "User", ct);

        var updatedTaskDtos = updatedTasks.Select(t =>
        {
            var proj = t.ProjectId.HasValue && projects.TryGetValue(t.ProjectId.Value, out var p) ? p : null;
            var assigneeName = t.AssigneeUserId.HasValue && assigneeNames.TryGetValue(t.AssigneeUserId.Value, out var name) ? name : null;
            return WorkspaceDtoMapper.ToDto(t, proj?.Title, proj?.Color, assigneeName);
        }).ToList();

        var createdEventDtos = createdEvents.Select(e =>
        {
            var proj = e.ProjectId.HasValue && projects.TryGetValue(e.ProjectId.Value, out var p) ? p : null;
            return WorkspaceDtoMapper.ToDto(e, proj?.Title, proj?.Color);
        }).ToList();

        return UseCaseResult<ApplyScheduleResponseDto>.Ok(
            new ApplyScheduleResponseDto(updatedTaskDtos.Count, updatedTaskDtos, createdEventDtos));
    }

    public async Task<UseCaseResult<TaskBreakdownResponseDto>> BreakdownTaskAsync(
        Guid ownerId,
        Guid taskId,
        TaskBreakdownRequest? req,
        string? clientIp,
        CancellationToken ct)
    {
        var task = await db.TaskItems
            .AsNoTracking()
            .Include(t => t.ChecklistItems)
            .FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null)
        {
            return UseCaseResult<TaskBreakdownResponseDto>.NotFound("Task not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            task.WorkspaceId, ownerId, requireWrite: true, "Task not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<TaskBreakdownResponseDto>.PropagateError(perm);
        }

        var cred = credentialProvider.ResolveActiveCredential();
        if (!cred.Succeeded)
        {
            return UseCaseResult<TaskBreakdownResponseDto>.ServiceUnavailable(
                cred.ErrorMessage ?? "AI service is unavailable.",
                cred.ErrorCode ?? "AiProviderUnavailable");
        }

        var maxSubtasks = Math.Clamp(req?.MaxSubtasks ?? 6, 2, AiTaskBreakdownService.MaxSubtaskCount);
        var input = new TaskBreakdownRequestInput(
            task.Id,
            task.Title,
            task.Description,
            task.Priority.ToString(),
            task.EstimatedMinutes,
            task.ChecklistItems.OrderBy(c => c.OrderIndex).Select(c => c.Title).ToList(),
            maxSubtasks);

        return await ExecuteUserAiCallAsync(
            ownerId,
            task.WorkspaceId,
            operationType: "AiTaskBreakdown",
            estimatedTokens: 900,
            clientIp,
            cred,
            async (provider, model, maxTokens, temperature, token) =>
            {
                var generated = await breakdownService.BreakdownAsync(provider, model, input, maxTokens, temperature, token);
                var dto = new TaskBreakdownResponseDto(
                    task.Id,
                    generated.Subtasks
                        .Select(s => new BreakdownSubtaskDto(s.Title, s.EstimatedMinutes))
                        .ToList(),
                    new AiUsageSummaryDto(
                        generated.ModelUsed,
                        generated.PromptTokens,
                        generated.CompletionTokens,
                        generated.TotalTokens,
                        generated.RequestCount));
                return (dto, generated.ModelUsed, generated.PromptTokens, generated.CompletionTokens, generated.TotalTokens);
            },
            ct);
    }

    public async Task<UseCaseResult<NoteSummarizeResponseDto>> SummarizeNoteAsync(
        Guid ownerId,
        Guid noteId,
        string? clientIp,
        CancellationToken ct)
    {
        var note = await db.Notes
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == noteId, ct);
        if (note is null)
        {
            return UseCaseResult<NoteSummarizeResponseDto>.NotFound("Note not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            note.WorkspaceId, ownerId, requireWrite: true, "Note not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<NoteSummarizeResponseDto>.PropagateError(perm);
        }

        if (string.IsNullOrWhiteSpace(note.Content))
        {
            return UseCaseResult<NoteSummarizeResponseDto>.BadRequest(
                "Note has no Markdown content to summarize.",
                errorCode: "NoteContentEmpty");
        }

        var cred = credentialProvider.ResolveActiveCredential();
        if (!cred.Succeeded)
        {
            return UseCaseResult<NoteSummarizeResponseDto>.ServiceUnavailable(
                cred.ErrorMessage ?? "AI service is unavailable.",
                cred.ErrorCode ?? "AiProviderUnavailable");
        }

        var input = new NoteSummarizeRequestInput(note.Id, note.Title, note.Content);

        return await ExecuteUserAiCallAsync(
            ownerId,
            note.WorkspaceId,
            operationType: "AiNoteSummarize",
            estimatedTokens: 1200,
            clientIp,
            cred,
            async (provider, model, maxTokens, temperature, token) =>
            {
                var generated = await summarizerService.SummarizeAsync(provider, model, input, maxTokens, temperature, token);
                var dto = new NoteSummarizeResponseDto(
                    note.Id,
                    generated.Summary,
                    generated.KeyPoints,
                    generated.SuggestedActionItems
                        .Select(a => new SuggestedActionItemDto(
                            a.Title,
                            a.Description,
                            a.Priority,
                            a.SuggestedDueDateUtc,
                            a.EstimatedMinutes))
                        .ToList(),
                    new AiUsageSummaryDto(
                        generated.ModelUsed,
                        generated.PromptTokens,
                        generated.CompletionTokens,
                        generated.TotalTokens,
                        generated.RequestCount));
                return (dto, generated.ModelUsed, generated.PromptTokens, generated.CompletionTokens, generated.TotalTokens);
            },
            ct);
    }

    public async Task<UseCaseResult<QaResponseDto>> AskQuestionAsync(
        Guid ownerId,
        string? ownerDisplayName,
        QaRequest req,
        string? clientIp,
        CancellationToken ct)
    {
        var qCheck = WorkspaceValidation.ValidateRequiredTitle(req.Question, "Question", 2000);
        if (!qCheck.Succeeded)
        {
            return UseCaseResult<QaResponseDto>.BadRequest(qCheck.ErrorMessage!);
        }

        IReadOnlyList<Guid>? distinctDocIds = null;
        if (req.DocumentIds is { Count: > 0 })
        {
            if (req.DocumentIds.Count > 50)
            {
                return UseCaseResult<QaResponseDto>.BadRequest("documentIds cannot exceed 50 items.");
            }

            if (req.DocumentIds.Any(id => id == Guid.Empty))
            {
                return UseCaseResult<QaResponseDto>.BadRequest("documentIds cannot contain an empty GUID.");
            }

            distinctDocIds = req.DocumentIds.Distinct().ToList();
        }

        var wsResult = await resolver.ResolveWorkspaceAccessAsync(ownerId, req.WorkspaceId, ownerDisplayName, requireWrite: true, ct);
        if (!wsResult.IsSuccess)
        {
            return UseCaseResult<QaResponseDto>.PropagateError(wsResult);
        }

        var workspaceId = wsResult.Value.WorkspaceId;

        if (req.ProjectId.HasValue)
        {
            var projCheck = await resolver.ValidateProjectReferenceAsync(ownerId, workspaceId, req.ProjectId, ct);
            if (!projCheck.IsSuccess)
            {
                return UseCaseResult<QaResponseDto>.PropagateError(projCheck);
            }
        }

        // Security Invariant (CONTRACTS.md / ADR-009): verify workspace doc membership BEFORE touching quota or AI.
        if (distinctDocIds is not null)
        {
            var ownedDocCount = await db.DocumentCollections
                .AsNoTracking()
                .CountAsync(d => d.WorkspaceId == workspaceId
                    && distinctDocIds.Contains(d.Id), ct);

            if (ownedDocCount != distinctDocIds.Count)
            {
                return UseCaseResult<QaResponseDto>.NotFound("One or more requested documents were not found in this workspace.");
            }
        }

        var cred = credentialProvider.ResolveActiveCredential();
        if (!cred.Succeeded)
        {
            return UseCaseResult<QaResponseDto>.ServiceUnavailable(
                cred.ErrorMessage ?? "AI service is unavailable.",
                cred.ErrorCode ?? "AiProviderUnavailable");
        }

        var hasAnyDocs = await db.DocumentCollections
            .AsNoTracking()
            .AnyAsync(d => d.WorkspaceId == workspaceId
                && (!req.ProjectId.HasValue || d.ProjectId == req.ProjectId.Value)
                && (distinctDocIds == null || distinctDocIds.Contains(d.Id))
                && d.Chunks.Any(), ct);

        var hasAnyNotes = req.IncludeNotes && await db.Notes
            .AsNoTracking()
            .AnyAsync(n => n.WorkspaceId == workspaceId
                && (!req.ProjectId.HasValue || n.ProjectId == req.ProjectId.Value), ct);

        if (!hasAnyDocs && !hasAnyNotes)
        {
            var avail = await quotaService.CheckAvailabilityAsync(ownerId, checkActiveJobCap: false, estimatedTokens: 0, workspaceId, ct);
            if (!avail.Allowed)
            {
                return PropagateQuotaFailure<QaResponseDto>(avail);
            }

            return UseCaseResult<QaResponseDto>.Ok(
                new QaResponseDto(
                    Answer: "No accessible documents or notes matched the selected scope to answer this question.",
                    Grounded: false,
                    Citations: Array.Empty<QaCitationDto>(),
                    Usage: new AiUsageSummaryDto(cred.Model, 0, 0, 0, 0)));
        }

        var cleanQuestion = qCheck.Value!;

        return await ExecuteUserAiCallAsync(
            ownerId,
            workspaceId,
            "RagQa",
            estimatedTokens: 1200,
            clientIp,
            cred,
            async (provider, model, maxTokens, temperature, token) =>
            {
                var retrieval = await searchService.RetrieveRagContextAsync(
                    ownerId,
                    workspaceId,
                    req.ProjectId,
                    distinctDocIds,
                    req.IncludeNotes,
                    cleanQuestion,
                    cred,
                    token);

                var qa = await knowledgeQaService.AnswerQuestionAsync(
                    provider,
                    model,
                    cleanQuestion,
                    retrieval.ContextSources,
                    maxTokens,
                    temperature,
                    token);

                var totalPrompt = qa.PromptTokens + retrieval.EmbeddingTokens;
                var totalTokens = qa.TotalTokens + retrieval.EmbeddingTokens;
                var totalRequests = qa.RequestCount + (retrieval.UsedEmbedding ? 1 : 0);

                var citations = qa.Citations
                    .Select(c => new QaCitationDto(
                        c.SourceType,
                        c.SourceId,
                        c.DocumentCollectionId,
                        c.SourceFileName,
                        c.ChunkOrder,
                        c.Title,
                        c.Quote))
                    .ToList();

                var dto = new QaResponseDto(
                    qa.Answer,
                    qa.Grounded,
                    citations,
                    new AiUsageSummaryDto(
                        qa.ModelUsed,
                        totalPrompt,
                        qa.CompletionTokens,
                        totalTokens,
                        totalRequests));

                return (dto, qa.ModelUsed, totalPrompt, qa.CompletionTokens, totalTokens);
            },
            ct);
    }

    private async Task<UseCaseResult<TResponse>> ExecuteUserAiCallAsync<TResponse>(
        Guid ownerId,
        Guid workspaceId,
        string operationType,
        int estimatedTokens,
        string? clientIp,
        SystemAiCredentialResolution cred,
        Func<IAiProvider, string, int, double, CancellationToken, Task<(TResponse Payload, string ModelUsed, int PromptTokens, int CompletionTokens, int TotalTokens)>> invokeAsync,
        CancellationToken ct)
    {
        var quotaCheck = await quotaService.TryReserveForRequestAsync(ownerId, checkActiveJobCap: false, estimatedTokens, workspaceId, ct);
        if (!quotaCheck.Allowed)
        {
            return PropagateQuotaFailure<TResponse>(quotaCheck);
        }

        var opts = aiOptions.CurrentValue;
        var clampedMaxTokens = Math.Clamp(opts.MaxOutputTokensCap, 256, 4096);
        var clampedTemperature = Math.Clamp(opts.DefaultTemperature, 0.0, 0.4);

        try
        {
            var provider = providerFactory.GetActiveProvider();
            var (payload, modelUsed, promptTokens, completionTokens, totalTokens) =
                await invokeAsync(provider, cred.Model, clampedMaxTokens, clampedTemperature, ct);

            await quotaService.RecordUsageAsync(
                new AiUsageRecordRequest(
                    UserId: ownerId,
                    JobId: null,
                    OperationType: operationType,
                    Provider: cred.Provider,
                    Model: modelUsed,
                    PromptTokens: promptTokens,
                    CompletionTokens: completionTokens,
                    TotalTokens: totalTokens,
                    Success: true,
                    ClientIp: clientIp,
                    RequestAlreadyReserved: true,
                    WorkspaceId: workspaceId),
                ct);

            return UseCaseResult<TResponse>.Ok(payload);
        }
        catch (AiProviderError ex)
        {
            var mappedErrorCode = ex.ErrorCode == AiErrorCode.InvalidApiKey ? "AiProviderUnavailable" : ex.ErrorCode.ToString();
            await RecordFailedUsageAsync(ownerId, workspaceId, operationType, cred, ex.ModelUsed, ex.PromptTokens, ex.CompletionTokens, ex.TotalTokens, mappedErrorCode, clientIp);
            return MapAiProviderErrorResult<TResponse>(ex.ErrorCode, ex.Message);
        }
        catch (AiStructuredGenerationException ex)
        {
            await RecordFailedUsageAsync(ownerId, workspaceId, operationType, cred, ex.ModelUsed, ex.PromptTokens, ex.CompletionTokens, ex.TotalTokens, ex.ErrorCode, clientIp);

            if (ex.InnerException is AiProviderError innerProv)
            {
                return MapAiProviderErrorResult<TResponse>(innerProv.ErrorCode, innerProv.Message);
            }

            return UseCaseResult<TResponse>.BadGateway(new
            {
                error = "AI assistant could not produce a valid structured response. Please retry.",
                errorCode = ex.ErrorCode
            });
        }
    }

    private Task RecordFailedUsageAsync(
        Guid ownerId,
        Guid workspaceId,
        string operationType,
        SystemAiCredentialResolution cred,
        string? modelUsed,
        int promptTokens,
        int completionTokens,
        int totalTokens,
        string errorCode,
        string? clientIp)
        => quotaService.RecordUsageAsync(
            new AiUsageRecordRequest(
                UserId: ownerId,
                JobId: null,
                OperationType: operationType,
                Provider: cred.Provider,
                Model: string.IsNullOrWhiteSpace(modelUsed) ? cred.Model : modelUsed,
                PromptTokens: promptTokens,
                CompletionTokens: completionTokens,
                TotalTokens: totalTokens,
                Success: false,
                ErrorCode: errorCode,
                ClientIp: clientIp,
                RequestAlreadyReserved: true,
                WorkspaceId: workspaceId),
            CancellationToken.None);

    private static UseCaseResult<T> MapAiProviderErrorResult<T>(AiErrorCode errorCode, string? rawMessage)
    {
        if (errorCode == AiErrorCode.InvalidApiKey)
        {
            return UseCaseResult<T>.ServiceUnavailable(
                "Configured server AI provider credential was rejected or is unavailable.",
                "AiProviderUnavailable");
        }

        if (errorCode == AiErrorCode.RateLimited)
        {
            return UseCaseResult<T>.TooManyRequests(
                "Upstream AI provider rate-limited the request. Please retry later.",
                "RateLimited");
        }

        return UseCaseResult<T>.BadGateway(new
        {
            error = SanitizeAssistantErrorMessage(rawMessage),
            errorCode = errorCode.ToString()
        });
    }

    private static string SanitizeAssistantErrorMessage(string? rawMessage)
    {
        if (string.IsNullOrWhiteSpace(rawMessage))
        {
            return "Upstream AI assistant request failed. Please retry.";
        }

        var redacted = AiSecretRedactor.Redact(rawMessage);
        if (redacted.Contains("content filter", StringComparison.OrdinalIgnoreCase)
            || redacted.Contains("safety", StringComparison.OrdinalIgnoreCase))
        {
            return "AI assistant response was blocked by safety policy.";
        }

        if (redacted.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || redacted.Contains("transient", StringComparison.OrdinalIgnoreCase)
            || redacted.Contains("network", StringComparison.OrdinalIgnoreCase))
        {
            return "Upstream AI service failed or timed out temporarily. Please retry.";
        }

        if (redacted.Contains("not found", StringComparison.OrdinalIgnoreCase))
        {
            return "Configured AI model was not found or unavailable.";
        }

        if (redacted.Contains("API key", StringComparison.OrdinalIgnoreCase)
            || redacted.Contains("[REDACTED]", StringComparison.Ordinal))
        {
            return "Server AI credential is unavailable or invalid.";
        }

        return "Upstream AI assistant request failed. Please retry.";
    }

    private static UseCaseResult<T> PropagateQuotaFailure<T>(AiQuotaReservationResult quotaCheck)
    {
        var failure = QuotaResultMapper.ToFailureResult(quotaCheck);
        return UseCaseResult<T>.PropagateError(failure);
    }

    private bool TryNormalizeWindowBounds(
        DateTime? rawFrom,
        DateTime? rawTo,
        out DateTime windowStartUtc,
        out DateTime windowEndUtc,
        out string? error)
    {
        error = null;
        var todayUtc = timeProvider.GetUtcNow().UtcDateTime.Date;
        var startUtc = rawFrom.HasValue ? WorkspaceValidation.NormalizeUtc(rawFrom.Value) : todayUtc;
        var endUtc = rawTo.HasValue ? WorkspaceValidation.NormalizeUtc(rawTo.Value) : startUtc.Date.AddDays(2);

        if (endUtc < startUtc)
        {
            windowStartUtc = default;
            windowEndUtc = default;
            error = "'dateTo' must be greater than or equal to 'dateFrom'.";
            return false;
        }

        // Expand date-only midnight 'dateTo' values to cover the entire target calendar day
        if (endUtc.TimeOfDay == TimeSpan.Zero)
        {
            endUtc = endUtc.Date.AddDays(1).AddTicks(-1);
        }

        if ((endUtc - startUtc).TotalDays > MaxPlanWindowDays)
        {
            windowStartUtc = default;
            windowEndUtc = default;
            error = $"Schedule planning range cannot exceed {MaxPlanWindowDays} days.";
            return false;
        }

        windowStartUtc = startUtc;
        windowEndUtc = endUtc;
        return true;
    }

    private static bool TryParseWorkHours(
        string? rawStart,
        string? rawEnd,
        out TimeOnly workStart,
        out TimeOnly workEnd,
        out string? error)
    {
        error = null;
        workStart = new TimeOnly(9, 0);
        workEnd = new TimeOnly(17, 0);

        if (!string.IsNullOrWhiteSpace(rawStart)
            && !TimeOnly.TryParseExact(rawStart.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out workStart))
        {
            error = "'workHoursStart' must be in HH:mm format (e.g. 09:00).";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(rawEnd)
            && !TimeOnly.TryParseExact(rawEnd.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out workEnd))
        {
            error = "'workHoursEnd' must be in HH:mm format (e.g. 17:00).";
            return false;
        }

        if (workEnd <= workStart)
        {
            error = "'workHoursEnd' must be strictly later than 'workHoursStart'.";
            return false;
        }

        return true;
    }
}
