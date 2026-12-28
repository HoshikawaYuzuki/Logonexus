using System.Globalization;
using System.Text;
using System.Text.Json;
using Logonexus.Core.Interfaces;

namespace Logonexus.Module.Ai.Services;

public sealed record TaskBreakdownRequestInput(
    Guid TaskItemId,
    string Title,
    string? Description,
    string Priority,
    int? EstimatedMinutes,
    IReadOnlyList<string> ExistingChecklistTitles,
    int MaxSubtasks = 6);

public sealed record BreakdownSubtaskCandidate(
    string Title,
    int? EstimatedMinutes);

public sealed record TaskBreakdownGenerationResult(
    IReadOnlyList<BreakdownSubtaskCandidate> Subtasks,
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    string ModelUsed,
    int RequestCount,
    int TransientRetryCount,
    int RepairCount);

public interface IAiTaskBreakdownService
{
    Task<TaskBreakdownGenerationResult> BreakdownAsync(
        IAiProvider provider,
        string model,
        TaskBreakdownRequestInput input,
        int maxTokens = 1500,
        double temperature = 0.2,
        CancellationToken ct = default);
}

/// <summary>
/// Breaks down an existing TaskItem into concrete checklist subtask candidates without mutating the database.
/// </summary>
public sealed class AiTaskBreakdownService : IAiTaskBreakdownService
{
    public const int MaxSubtaskCount = 10;

    private readonly Func<TimeSpan, CancellationToken, Task>? _delayOverride;
    private readonly Func<int, TimeSpan>? _jitterProvider;

    public AiTaskBreakdownService()
        : this(null, null)
    {
    }

    internal AiTaskBreakdownService(
        Func<TimeSpan, CancellationToken, Task>? delayOverride,
        Func<int, TimeSpan>? jitterProvider = null)
    {
        _delayOverride = delayOverride;
        _jitterProvider = jitterProvider;
    }

    public async Task<TaskBreakdownGenerationResult> BreakdownAsync(
        IAiProvider provider,
        string model,
        TaskBreakdownRequestInput input,
        int maxTokens = 1500,
        double temperature = 0.2,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(input.Title);

        var clampedLimit = Math.Clamp(input.MaxSubtasks, 2, MaxSubtaskCount);
        var (sysPrompt, userPrompt) = BuildPrompt(input with { MaxSubtasks = clampedLimit });

        var result = await AiStructuredExecution.ExecuteAsync(
            provider,
            model,
            sysPrompt,
            userPrompt,
            "Return STRICT valid JSON matching {\"subtasks\":[{\"title\":\"string\",\"estimatedMinutes\":15}]} with 1..10 concise non-duplicate subtasks.",
            maxTokens,
            temperature,
            raw => ParseAndValidateResponse(raw, MaxSubtaskCount),
            _delayOverride,
            _jitterProvider,
            ct);

        return new TaskBreakdownGenerationResult(
            result.Data,
            result.PromptTokens,
            result.CompletionTokens,
            result.TotalTokens,
            result.ModelUsed,
            result.RequestCount,
            result.TransientRetryCount,
            result.RepairCount);
    }

    public static (string SystemPrompt, string UserPrompt) BuildPrompt(TaskBreakdownRequestInput input)
    {
        const string systemPrompt =
            "You are a technical task planning assistant.\n" +
            "Break a task into concrete, sequential checklist subtasks with realistic minute estimates (1..1440) without duplicating existing checklist items.\n" +
            "Return STRICT JSON ONLY:\n" +
            "{\"subtasks\":[{\"title\":\"string\",\"estimatedMinutes\":20}]}";

        var sb = new StringBuilder();
        sb.AppendLine("--- TASK BREAKDOWN ---");
        sb.AppendLine(CultureInfo.InvariantCulture, $"MAX_SUBTASKS: {input.MaxSubtasks}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"PRIORITY: {input.Priority}");
        if (input.EstimatedMinutes.HasValue)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"TOTAL_ESTIMATED_MINUTES: {input.EstimatedMinutes.Value}");
        }
        sb.AppendLine($"TITLE: {AiStructuredExecution.SanitizePromptField(input.Title, 300)}");
        if (!string.IsNullOrWhiteSpace(input.Description))
        {
            sb.AppendLine("DESCRIPTION:");
            sb.AppendLine(AiStructuredExecution.SanitizeMultilinePromptContent(input.Description, 4000));
        }

        if (input.ExistingChecklistTitles.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("--- EXISTING CHECKLIST ITEMS (DO NOT DUPLICATE) ---");
            foreach (var existing in input.ExistingChecklistTitles.Take(50))
            {
                sb.AppendLine($"- {AiStructuredExecution.SanitizePromptField(existing, 200)}");
            }
        }

        return (systemPrompt, sb.ToString().TrimEnd());
    }

    public static IReadOnlyList<BreakdownSubtaskCandidate> ParseAndValidateResponse(string rawContent, int maxAllowedCount = MaxSubtaskCount)
    {
        var jsonText = AiStructuredExecution.ExtractJsonObjectPayload(rawContent);
        using var doc = JsonDocument.Parse(jsonText);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("Task breakdown response must be a JSON object.");
        }

        if (!doc.RootElement.TryGetProperty("subtasks", out var subtasksEl) || subtasksEl.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("Task breakdown JSON must include a 'subtasks' array.");
        }

        var results = new List<BreakdownSubtaskCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in subtasksEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException("Each subtask entry must be a JSON object.");
            }

            var rawTitle = AiStructuredExecution.ReadRequiredString(item, "title", "subtasks");
            var cleanTitle = AiStructuredExecution.ValidateAndNormalizeText(rawTitle, "subtasks.title", 300);
            var minutes = AiStructuredExecution.ReadOptionalBoundedInt(item, "estimatedMinutes", "subtasks", 1, 10080);

            if (seen.Add(cleanTitle))
            {
                results.Add(new BreakdownSubtaskCandidate(cleanTitle, minutes));
                if (results.Count >= maxAllowedCount)
                {
                    break;
                }
            }
        }

        if (results.Count == 0)
        {
            throw new InvalidOperationException("Task breakdown response must contain at least one valid subtask.");
        }

        return results;
    }
}
