using System.Globalization;
using System.Text;
using System.Text.Json;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Core.Services;

namespace Logonexus.Module.Knowledge.Services;

public sealed record SourceChunkInput(
    Guid Id,
    string StableId,
    int Order,
    string Content);

public sealed record ExtractedKnowledgeEntityCandidate(
    string CanonicalName,
    string NormalizedName,
    KnowledgeEntityCategory Category,
    List<string> Aliases,
    string? Summary,
    Guid EvidenceChunkId,
    string EvidenceChunkStableId,
    int EvidenceChunkOrder,
    string? EvidenceQuote);

public sealed record ExtractedKnowledgeFactCandidate(
    string FactKey,
    string NormalizedFactKey,
    KnowledgeFactType FactType,
    string Summary,
    DateTime? SuggestedDueDate,
    Guid EvidenceChunkId,
    string EvidenceChunkStableId,
    int EvidenceChunkOrder,
    string? EvidenceQuote);

public sealed record KnowledgeExtractionResult(
    IReadOnlyList<ExtractedKnowledgeEntityCandidate> Entities,
    IReadOnlyList<ExtractedKnowledgeFactCandidate> Facts,
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    string ModelUsed,
    int RequestCount = 1,
    int TransientRetryCount = 0,
    int RepairCount = 0);

public sealed class KnowledgeExtractionException : Exception
{
    public int PromptTokens { get; }
    public int CompletionTokens { get; }
    public int TotalTokens { get; }
    public string ModelUsed { get; }
    public int RequestCount { get; }
    public int TransientRetryCount { get; }
    public int RepairCount { get; }

    public KnowledgeExtractionException(
        string message,
        int promptTokens,
        int completionTokens,
        int totalTokens,
        string modelUsed,
        Exception? innerException = null,
        int requestCount = 1,
        int transientRetryCount = 0,
        int repairCount = 0)
        : base(message, innerException)
    {
        PromptTokens = promptTokens;
        CompletionTokens = completionTokens;
        TotalTokens = totalTokens;
        ModelUsed = modelUsed;
        RequestCount = requestCount;
        TransientRetryCount = transientRetryCount;
        RepairCount = repairCount;
    }
}

public interface IKnowledgeExtractor
{
    Task<KnowledgeExtractionResult> ExtractAsync(
        IAiProvider provider,
        string model,
        IReadOnlyList<SourceChunkInput> chunks,
        IReadOnlyList<KnowledgeEntity>? existingEntities = null,
        CancellationToken ct = default);
}

/// <summary>
/// Extracts grounded KnowledgeEntities and KnowledgeFacts (including ActionItems)
/// with Layer-1 transient retry, <=2-turn structural repair, Unicode validation, and verbatim quote checks.
/// </summary>
public sealed class KnowledgeExtractor : IKnowledgeExtractor
{
    public const int MaxExtractionChunks = 20;
    public const int MaxExtractionChars = 12_000;
    private const int MaxExistingHints = 50;

    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly Func<int, TimeSpan>? _jitterProvider;

    public KnowledgeExtractor()
        : this(null, null)
    {
    }

    internal KnowledgeExtractor(
        Func<TimeSpan, CancellationToken, Task>? delayOverride,
        Func<int, TimeSpan>? jitterProvider = null)
    {
        _delayAsync = delayOverride ?? ((d, ct) => Task.Delay(d, ct));
        _jitterProvider = jitterProvider;
    }

    public async Task<KnowledgeExtractionResult> ExtractAsync(
        IAiProvider provider,
        string model,
        IReadOnlyList<SourceChunkInput> chunks,
        IReadOnlyList<KnowledgeEntity>? existingEntities = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(chunks);

        if (chunks.Count == 0)
        {
            return new KnowledgeExtractionResult(
                Array.Empty<ExtractedKnowledgeEntityCandidate>(),
                Array.Empty<ExtractedKnowledgeFactCandidate>(),
                0, 0, 0, model);
        }

        if (chunks.Count > MaxExtractionChunks)
        {
            throw new ArgumentException($"Extraction window cannot exceed {MaxExtractionChunks} chunks per request.", nameof(chunks));
        }

        var totalChars = chunks.Sum(c => c.Content?.Length ?? 0);
        if (totalChars > MaxExtractionChars)
        {
            throw new ArgumentException($"Extraction input exceeds maximum character limit ({MaxExtractionChars} characters).", nameof(chunks));
        }

        var (baseSystemPrompt, baseUserPrompt) = BuildPrompt(chunks, existingEntities);
        var cumulativePromptTokens = 0;
        var cumulativeCompletionTokens = 0;
        var cumulativeTotalTokens = 0;
        var requestCount = 0;
        var transientRetryCount = 0;
        var repairCount = 0;
        var lastModelUsed = model;
        string? lastStructuralError = null;
        Exception? lastStructuralException = null;

        for (var repairTurn = 0; repairTurn <= AiRetryPolicy.MaxRepairAttempts; repairTurn++)
        {
            var (systemPrompt, userPrompt) = repairTurn == 0
                ? (baseSystemPrompt, baseUserPrompt)
                : BuildRepairPrompt(repairTurn, lastStructuralError ?? "Validation failed.", baseSystemPrompt, baseUserPrompt);
            if (repairTurn > 0)
            {
                repairCount++;
            }

            var request = new AiRequest(
                Model: model,
                SystemPrompt: systemPrompt,
                UserPrompt: userPrompt,
                MaxTokens: 4096,
                Temperature: 0.2);

            AiResponse response;
            var transientAttempt = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                requestCount++;
                if (transientAttempt > 0)
                {
                    transientRetryCount++;
                }

                try
                {
                    response = await provider.CompleteAsync(request, ct);
                    break;
                }
                catch (AiProviderError ex) when (ex.ErrorCode == AiErrorCode.InvalidApiKey)
                {
                    throw;
                }
                catch (AiProviderError ex)
                {
                    cumulativePromptTokens += ex.PromptTokens;
                    cumulativeCompletionTokens += ex.CompletionTokens;
                    cumulativeTotalTokens += ex.TotalTokens;
                    if (!string.IsNullOrWhiteSpace(ex.ModelUsed))
                    {
                        lastModelUsed = ex.ModelUsed;
                    }

                    var decision = AiRetryPolicy.EvaluateTransientRetry(
                        ex.ErrorCode,
                        ex.RetryAfter,
                        transientAttempt,
                        TimeSpan.FromMinutes(30),
                        _jitterProvider);

                    if (!decision.ShouldRetry)
                    {
                        throw new KnowledgeExtractionException(
                            ex.Message,
                            cumulativePromptTokens,
                            cumulativeCompletionTokens,
                            cumulativeTotalTokens,
                            lastModelUsed,
                            ex,
                            requestCount,
                            transientRetryCount,
                            repairCount);
                    }

                    await _delayAsync(decision.Delay, ct);
                    transientAttempt++;
                }
            }

            cumulativePromptTokens += response.PromptTokens;
            cumulativeCompletionTokens += response.CompletionTokens;
            cumulativeTotalTokens += response.TotalTokens;
            if (!string.IsNullOrWhiteSpace(response.ModelUsed))
            {
                lastModelUsed = response.ModelUsed;
            }

            if (response.FinishReason == FinishReason.ContentFiltered)
            {
                throw new KnowledgeExtractionException(
                    "Knowledge extraction response was blocked by content filter.",
                    cumulativePromptTokens,
                    cumulativeCompletionTokens,
                    cumulativeTotalTokens,
                    lastModelUsed,
                    requestCount: requestCount,
                    transientRetryCount: transientRetryCount,
                    repairCount: repairCount);
            }

            if (response.FinishReason == FinishReason.MaxTokens)
            {
                lastStructuralError = "Knowledge extraction output was truncated because MaxTokens limit was reached.";
                lastStructuralException = null;
                continue;
            }

            if (response.FinishReason != FinishReason.Stop)
            {
                lastStructuralError = $"Knowledge extraction did not complete successfully (FinishReason: {response.FinishReason}).";
                lastStructuralException = null;
                continue;
            }

            try
            {
                var (entities, facts) = ParseAndValidateResponse(response.Content, chunks);
                return new KnowledgeExtractionResult(
                    entities,
                    facts,
                    cumulativePromptTokens,
                    cumulativeCompletionTokens,
                    cumulativeTotalTokens,
                    lastModelUsed,
                    requestCount,
                    transientRetryCount,
                    repairCount);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                lastStructuralError = $"Invalid knowledge schema or ungrounded evidence: {ex.Message}";
                lastStructuralException = ex;
            }
        }

        throw new KnowledgeExtractionException(
            lastStructuralError ?? "Knowledge extraction failed after maximum repair attempts.",
            cumulativePromptTokens,
            cumulativeCompletionTokens,
            cumulativeTotalTokens,
            lastModelUsed,
            lastStructuralException,
            requestCount,
            transientRetryCount,
            repairCount);
    }

    public static (string SystemPrompt, string UserPrompt) BuildRepairPrompt(
        int repairTurn,
        string validationError,
        string baseSystemPrompt,
        string baseUserPrompt)
    {
        var systemPrompt = baseSystemPrompt +
            $"\n\nREPAIR ATTEMPT #{repairTurn}: Previous output failed validation ({validationError}). " +
            "Return STRICT valid JSON object ONLY matching the exact schema, valid enum categories/factTypes, and exact verbatim evidenceQuote substrings from the supplied chunks.";
        var userPrompt =
            $"[REPAIR INSTRUCTIONS #{repairTurn}: Fix validation error: {validationError}]\n\n" +
            baseUserPrompt;
        return (systemPrompt, userPrompt);
    }

    public static (string SystemPrompt, string UserPrompt) BuildPrompt(
        IReadOnlyList<SourceChunkInput> chunks,
        IReadOnlyList<KnowledgeEntity>? existingEntities = null)
    {
        const string systemPrompt =
            "You are a grounded knowledge & action-item extraction engine for a work workspace.\n" +
            "Extract: (1) key entities (Person, Project, Concept, Organization, System, Document, Other), and (2) grounded facts (Decision, ActionItem, Definition, Constraint, Event, Rule, Other).\n" +
            "Every item MUST cite its exact evidence chunk (`evidenceChunkOrder` / `evidenceChunkStableId` from the supplied chunks) and an exact verbatim `evidenceQuote` copied from that chunk.\n" +
            "Return STRICT JSON ONLY with no prose outside the JSON object:\n" +
            "{\"entities\":[{\"canonicalName\":\"string\",\"category\":\"Person|Project|Concept|Organization|System|Document|Other\",\"aliases\":[\"string\"],\"summary\":\"string|null\",\"evidenceChunkOrder\":0,\"evidenceChunkStableId\":\"string\",\"evidenceQuote\":\"string\"}]," +
            "\"facts\":[{\"factKey\":\"string\",\"factType\":\"Decision|ActionItem|Definition|Constraint|Event|Rule|Other\",\"summary\":\"string\",\"suggestedDueDate\":\"YYYY-MM-DD|null\",\"evidenceChunkOrder\":0,\"evidenceChunkStableId\":\"string\",\"evidenceQuote\":\"string\"}]}";

        var sb = new StringBuilder();
        sb.AppendLine("--- KNOWLEDGE EXTRACTION ---");
        sb.AppendLine();

        if (existingEntities != null && existingEntities.Count > 0)
        {
            sb.AppendLine("--- EXISTING ENTITIES (KEEP CONSISTENT; ONLY REPORT GENUINELY EVIDENCED ITEMS) ---");
            foreach (var existing in existingEntities.Take(MaxExistingHints))
            {
                sb.AppendLine($"- {KnowledgeNormalizer.SanitizeForPrompt(existing.CanonicalName)} [{existing.Category}]");
            }
            sb.AppendLine();
        }

        sb.AppendLine("--- DOCUMENT CHUNKS ---");
        foreach (var chunk in chunks)
        {
            if (!string.IsNullOrWhiteSpace(chunk.Content))
            {
                sb.AppendLine($"[CHUNK:{chunk.Order} | ID:{chunk.StableId}] {chunk.Content.Trim()}");
            }
        }

        return (systemPrompt, sb.ToString().TrimEnd());
    }

    public static (
        IReadOnlyList<ExtractedKnowledgeEntityCandidate> Entities,
        IReadOnlyList<ExtractedKnowledgeFactCandidate> Facts)
        ParseAndValidateResponse(string content, IReadOnlyList<SourceChunkInput> suppliedChunks)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidOperationException("Extraction response was empty.");
        }

        var byOrder = suppliedChunks.ToDictionary(c => c.Order);
        var byStableId = suppliedChunks
            .Where(c => !string.IsNullOrWhiteSpace(c.StableId))
            .ToDictionary(c => c.StableId, StringComparer.OrdinalIgnoreCase);

        var jsonText = ExtractJsonObjectPayload(content);
        using var doc = JsonDocument.Parse(jsonText);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("Root JSON value must be an object containing an 'entities' array.");
        }

        var root = doc.RootElement;
        if (!root.TryGetProperty("entities", out var entitiesEl) || entitiesEl.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("Root JSON object must include an 'entities' array.");
        }

        var entitiesByKey = new Dictionary<string, ExtractedKnowledgeEntityCandidate>(StringComparer.Ordinal);
        foreach (var item in entitiesEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException("Every element in 'entities' must be a JSON object.");
            }

            var nameRaw = ReadRequiredString(item, "canonicalName", "entities");
            if (!KnowledgeNormalizer.TryValidateTerm(nameRaw, "entities.canonicalName", out var canonicalName, out var normName, out var err1))
            {
                throw new InvalidOperationException(err1);
            }

            var categoryRaw = ReadRequiredString(item, "category", "entities");
            if (!KnowledgeNormalizer.TryParseCategory(categoryRaw, out var category))
            {
                throw new InvalidOperationException($"Invalid entity category '{categoryRaw}'.");
            }

            var rawAliases = ReadStrictOptionalStringArray(item, "aliases", "entities");
            if (!KnowledgeNormalizer.TryValidateAliases(canonicalName, rawAliases, out var aliases, out var aliasErr))
            {
                throw new InvalidOperationException(aliasErr);
            }

            var summaryRaw = ReadStrictOptionalString(item, "summary", "entities");
            if (!KnowledgeNormalizer.TryValidateOptionalText(summaryRaw, "entities.summary", KnowledgeNormalizer.MaxSummaryLength, out var summary, out var sumErr))
            {
                throw new InvalidOperationException(sumErr);
            }

            var (evidenceChunk, quote) = ResolveAndValidateEvidence(item, "entities", byOrder, byStableId);

            var normChunkContent = KnowledgeNormalizer.NormalizeKey(evidenceChunk.Content);
            var termMatched = KnowledgeNormalizer.MatchesNormalizedTerm(normChunkContent, normName)
                || aliases.Any(a => KnowledgeNormalizer.MatchesNormalizedTerm(normChunkContent, KnowledgeNormalizer.NormalizeKey(a)));
            if (!termMatched)
            {
                throw new InvalidOperationException($"Entity '{canonicalName}' was not found in referenced chunk order {evidenceChunk.Order}.");
            }

            if (entitiesByKey.TryGetValue(normName, out var existing))
            {
                if (existing.Category != category)
                {
                    throw new InvalidOperationException($"Conflicting duplicate entity candidates for '{canonicalName}' in extraction response.");
                }

                if (!KnowledgeNormalizer.TryValidateAliases(existing.CanonicalName, existing.Aliases.Concat(aliases), out var mergedAliases, out var mergeAliasErr))
                {
                    throw new InvalidOperationException(mergeAliasErr);
                }

                var upgradeEvidence = string.IsNullOrWhiteSpace(existing.EvidenceQuote) && !string.IsNullOrWhiteSpace(quote);
                entitiesByKey[normName] = existing with
                {
                    Aliases = mergedAliases,
                    Summary = existing.Summary ?? summary,
                    EvidenceChunkId = upgradeEvidence ? evidenceChunk.Id : existing.EvidenceChunkId,
                    EvidenceChunkStableId = upgradeEvidence ? evidenceChunk.StableId : existing.EvidenceChunkStableId,
                    EvidenceChunkOrder = upgradeEvidence ? evidenceChunk.Order : existing.EvidenceChunkOrder,
                    EvidenceQuote = upgradeEvidence ? quote : existing.EvidenceQuote
                };
            }
            else
            {
                entitiesByKey[normName] = new ExtractedKnowledgeEntityCandidate(
                    canonicalName,
                    normName,
                    category,
                    aliases,
                    summary,
                    evidenceChunk.Id,
                    evidenceChunk.StableId,
                    evidenceChunk.Order,
                    quote);
            }
        }

        var factsByKey = new Dictionary<string, ExtractedKnowledgeFactCandidate>(StringComparer.Ordinal);
        if (root.TryGetProperty("facts", out var factsEl))
        {
            if (factsEl.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("'facts' must be a JSON array when present.");
            }

            foreach (var item in factsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException("Every element in 'facts' must be a JSON object.");
                }

                var keyRaw = ReadRequiredString(item, "factKey", "facts");
                if (!KnowledgeNormalizer.TryValidateTerm(keyRaw, "facts.factKey", out var factKey, out var normFactKey, out var keyErr))
                {
                    throw new InvalidOperationException(keyErr);
                }

                var typeRaw = ReadRequiredString(item, "factType", "facts");
                if (!KnowledgeNormalizer.TryParseFactType(typeRaw, out var factType))
                {
                    throw new InvalidOperationException($"Invalid factType '{typeRaw}'.");
                }

                var summaryRaw = ReadRequiredString(item, "summary", "facts");
                if (!KnowledgeNormalizer.TryValidateOptionalText(summaryRaw, "facts.summary", KnowledgeNormalizer.MaxSummaryLength, out var summary, out var sumErr) || string.IsNullOrEmpty(summary))
                {
                    throw new InvalidOperationException(sumErr ?? "facts.summary is required.");
                }

                DateTime? suggestedDueDate = null;
                var dueRaw = ReadStrictOptionalString(item, "suggestedDueDate", "facts");
                if (!string.IsNullOrWhiteSpace(dueRaw))
                {
                    if (!DateTimeOffset.TryParse(dueRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedDue))
                    {
                        throw new InvalidOperationException($"Invalid facts.suggestedDueDate '{dueRaw}'.");
                    }
                    suggestedDueDate = parsedDue.UtcDateTime;
                }

                var (evidenceChunk, quote) = ResolveAndValidateEvidence(item, "facts", byOrder, byStableId);

                if (factsByKey.TryGetValue(normFactKey, out var existingFact))
                {
                    if (existingFact.FactType != factType ||
                        !string.Equals(
                            KnowledgeNormalizer.NormalizeKey(existingFact.Summary),
                            KnowledgeNormalizer.NormalizeKey(summary),
                            StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException($"Conflicting duplicate fact candidates for '{factKey}' in extraction response.");
                    }

                    if (string.IsNullOrWhiteSpace(existingFact.EvidenceQuote) && !string.IsNullOrWhiteSpace(quote))
                    {
                        factsByKey[normFactKey] = existingFact with
                        {
                            EvidenceChunkId = evidenceChunk.Id,
                            EvidenceChunkStableId = evidenceChunk.StableId,
                            EvidenceChunkOrder = evidenceChunk.Order,
                            EvidenceQuote = quote
                        };
                    }
                }
                else
                {
                    factsByKey[normFactKey] = new ExtractedKnowledgeFactCandidate(
                        factKey,
                        normFactKey,
                        factType,
                        summary,
                        suggestedDueDate,
                        evidenceChunk.Id,
                        evidenceChunk.StableId,
                        evidenceChunk.Order,
                        quote);
                }
            }
        }

        return (entitiesByKey.Values.ToList(), factsByKey.Values.ToList());
    }

    private static (SourceChunkInput Chunk, string? Quote) ResolveAndValidateEvidence(
        JsonElement item,
        string section,
        IReadOnlyDictionary<int, SourceChunkInput> byOrder,
        IReadOnlyDictionary<string, SourceChunkInput> byStableId)
    {
        int? order = null;
        if (item.TryGetProperty("evidenceChunkOrder", out var ordProp) && ordProp.ValueKind != JsonValueKind.Null)
        {
            if (ordProp.ValueKind != JsonValueKind.Number || !ordProp.TryGetInt32(out var ordVal) || ordVal < 0)
            {
                throw new InvalidOperationException($"{section}.evidenceChunkOrder must be a non-negative integer.");
            }
            order = ordVal;
        }

        var stableId = ReadStrictOptionalString(item, "evidenceChunkStableId", section);

        if (!order.HasValue && string.IsNullOrWhiteSpace(stableId))
        {
            throw new InvalidOperationException($"{section} item must specify evidenceChunkOrder or evidenceChunkStableId.");
        }

        SourceChunkInput? byOrdChunk = null;
        if (order.HasValue && !byOrder.TryGetValue(order.Value, out byOrdChunk))
        {
            throw new InvalidOperationException($"{section} referenced evidenceChunkOrder {order.Value} which does not exist in the supplied source window.");
        }

        SourceChunkInput? byStableChunk = null;
        if (!string.IsNullOrWhiteSpace(stableId) && !byStableId.TryGetValue(stableId, out byStableChunk))
        {
            throw new InvalidOperationException($"{section} referenced evidenceChunkStableId '{stableId}' which does not exist in the supplied source window.");
        }

        if (byOrdChunk != null && byStableChunk != null && byOrdChunk.Id != byStableChunk.Id)
        {
            throw new InvalidOperationException($"{section} evidenceChunkOrder ({order}) and evidenceChunkStableId ('{stableId}') refer to different chunks.");
        }

        var matched = byOrdChunk ?? byStableChunk!;

        var rawQuote = ReadStrictOptionalString(item, "evidenceQuote", section);
        if (!KnowledgeNormalizer.TryValidateOptionalText(rawQuote, $"{section}.evidenceQuote", KnowledgeNormalizer.MaxEvidenceQuoteLength, out var cleanQuote, out var qErr))
        {
            throw new InvalidOperationException(qErr);
        }

        if (!string.IsNullOrWhiteSpace(cleanQuote) && !KnowledgeNormalizer.MatchesNormalizedQuote(matched.Content, cleanQuote))
        {
            throw new InvalidOperationException($"{section}.evidenceQuote does not match content of chunk order {matched.Order}.");
        }

        return (matched, cleanQuote);
    }

    private static string ExtractJsonObjectPayload(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = trimmed.IndexOf('\n');
            var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewline >= 0 && lastFence > firstNewline)
            {
                trimmed = trimmed[(firstNewline + 1)..lastFence].Trim();
            }
            else
            {
                throw new InvalidOperationException("Unterminated markdown JSON fence.");
            }
        }

        if (!trimmed.StartsWith('{') || !trimmed.EndsWith('}'))
        {
            throw new InvalidOperationException("Extraction response must be a valid JSON object.");
        }

        return trimmed;
    }

    private static string ReadRequiredString(JsonElement obj, string propName, string section)
    {
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException($"{section}.{propName} is required and must be a string.");
        }

        var val = prop.GetString();
        if (string.IsNullOrWhiteSpace(val))
        {
            throw new InvalidOperationException($"{section}.{propName} cannot be blank.");
        }

        return val;
    }

    private static string? ReadStrictOptionalString(JsonElement obj, string propName, string section)
    {
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException($"{section}.{propName} must be a string or null.");
        }

        return prop.GetString();
    }

    private static IReadOnlyList<string> ReadStrictOptionalStringArray(JsonElement obj, string propName, string section)
    {
        if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind == JsonValueKind.Null)
        {
            return Array.Empty<string>();
        }

        if (prop.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException($"{section}.{propName} must be an array of strings.");
        }

        var list = new List<string>();
        foreach (var el in prop.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.String)
            {
                throw new InvalidOperationException($"Every element of {section}.{propName} must be a string.");
            }
            if (el.GetString() is { } s)
            {
                list.Add(s);
            }
        }
        return list;
    }
}
