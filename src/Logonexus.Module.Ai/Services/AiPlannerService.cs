using System.Globalization;
using System.Text;
using System.Text.Json;
using Logonexus.Core.Interfaces;

namespace Logonexus.Module.Ai.Services;

public sealed record PlannerTaskInput(
    Guid TaskItemId,
    string Title,
    string Priority,
    int? EstimatedMinutes,
    DateTime? DueAtUtc,
    DateTime? CurrentScheduledStartUtc,
    DateTime? CurrentScheduledEndUtc);

public sealed record PlannerBusySlotInput(
    DateTime StartAtUtc,
    DateTime EndAtUtc,
    string Title,
    bool AllDay);

public sealed record SchedulePlanRequestInput(
    DateTime WindowStartUtc,
    DateTime WindowEndUtc,
    TimeOnly WorkHoursStart,
    TimeOnly WorkHoursEnd,
    IReadOnlyList<PlannerTaskInput> Tasks,
    IReadOnlyList<PlannerBusySlotInput> ExistingBusySlots);

public sealed record SuggestedScheduleBlockCandidate(
    Guid TaskItemId,
    string Title,
    DateTime StartAtUtc,
    DateTime EndAtUtc,
    string Reason);

public sealed record SchedulePlanGenerationResult(
    IReadOnlyList<SuggestedScheduleBlockCandidate> SuggestedBlocks,
    IReadOnlyList<Guid> UnscheduledTaskIds,
    string Summary,
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    string ModelUsed,
    int RequestCount,
    int TransientRetryCount,
    int RepairCount);

public interface IAiPlannerService
{
    Task<SchedulePlanGenerationResult> GeneratePlanAsync(
        IAiProvider provider,
        string model,
        SchedulePlanRequestInput input,
        int maxTokens = 2048,
        double temperature = 0.2,
        CancellationToken ct = default);
}

/// <summary>
/// AI Daily/Weekly Schedule Planner service: builds bounded prompts from candidate tasks and busy calendar slots,
/// and validates proposed schedule blocks (non-overlapping, valid ownership IDs, bounded within requested window)
/// without mutating database state.
/// </summary>
public sealed class AiPlannerService : IAiPlannerService
{
    public const int MaxCandidateTasks = 60;
    public const int MaxBusySlots = 120;
    public const int MaxSuggestedBlockMinutes = 1440;

    private readonly Func<TimeSpan, CancellationToken, Task>? _delayOverride;
    private readonly Func<int, TimeSpan>? _jitterProvider;

    public AiPlannerService()
        : this(null, null)
    {
    }

    internal AiPlannerService(
        Func<TimeSpan, CancellationToken, Task>? delayOverride,
        Func<int, TimeSpan>? jitterProvider = null)
    {
        _delayOverride = delayOverride;
        _jitterProvider = jitterProvider;
    }

    public async Task<SchedulePlanGenerationResult> GeneratePlanAsync(
        IAiProvider provider,
        string model,
        SchedulePlanRequestInput input,
        int maxTokens = 2048,
        double temperature = 0.2,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.WindowEndUtc <= input.WindowStartUtc)
        {
            throw new ArgumentException("WindowEndUtc must be after WindowStartUtc.", nameof(input));
        }

        if (input.WorkHoursEnd <= input.WorkHoursStart)
        {
            throw new ArgumentException("WorkHoursEnd must be after WorkHoursStart.", nameof(input));
        }

        if (input.Tasks.Count == 0)
        {
            return new SchedulePlanGenerationResult(
                Array.Empty<SuggestedScheduleBlockCandidate>(),
                Array.Empty<Guid>(),
                "No open tasks found to schedule in this workspace.",
                0, 0, 0, model, 0, 0, 0);
        }

        var boundedTasks = input.Tasks.Take(MaxCandidateTasks).ToList();
        var boundedBusy = input.ExistingBusySlots.Take(MaxBusySlots).ToList();

        var (sysPrompt, userPrompt) = BuildPrompt(input with
        {
            Tasks = boundedTasks,
            ExistingBusySlots = boundedBusy
        });

        var result = await AiStructuredExecution.ExecuteAsync(
            provider,
            model,
            sysPrompt,
            userPrompt,
            "Return STRICT valid JSON matching {\"suggestedBlocks\":[{\"taskItemId\":\"guid\",\"title\":\"string\",\"startAt\":\"ISO-8601-UTC\",\"endAt\":\"ISO-8601-UTC\",\"reason\":\"string\"}],\"unscheduledTaskIds\":[\"guid\"],\"summary\":\"string\"} using ONLY supplied taskItemId GUIDs and non-overlapping time slots inside the requested window.",
            maxTokens,
            temperature,
            raw => ParseAndValidateResponse(raw, boundedTasks, input.WindowStartUtc, input.WindowEndUtc),
            _delayOverride,
            _jitterProvider,
            ct);

        return new SchedulePlanGenerationResult(
            result.Data.SuggestedBlocks,
            result.Data.UnscheduledTaskIds,
            result.Data.Summary,
            result.PromptTokens,
            result.CompletionTokens,
            result.TotalTokens,
            result.ModelUsed,
            result.RequestCount,
            result.TransientRetryCount,
            result.RepairCount);
    }

    public static (string SystemPrompt, string UserPrompt) BuildPrompt(SchedulePlanRequestInput input)
    {
        const string systemPrompt =
            "You are a work schedule optimization assistant.\n" +
            "Schedule open tasks into non-overlapping UTC time blocks inside the user's requested date range and working hours while avoiding existing busy calendar slots.\n" +
            "Rules:\n" +
            "1. Only schedule GUIDs from the supplied CANDIDATE TASKS list.\n" +
            "2. Prioritize Urgent/High priority and earlier due dates.\n" +
            "3. Ensure each block satisfies startAt < endAt, stays inside [WindowStartUtc, WindowEndUtc], and does not overlap other suggestedBlocks.\n" +
            "4. Put remaining tasks that do not fit into unscheduledTaskIds.\n" +
            "Return STRICT JSON ONLY with no surrounding markdown:\n" +
            "{\"suggestedBlocks\":[{\"taskItemId\":\"guid\",\"title\":\"string\",\"startAt\":\"2026-12-08T09:00:00Z\",\"endAt\":\"2026-12-08T10:00:00Z\",\"reason\":\"string\"}],\"unscheduledTaskIds\":[\"guid\"],\"summary\":\"string\"}";

        var sb = new StringBuilder();
        sb.AppendLine("--- SCHEDULE PLANNER ---");
        sb.AppendLine(CultureInfo.InvariantCulture, $"WINDOW_START_UTC: {input.WindowStartUtc:O}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"WINDOW_END_UTC: {input.WindowEndUtc:O}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"WORK_HOURS_START: {input.WorkHoursStart:HH:mm}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"WORK_HOURS_END: {input.WorkHoursEnd:HH:mm}");
        sb.AppendLine();

        sb.AppendLine("--- CANDIDATE TASKS ---");
        foreach (var task in input.Tasks)
        {
            var title = AiStructuredExecution.SanitizePromptField(task.Title, 200);
            var est = task.EstimatedMinutes ?? 60;
            var due = task.DueAtUtc.HasValue ? task.DueAtUtc.Value.ToString("O", CultureInfo.InvariantCulture) : "none";
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"[TASK:{task.TaskItemId:D} | PRIORITY:{task.Priority} | EST_MIN:{est} | DUE:{due}] {title}");
        }

        sb.AppendLine();
        sb.AppendLine("--- EXISTING BUSY SLOTS ---");
        if (input.ExistingBusySlots.Count == 0)
        {
            sb.AppendLine("(none)");
        }
        else
        {
            foreach (var busy in input.ExistingBusySlots)
            {
                var busyTitle = AiStructuredExecution.SanitizePromptField(busy.Title, 120);
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"[BUSY:{busy.StartAtUtc:O}..{busy.EndAtUtc:O} | ALL_DAY:{busy.AllDay}] {busyTitle}");
            }
        }

        return (systemPrompt, sb.ToString().TrimEnd());
    }

    public static (
        IReadOnlyList<SuggestedScheduleBlockCandidate> SuggestedBlocks,
        IReadOnlyList<Guid> UnscheduledTaskIds,
        string Summary)
        ParseAndValidateResponse(
            string rawContent,
            IReadOnlyList<PlannerTaskInput> suppliedTasks,
            DateTime windowStartUtc,
            DateTime windowEndUtc)
    {
        var jsonText = AiStructuredExecution.ExtractJsonObjectPayload(rawContent);
        using var doc = JsonDocument.Parse(jsonText);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("Planner response must be a JSON object.");
        }

        var root = doc.RootElement;
        var tasksById = suppliedTasks.ToDictionary(t => t.TaskItemId);

        if (!root.TryGetProperty("suggestedBlocks", out var blocksEl) || blocksEl.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("Planner JSON must include a 'suggestedBlocks' array.");
        }

        var blocks = new List<SuggestedScheduleBlockCandidate>();
        var scheduledIds = new HashSet<Guid>();

        foreach (var item in blocksEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException("Each suggestedBlock must be a JSON object.");
            }

            var idRaw = AiStructuredExecution.ReadRequiredString(item, "taskItemId", "suggestedBlocks");
            if (!Guid.TryParse(idRaw, out var taskId) || !tasksById.TryGetValue(taskId, out var matchedTask))
            {
                throw new InvalidOperationException($"suggestedBlocks.taskItemId '{idRaw}' is not a valid supplied candidate task.");
            }

            if (!scheduledIds.Add(taskId))
            {
                throw new InvalidOperationException($"Task '{taskId}' cannot be suggested twice in the same schedule draft.");
            }

            var startRaw = AiStructuredExecution.ReadRequiredString(item, "startAt", "suggestedBlocks");
            var endRaw = AiStructuredExecution.ReadRequiredString(item, "endAt", "suggestedBlocks");

            if (!DateTimeOffset.TryParse(startRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedStart)
                || !DateTimeOffset.TryParse(endRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedEnd))
            {
                throw new InvalidOperationException("suggestedBlocks startAt/endAt must be valid ISO-8601 timestamps.");
            }

            var startUtc = parsedStart.UtcDateTime;
            var endUtc = parsedEnd.UtcDateTime;
            if (endUtc <= startUtc)
            {
                throw new InvalidOperationException("Each suggested block must have endAt strictly after startAt.");
            }

            if ((endUtc - startUtc).TotalMinutes > MaxSuggestedBlockMinutes)
            {
                throw new InvalidOperationException($"Suggested block duration cannot exceed {MaxSuggestedBlockMinutes} minutes.");
            }

            if (startUtc < windowStartUtc.AddMinutes(-1) || endUtc > windowEndUtc.AddMinutes(1))
            {
                throw new InvalidOperationException("Suggested block falls outside the requested scheduling window.");
            }

            var rawTitle = AiStructuredExecution.ReadOptionalString(item, "title", "suggestedBlocks");
            var title = string.IsNullOrWhiteSpace(rawTitle)
                ? matchedTask.Title
                : AiStructuredExecution.ValidateAndNormalizeText(rawTitle, "suggestedBlocks.title", 300);

            var reasonRaw = AiStructuredExecution.ReadRequiredString(item, "reason", "suggestedBlocks");
            var reason = AiStructuredExecution.ValidateAndNormalizeText(reasonRaw, "suggestedBlocks.reason", 500);

            blocks.Add(new SuggestedScheduleBlockCandidate(taskId, title, startUtc, endUtc, reason));
        }

        // Reject overlapping blocks within the same draft
        var ordered = blocks.OrderBy(b => b.StartAtUtc).ToList();
        for (var i = 1; i < ordered.Count; i++)
        {
            if (ordered[i].StartAtUtc < ordered[i - 1].EndAtUtc)
            {
                throw new InvalidOperationException("Suggested schedule blocks must not overlap with each other.");
            }
        }

        var unscheduled = new List<Guid>();
        var seenUnscheduled = new HashSet<Guid>();
        if (root.TryGetProperty("unscheduledTaskIds", out var unschedEl))
        {
            if (unschedEl.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("'unscheduledTaskIds' must be an array when present.");
            }

            foreach (var elem in unschedEl.EnumerateArray())
            {
                if (elem.ValueKind != JsonValueKind.String || !Guid.TryParse(elem.GetString(), out var uId) || !tasksById.ContainsKey(uId))
                {
                    throw new InvalidOperationException("Every item in 'unscheduledTaskIds' must be a supplied candidate task GUID.");
                }

                if (!scheduledIds.Contains(uId) && seenUnscheduled.Add(uId))
                {
                    unscheduled.Add(uId);
                }
            }
        }

        var summaryRaw = AiStructuredExecution.ReadRequiredString(root, "summary", "planner");
        var summary = AiStructuredExecution.ValidateAndNormalizeText(summaryRaw, "planner.summary", 1000);

        return (ordered, unscheduled, summary);
    }
}
