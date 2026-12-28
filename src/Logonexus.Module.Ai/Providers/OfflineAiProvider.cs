using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;

namespace Logonexus.Module.Ai.Providers;

public class OfflineAiProvider : IMultimodalAiProvider
{
    public async Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        return await HandleSuccess(request, ct);
    }

    public async Task<AiResponse> CompleteMultimodalAsync(MultimodalAiRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        return await HandleMultimodalSuccess(request, ct);
    }

    private static Task<AiResponse> HandleSuccess(AiRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var promptTokens = EstimateTokens(request.SystemPrompt) + EstimateTokens(request.UserPrompt);
        var completionTokens = 120;

        string content;
        if (request.UserPrompt.Contains("--- KNOWLEDGE EXTRACTION ---", StringComparison.OrdinalIgnoreCase))
        {
            content = BuildMockKnowledgeJson(request.UserPrompt);
        }
        else if (request.UserPrompt.Contains("--- SCHEDULE PLANNER ---", StringComparison.OrdinalIgnoreCase))
        {
            content = BuildMockSchedulePlanJson(request.UserPrompt);
        }
        else if (request.UserPrompt.Contains("--- TASK BREAKDOWN ---", StringComparison.OrdinalIgnoreCase))
        {
            content = BuildMockTaskBreakdownJson(request.UserPrompt);
        }
        else if (request.UserPrompt.Contains("--- NOTE SUMMARIZER ---", StringComparison.OrdinalIgnoreCase))
        {
            content = BuildMockNoteSummaryJson(request.UserPrompt);
        }
        else if (request.UserPrompt.Contains("--- KNOWLEDGE QA ---", StringComparison.OrdinalIgnoreCase))
        {
            content = BuildMockKnowledgeQaJson(request.UserPrompt);
        }
        else
        {
            content = "Mock AI workspace analysis completed cleanly.";
        }

        var response = new AiResponse(
            Content: content,
            PromptTokens: promptTokens,
            CompletionTokens: completionTokens,
            TotalTokens: promptTokens + completionTokens,
            ModelUsed: request.Model,
            FinishReason: FinishReason.Stop
        );

        return Task.FromResult(response);
    }

    private static Task<AiResponse> HandleMultimodalSuccess(MultimodalAiRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var attachment = request.Attachments.FirstOrDefault();
        var fileName = attachment?.FileName ?? "scan-page.png";
        var mimeType = attachment?.MimeType ?? "image/png";
        var byteLength = attachment?.Data.LongLength ?? 0L;

        var content = string.Join(
            "\n\n",
            $"OCR extracted source: {fileName} ({mimeType}, {byteLength} bytes).",
            "Project Logonexus Review noted that Alice Chen approved the milestone release checklist. Action: Verify storage volume backups before deployment.");

        var attachmentTokens = Math.Max(64, (int)Math.Min(4096, byteLength / 8));
        var promptTokens = EstimateTokens(request.SystemPrompt) + EstimateTokens(request.UserPrompt) + attachmentTokens;
        var completionTokens = Math.Max(40, EstimateTokens(content));

        return Task.FromResult(new AiResponse(
            Content: content,
            PromptTokens: promptTokens,
            CompletionTokens: completionTokens,
            TotalTokens: promptTokens + completionTokens,
            ModelUsed: request.Model,
            FinishReason: FinishReason.Stop));
    }

    private static int EstimateTokens(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return Math.Max(1, text.Length / 4);
    }

    private static string BuildMockKnowledgeJson(string userPrompt)
    {
        const string chunksMarker = "--- DOCUMENT CHUNKS ---";
        var idx = userPrompt.IndexOf(chunksMarker, StringComparison.OrdinalIgnoreCase);
        var slice = idx >= 0 ? userPrompt[(idx + chunksMarker.Length)..] : userPrompt;

        var entities = new List<object>();
        var facts = new List<object>();
        var seenEntities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var chunkRegex = new Regex(
            @"\[CHUNK:(\d+)(?:\s*\|\s*ID:([^\]]+))?\]\s*([\s\S]*?)(?=(?:\r?\n\[CHUNK:\d+(?:\s*\|\s*ID:[^\]]+)?\])|\z)");

        foreach (Match match in chunkRegex.Matches(slice))
        {
            if (!int.TryParse(match.Groups[1].Value, out var chunkOrder)) continue;
            var body = match.Groups[3].Value.Trim();
            if (string.IsNullOrWhiteSpace(body)) continue;

            var quote = body.Length > 120 ? body[..120].Trim() : body;

            foreach (Match capMatch in Regex.Matches(body, @"\b([A-Z][a-z]{2,}(?:\s+[A-Z][a-z]{2,})?)\b"))
            {
                var term = capMatch.Groups[1].Value.Trim();
                if (!seenEntities.Add(term)) continue;

                entities.Add(new
                {
                    canonicalName = term,
                    category = "Concept",
                    aliases = Array.Empty<string>(),
                    summary = $"Mock extracted entity from chunk {chunkOrder}.",
                    evidenceChunkOrder = chunkOrder,
                    evidenceQuote = quote
                });
                break;
            }

            facts.Add(new
            {
                factKey = $"chunk-{chunkOrder}-note",
                factType = body.Contains("TODO", StringComparison.OrdinalIgnoreCase) || body.Contains("action", StringComparison.OrdinalIgnoreCase)
                    ? "ActionItem"
                    : "Decision",
                summary = quote,
                suggestedDueDate = (string?)null,
                evidenceChunkOrder = chunkOrder,
                evidenceQuote = quote
            });
        }

        return JsonSerializer.Serialize(new
        {
            entities,
            facts
        });
    }

    private static string BuildMockSchedulePlanJson(string userPrompt)
    {
        var startMatch = Regex.Match(userPrompt, @"WINDOW_START_UTC:\s*(\S+)");
        var endMatch = Regex.Match(userPrompt, @"WINDOW_END_UTC:\s*(\S+)");
        var workStartMatch = Regex.Match(userPrompt, @"WORK_HOURS_START:\s*(\d{1,2}:\d{2})");
        var workEndMatch = Regex.Match(userPrompt, @"WORK_HOURS_END:\s*(\d{1,2}:\d{2})");

        var windowStart = startMatch.Success && DateTimeOffset.TryParse(startMatch.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var ws)
            ? ws.UtcDateTime
            : DateTime.UtcNow.Date;
        var windowEnd = endMatch.Success && DateTimeOffset.TryParse(endMatch.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var we)
            ? we.UtcDateTime
            : windowStart.AddDays(3);

        var workStart = workStartMatch.Success && TimeOnly.TryParse(workStartMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var wts)
            ? wts
            : new TimeOnly(9, 0);
        var workEnd = workEndMatch.Success && TimeOnly.TryParse(workEndMatch.Groups[1].Value, CultureInfo.InvariantCulture, out var wte)
            ? wte
            : new TimeOnly(17, 0);

        var busyRanges = new List<(DateTime Start, DateTime End)>();
        foreach (Match m in Regex.Matches(userPrompt, @"\[BUSY:(.+?)\.\.([^\s|]+)\s*\|\s*ALL_DAY:(True|False)\]", RegexOptions.IgnoreCase))
        {
            if (string.Equals(m.Groups[3].Value, "True", StringComparison.OrdinalIgnoreCase)) continue;
            if (DateTimeOffset.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var bs)
                && DateTimeOffset.TryParse(m.Groups[2].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var be))
            {
                busyRanges.Add((bs.UtcDateTime, be.UtcDateTime));
            }
        }
        busyRanges = busyRanges.OrderBy(r => r.Start).ToList();

        var suggestedBlocks = new List<object>();
        var unscheduledTaskIds = new List<string>();

        var currentDay = windowStart.Date;
        var dayEndBoundary = windowEnd.Date;
        DateTime? cursor = null;
        DateTime currentWorkEnd = DateTime.MinValue;

        bool TryAllocateSlot(int minutes, out DateTime slotStart, out DateTime slotEnd)
        {
            while (currentDay <= dayEndBoundary)
            {
                var dayWorkStart = currentDay.Add(workStart.ToTimeSpan());
                var dayWorkEnd = currentDay.Add(workEnd.ToTimeSpan());
                if (dayWorkStart < windowStart) dayWorkStart = windowStart;
                if (dayWorkEnd > windowEnd) dayWorkEnd = windowEnd;

                if (cursor is null || cursor.Value < dayWorkStart)
                {
                    cursor = dayWorkStart;
                    currentWorkEnd = dayWorkEnd;
                }

                while (cursor.Value.AddMinutes(minutes) <= currentWorkEnd)
                {
                    var candidateStart = cursor.Value;
                    var candidateEnd = candidateStart.AddMinutes(minutes);
                    var conflict = busyRanges.FirstOrDefault(b => b.Start < candidateEnd && b.End > candidateStart);
                    if (conflict != default)
                    {
                        cursor = conflict.End > candidateStart ? conflict.End : candidateStart.AddMinutes(15);
                        continue;
                    }

                    slotStart = candidateStart;
                    slotEnd = candidateEnd;
                    cursor = candidateEnd;
                    return true;
                }

                currentDay = currentDay.AddDays(1);
                cursor = null;
            }

            slotStart = default;
            slotEnd = default;
            return false;
        }

        var taskRegex = new Regex(@"\[TASK:([0-9a-fA-F\-]{36})\s*\|\s*PRIORITY:([^\|\s]+)\s*\|\s*EST_MIN:(\d+)\s*\|[^\]]*\]\s*(.+)");
        foreach (Match match in taskRegex.Matches(userPrompt))
        {
            var id = match.Groups[1].Value.Trim();
            var priority = match.Groups[2].Value.Trim();
            var rawEst = int.TryParse(match.Groups[3].Value, CultureInfo.InvariantCulture, out var parsedEst) ? parsedEst : 60;
            var duration = Math.Clamp(rawEst, 15, 180);
            var title = match.Groups[4].Value.Trim();

            if (TryAllocateSlot(duration, out var sStart, out var sEnd))
            {
                suggestedBlocks.Add(new
                {
                    taskItemId = id,
                    title,
                    startAt = sStart.ToString("O", CultureInfo.InvariantCulture),
                    endAt = sEnd.ToString("O", CultureInfo.InvariantCulture),
                    reason = $"Prioritized ({priority}) within open working window avoiding busy events."
                });
            }
            else
            {
                unscheduledTaskIds.Add(id);
            }
        }

        return JsonSerializer.Serialize(new
        {
            suggestedBlocks,
            unscheduledTaskIds,
            summary = suggestedBlocks.Count > 0
                ? $"Drafted {suggestedBlocks.Count} focused work block(s); {unscheduledTaskIds.Count} task(s) left unscheduled."
                : "No tasks could fit inside the available working hours."
        });
    }

    private static string BuildMockTaskBreakdownJson(string userPrompt)
    {
        var titleMatch = Regex.Match(userPrompt, @"^TITLE:\s*(.+)$", RegexOptions.Multiline);
        var maxMatch = Regex.Match(userPrompt, @"MAX_SUBTASKS:\s*(\d+)");
        var title = titleMatch.Success ? titleMatch.Groups[1].Value.Trim() : "Workspace Task";
        if (title.Length > 80) title = title[..80].Trim();
        var maxCount = maxMatch.Success && int.TryParse(maxMatch.Groups[1].Value, out var n) ? Math.Clamp(n, 2, 5) : 4;

        var candidates = new[]
        {
            new { title = $"Define scope and acceptance criteria for {title}", estimatedMinutes = 15 },
            new { title = $"Implement core deliverables for {title}", estimatedMinutes = 45 },
            new { title = $"Verify edge cases and integration checks for {title}", estimatedMinutes = 30 },
            new { title = $"Review documentation and finalize {title}", estimatedMinutes = 20 },
            new { title = $"Follow up on remaining blockers for {title}", estimatedMinutes = 15 }
        };

        return JsonSerializer.Serialize(new
        {
            subtasks = candidates.Take(maxCount).ToArray()
        });
    }

    private static string BuildMockNoteSummaryJson(string userPrompt)
    {
        var titleMatch = Regex.Match(userPrompt, @"^TITLE:\s*(.+)$", RegexOptions.Multiline);
        var title = titleMatch.Success ? titleMatch.Groups[1].Value.Trim() : "Workspace Note";
        const string contentMarker = "--- NOTE CONTENT ---";
        var idx = userPrompt.IndexOf(contentMarker, StringComparison.OrdinalIgnoreCase);
        var body = idx >= 0 ? userPrompt[(idx + contentMarker.Length)..].Trim() : userPrompt;

        var lines = body
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => Regex.Replace(l, @"^(?:[-*+]\s*(?:\[[ xX]\])?\s*|#+\s*)", string.Empty).Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();

        var keyPoints = lines.Take(4).Select(l => l.Length > 200 ? l[..200].Trim() : l).ToList();
        if (keyPoints.Count == 0)
        {
            keyPoints.Add($"Reviewed content for note '{title}'.");
        }

        var actions = new List<object>();
        foreach (var line in lines)
        {
            if (line.Contains("TODO", StringComparison.OrdinalIgnoreCase)
                || line.Contains("action", StringComparison.OrdinalIgnoreCase)
                || line.Contains("ship", StringComparison.OrdinalIgnoreCase)
                || line.Contains("review", StringComparison.OrdinalIgnoreCase)
                || line.Contains("prepare", StringComparison.OrdinalIgnoreCase))
            {
                var actionTitle = line.Length > 120 ? line[..120].Trim() : line;
                actions.Add(new
                {
                    title = actionTitle,
                    description = $"Derived from note '{title}'.",
                    priority = line.Contains("urgent", StringComparison.OrdinalIgnoreCase) ? "High" : "Medium",
                    suggestedDueDate = (string?)null,
                    estimatedMinutes = 30
                });
                if (actions.Count >= 4) break;
            }
        }

        if (actions.Count == 0)
        {
            actions.Add(new
            {
                title = $"Review follow-up steps from {title}",
                description = "Suggested follow-up action from note summary.",
                priority = "Medium",
                suggestedDueDate = (string?)null,
                estimatedMinutes = 30
            });
        }

        var summary = keyPoints.Count > 0
            ? $"Summary of '{title}': {string.Join(" ", keyPoints.Take(2))}"
            : $"Summary of '{title}'.";
        if (summary.Length > 800) summary = summary[..800].Trim();

        return JsonSerializer.Serialize(new
        {
            summary,
            keyPoints,
            suggestedActionItems = actions
        });
    }

    private static readonly HashSet<string> QaStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "what", "when", "where", "which", "who", "whom", "whose", "why", "how",
        "does", "did", "done", "have", "has", "had", "this", "that", "these", "those",
        "with", "from", "into", "about", "there", "their", "they", "them", "then",
        "please", "tell", "explain", "show", "find", "list", "give", "are", "was", "were",
        "the", "and", "for", "can", "will", "should", "would", "could"
    };

    private static string BuildMockKnowledgeQaJson(string userPrompt)
    {
        var qMatch = Regex.Match(userPrompt, @"^QUESTION:\s*(.+)$", RegexOptions.Multiline);
        var question = qMatch.Success ? qMatch.Groups[1].Value.Trim() : string.Empty;

        const string sourcesMarker = "--- CONTEXT SOURCES ---";
        var srcIdx = userPrompt.IndexOf(sourcesMarker, StringComparison.OrdinalIgnoreCase);
        var slice = srcIdx >= 0 ? userPrompt[(srcIdx + sourcesMarker.Length)..] : userPrompt;

        var tokens = Regex.Matches(question.ToLowerInvariant(), @"[\p{L}\p{N}_]+")
            .Select(m => m.Value)
            .Where(t => t.Length >= 2 && !QaStopWords.Contains(t))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var parsedSources = new List<(int Index, string Body, int Hits)>();
        var srcRegex = new Regex(
            @"\[SOURCE:(\d+)\s*\|\s*TYPE:[^\]]+\]\s*([\s\S]*?)(?=(?:\r?\n\[SOURCE:\d+\s*\|)|\z)");

        foreach (Match match in srcRegex.Matches(slice))
        {
            if (!int.TryParse(match.Groups[1].Value, out var sourceIndex)) continue;
            var body = match.Groups[2].Value.Trim();
            if (string.IsNullOrWhiteSpace(body)) continue;

            var lowerBody = body.ToLowerInvariant();
            var hits = tokens.Count(t => lowerBody.Contains(t, StringComparison.Ordinal));
            if (hits > 0)
            {
                parsedSources.Add((sourceIndex, body, hits));
            }
        }

        if (parsedSources.Count == 0)
        {
            return JsonSerializer.Serialize(new
            {
                answer = "The accessible workspace documents and notes do not contain sufficient evidence to answer this question.",
                grounded = false,
                citations = Array.Empty<object>()
            });
        }

        var topMatches = parsedSources
            .OrderByDescending(s => s.Hits)
            .ThenBy(s => s.Index)
            .Take(2)
            .ToList();

        var citations = new List<object>(topMatches.Count);
        var answerSnippets = new List<string>(topMatches.Count);
        foreach (var m in topMatches)
        {
            var quote = m.Body.Length > 180 ? m.Body[..180].Trim() : m.Body;
            citations.Add(new
            {
                sourceIndex = m.Index,
                quote
            });
            answerSnippets.Add(quote);
        }

        var answer = $"Based on the indexed workspace sources: {string.Join(" ", answerSnippets)}";
        if (answer.Length > 800) answer = answer[..800].Trim();

        return JsonSerializer.Serialize(new
        {
            answer,
            grounded = true,
            citations
        });
    }
}
