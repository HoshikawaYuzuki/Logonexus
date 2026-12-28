using System.Globalization;
using System.Text;
using System.Text.Json;
using Logonexus.Core.Interfaces;

namespace Logonexus.Module.Ai.Services;

public sealed record NoteSummarizeRequestInput(
    Guid NoteId,
    string Title,
    string Content);

public sealed record SuggestedActionItemCandidate(
    string Title,
    string? Description,
    string Priority,
    DateTime? SuggestedDueDateUtc,
    int? EstimatedMinutes);

public sealed record NoteSummarizeGenerationResult(
    string Summary,
    IReadOnlyList<string> KeyPoints,
    IReadOnlyList<SuggestedActionItemCandidate> SuggestedActionItems,
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    string ModelUsed,
    int RequestCount,
    int TransientRetryCount,
    int RepairCount);

public interface IAiSummarizerService
{
    Task<NoteSummarizeGenerationResult> SummarizeAsync(
        IAiProvider provider,
        string model,
        NoteSummarizeRequestInput input,
        int maxTokens = 2048,
        double temperature = 0.2,
        CancellationToken ct = default);
}

/// <summary>
/// Summarizes Markdown notes into executive summary, key points, and reviewable TaskItem candidates
/// with bounded retry and <=2-turn JSON structural repair.
/// </summary>
public sealed class AiSummarizerService : IAiSummarizerService
{
    public const int MaxInputContentChars = 24_000;
    public const int MaxKeyPoints = 10;
    public const int MaxActionItems = 12;

    private static readonly HashSet<string> ValidPriorities = new(StringComparer.OrdinalIgnoreCase)
    {
        "Low", "Medium", "High", "Urgent"
    };

    private readonly Func<TimeSpan, CancellationToken, Task>? _delayOverride;
    private readonly Func<int, TimeSpan>? _jitterProvider;

    public AiSummarizerService()
        : this(null, null)
    {
    }

    internal AiSummarizerService(
        Func<TimeSpan, CancellationToken, Task>? delayOverride,
        Func<int, TimeSpan>? jitterProvider = null)
    {
        _delayOverride = delayOverride;
        _jitterProvider = jitterProvider;
    }

    public async Task<NoteSummarizeGenerationResult> SummarizeAsync(
        IAiProvider provider,
        string model,
        NoteSummarizeRequestInput input,
        int maxTokens = 2048,
        double temperature = 0.2,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.Content))
        {
            throw new ArgumentException("Note content is required for AI summarization.", nameof(input));
        }

        var (sysPrompt, userPrompt) = BuildPrompt(input);

        var result = await AiStructuredExecution.ExecuteAsync(
            provider,
            model,
            sysPrompt,
            userPrompt,
            "Return STRICT valid JSON matching {\"summary\":\"string\",\"keyPoints\":[\"string\"],\"suggestedActionItems\":[{\"title\":\"string\",\"description\":\"string|null\",\"priority\":\"Low|Medium|High|Urgent\",\"suggestedDueDate\":\"YYYY-MM-DD|null\",\"estimatedMinutes\":30}]}.",
            maxTokens,
            temperature,
            ParseAndValidateResponse,
            _delayOverride,
            _jitterProvider,
            ct);

        return new NoteSummarizeGenerationResult(
            result.Data.Summary,
            result.Data.KeyPoints,
            result.Data.SuggestedActionItems,
            result.PromptTokens,
            result.CompletionTokens,
            result.TotalTokens,
            result.ModelUsed,
            result.RequestCount,
            result.TransientRetryCount,
            result.RepairCount);
    }

    public static (string SystemPrompt, string UserPrompt) BuildPrompt(NoteSummarizeRequestInput input)
    {
        const string systemPrompt =
            "You are a concise Markdown note analyst.\n" +
            "Summarize the note into a clear executive summary, bullet key points, and concrete actionable tasks if present.\n" +
            "Return STRICT JSON ONLY:\n" +
            "{\"summary\":\"string\",\"keyPoints\":[\"string\"],\"suggestedActionItems\":[{\"title\":\"string\",\"description\":\"string|null\",\"priority\":\"Low|Medium|High|Urgent\",\"suggestedDueDate\":\"YYYY-MM-DD|null\",\"estimatedMinutes\":30}]}";

        var sb = new StringBuilder();
        sb.AppendLine("--- NOTE SUMMARIZER ---");
        sb.AppendLine($"TITLE: {AiStructuredExecution.SanitizePromptField(input.Title, 300)}");
        sb.AppendLine("--- NOTE CONTENT ---");
        sb.AppendLine(AiStructuredExecution.SanitizeMultilinePromptContent(input.Content, MaxInputContentChars));

        return (systemPrompt, sb.ToString().TrimEnd());
    }

    public static (
        string Summary,
        IReadOnlyList<string> KeyPoints,
        IReadOnlyList<SuggestedActionItemCandidate> SuggestedActionItems)
        ParseAndValidateResponse(string rawContent)
    {
        var jsonText = AiStructuredExecution.ExtractJsonObjectPayload(rawContent);
        using var doc = JsonDocument.Parse(jsonText);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("Note summarizer response must be a JSON object.");
        }

        var root = doc.RootElement;
        var summaryRaw = AiStructuredExecution.ReadRequiredString(root, "summary", "summarizer");
        var summary = AiStructuredExecution.ValidateAndNormalizeText(summaryRaw, "summarizer.summary", 2000, allowNewlines: true);

        if (!root.TryGetProperty("keyPoints", out var keyPointsEl) || keyPointsEl.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("Note summarizer JSON must include a 'keyPoints' array.");
        }

        var keyPoints = new List<string>();
        foreach (var kp in keyPointsEl.EnumerateArray())
        {
            if (kp.ValueKind != JsonValueKind.String)
            {
                throw new InvalidOperationException("Every item in 'keyPoints' must be a string.");
            }

            var cleanPoint = AiStructuredExecution.ValidateAndNormalizeText(kp.GetString(), "keyPoints[]", 400);
            keyPoints.Add(cleanPoint);
            if (keyPoints.Count >= MaxKeyPoints) break;
        }

        var actions = new List<SuggestedActionItemCandidate>();
        if (root.TryGetProperty("suggestedActionItems", out var actionsEl) && actionsEl.ValueKind != JsonValueKind.Null)
        {
            if (actionsEl.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("'suggestedActionItems' must be an array when present.");
            }

            var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in actionsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException("Each suggestedActionItem must be a JSON object.");
                }

                var rawTitle = AiStructuredExecution.ReadRequiredString(item, "title", "suggestedActionItems");
                var title = AiStructuredExecution.ValidateAndNormalizeText(rawTitle, "suggestedActionItems.title", 300);

                var rawDesc = AiStructuredExecution.ReadOptionalString(item, "description", "suggestedActionItems");
                var desc = string.IsNullOrWhiteSpace(rawDesc)
                    ? null
                    : AiStructuredExecution.ValidateAndNormalizeText(rawDesc, "suggestedActionItems.description", 1000, allowNewlines: true);

                var rawPriority = AiStructuredExecution.ReadOptionalString(item, "priority", "suggestedActionItems");
                var priority = "Medium";
                if (!string.IsNullOrWhiteSpace(rawPriority))
                {
                    var trimmedPrio = rawPriority.Trim();
                    if (!ValidPriorities.Contains(trimmedPrio))
                    {
                        throw new InvalidOperationException($"Invalid suggestedActionItems.priority '{rawPriority}'.");
                    }
                    priority = ValidPriorities.First(v => v.Equals(trimmedPrio, StringComparison.OrdinalIgnoreCase));
                }

                DateTime? dueUtc = null;
                var rawDue = AiStructuredExecution.ReadOptionalString(item, "suggestedDueDate", "suggestedActionItems");
                if (!string.IsNullOrWhiteSpace(rawDue))
                {
                    if (!DateTimeOffset.TryParse(rawDue, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedDue))
                    {
                        throw new InvalidOperationException($"Invalid suggestedActionItems.suggestedDueDate '{rawDue}'.");
                    }
                    dueUtc = parsedDue.UtcDateTime;
                }

                var estMinutes = AiStructuredExecution.ReadOptionalBoundedInt(item, "estimatedMinutes", "suggestedActionItems", 1, 10080);

                if (seenTitles.Add(title))
                {
                    actions.Add(new SuggestedActionItemCandidate(title, desc, priority, dueUtc, estMinutes));
                    if (actions.Count >= MaxActionItems) break;
                }
            }
        }

        return (summary, keyPoints, actions);
    }
}
