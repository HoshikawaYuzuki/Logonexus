using System.Text;
using System.Text.Json;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Services;

namespace Logonexus.Module.Ai.Services;

public sealed record QaContextSource(
    string SourceType,
    Guid SourceId,
    Guid? DocumentCollectionId,
    string? SourceFileName,
    int? ChunkOrder,
    string? Title,
    string Text);

public sealed record GroundedQaCitation(
    string SourceType,
    Guid SourceId,
    Guid? DocumentCollectionId,
    string? SourceFileName,
    int? ChunkOrder,
    string? Title,
    string Quote);

public sealed record KnowledgeQaResult(
    string Answer,
    bool Grounded,
    IReadOnlyList<GroundedQaCitation> Citations,
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    string ModelUsed,
    int RequestCount);

public interface IKnowledgeQaService
{
    Task<KnowledgeQaResult> AnswerQuestionAsync(
        IAiProvider provider,
        string model,
        string question,
        IReadOnlyList<QaContextSource> contextSources,
        int maxTokens,
        double temperature,
        CancellationToken ct = default);
}

public sealed class KnowledgeQaService : IKnowledgeQaService
{
    private const string SystemPrompt =
        """
        You are the Logonexus Grounded Workspace Q&A assistant.
        Answer the user's question STRICTLY and ONLY using facts explicitly stated in the provided CONTEXT SOURCES.
        Return ONLY valid JSON:
        {
          "answer": "concise factual answer based strictly on context sources",
          "grounded": true,
          "citations": [
            { "sourceIndex": 0, "quote": "exact verbatim quote copied from SOURCE 0" }
          ]
        }
        Rules:
        - Every claim must cite at least one sourceIndex in [0 .. N-1] with a verbatim quote appearing inside that source.
        - If the provided context does NOT contain enough information to answer, respond with:
          "grounded": false, "citations": [], and clearly state that the workspace sources do not contain evidence to answer the question.
        - NEVER invent external facts or cite out-of-range source indices.
        """;

    private const string RepairHint =
        "Return strict JSON with keys 'answer' (non-empty string), 'grounded' (boolean), and 'citations' (array of { sourceIndex (valid int in range), quote (exact substring from that source) }).";

    public async Task<KnowledgeQaResult> AnswerQuestionAsync(
        IAiProvider provider,
        string model,
        string question,
        IReadOnlyList<QaContextSource> contextSources,
        int maxTokens,
        double temperature,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ArgumentNullException.ThrowIfNull(contextSources);

        if (contextSources.Count == 0)
        {
            return new KnowledgeQaResult(
                Answer: "No accessible documents or notes matched the selected scope to answer this question.",
                Grounded: false,
                Citations: Array.Empty<GroundedQaCitation>(),
                PromptTokens: 0,
                CompletionTokens: 0,
                TotalTokens: 0,
                ModelUsed: model,
                RequestCount: 0);
        }

        var cleanQuestion = AiStructuredExecution.SanitizePromptField(question, 2000);
        var userPrompt = BuildUserPrompt(cleanQuestion, contextSources);

        try
        {
            var result = await AiStructuredExecution.ExecuteAsync(
                provider,
                model,
                SystemPrompt,
                userPrompt,
                RepairHint,
                maxTokens,
                temperature,
                raw => ParseAndValidate(raw, contextSources),
                ct: ct);

            return new KnowledgeQaResult(
                Answer: result.Data.Answer,
                Grounded: result.Data.Grounded,
                Citations: result.Data.Citations,
                PromptTokens: result.PromptTokens,
                CompletionTokens: result.CompletionTokens,
                TotalTokens: result.TotalTokens,
                ModelUsed: result.ModelUsed,
                RequestCount: result.RequestCount);
        }
        catch (AiStructuredGenerationException ex) when (ex.ErrorCode == "AiInvalidStructuredOutput")
        {
            return new KnowledgeQaResult(
                Answer: "The accessible workspace documents and notes could not be cited verbatim to answer this question reliably.",
                Grounded: false,
                Citations: Array.Empty<GroundedQaCitation>(),
                PromptTokens: ex.PromptTokens,
                CompletionTokens: ex.CompletionTokens,
                TotalTokens: ex.TotalTokens,
                ModelUsed: ex.ModelUsed,
                RequestCount: ex.RequestCount);
        }
    }

    private static string BuildUserPrompt(string cleanQuestion, IReadOnlyList<QaContextSource> sources)
    {
        var sb = new StringBuilder();
        sb.AppendLine("--- KNOWLEDGE QA ---");
        sb.AppendLine($"QUESTION: {cleanQuestion}");
        sb.AppendLine("--- CONTEXT SOURCES ---");

        for (var i = 0; i < sources.Count; i++)
        {
            var src = sources[i];
            var label = AiStructuredExecution.SanitizePromptField(src.Title ?? src.SourceFileName ?? src.SourceType, 160);
            var body = AiStructuredExecution.SanitizeMultilinePromptContent(src.Text, 3000);
            sb.AppendLine($"[SOURCE:{i} | TYPE:{src.SourceType} | LABEL:{label}]");
            sb.AppendLine(body);
        }

        return sb.ToString().TrimEnd();
    }

    private sealed record ParsedQaPayload(string Answer, bool Grounded, IReadOnlyList<GroundedQaCitation> Citations);

    private static ParsedQaPayload ParseAndValidate(string rawContent, IReadOnlyList<QaContextSource> sources)
    {
        using var doc = JsonDocument.Parse(AiStructuredExecution.ExtractJsonObjectPayload(rawContent));
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("Q&A response must be a JSON object.");
        }

        if (!root.TryGetProperty("answer", out var ansEl)
            || ansEl.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(ansEl.GetString()))
        {
            throw new InvalidOperationException("Q&A response requires non-empty 'answer'.");
        }

        var answer = ansEl.GetString()!.Trim();
        if (TextNormalizationHelpers.ContainsInvalidUtf16Surrogates(answer))
        {
            throw new InvalidOperationException("Q&A answer contains unpaired Unicode surrogates.");
        }

        var grounded = root.TryGetProperty("grounded", out var grEl)
            && grEl.ValueKind is JsonValueKind.True or JsonValueKind.False
            && grEl.GetBoolean();

        var validCitations = new List<GroundedQaCitation>();
        if (root.TryGetProperty("citations", out var citArr))
        {
            if (citArr.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("'citations' must be a JSON array.");
            }

            var seen = new HashSet<(int Index, string Quote)>();
            foreach (var item in citArr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (!item.TryGetProperty("sourceIndex", out var idxEl) || !idxEl.TryGetInt32(out var srcIdx))
                {
                    throw new InvalidOperationException("Each citation must provide integer 'sourceIndex'.");
                }

                if (srcIdx < 0 || srcIdx >= sources.Count)
                {
                    throw new InvalidOperationException($"Citation sourceIndex {srcIdx} is out of bounds (0..{sources.Count - 1}).");
                }

                var rawQuote = item.TryGetProperty("quote", out var qEl) && qEl.ValueKind == JsonValueKind.String
                    ? qEl.GetString()?.Trim()
                    : null;

                var source = sources[srcIdx];
                if (string.IsNullOrWhiteSpace(rawQuote))
                {
                    throw new InvalidOperationException($"Citation for sourceIndex {srcIdx} requires a non-empty verbatim 'quote'.");
                }

                var normSource = TextNormalizationHelpers.NormalizeKey(source.Text);
                var normPromptSource = TextNormalizationHelpers.NormalizeKey(
                    AiStructuredExecution.SanitizeMultilinePromptContent(source.Text, 3000));
                var normQuote = TextNormalizationHelpers.NormalizeKey(rawQuote);
                if (string.IsNullOrEmpty(normQuote)
                    || (!normSource.Contains(normQuote, StringComparison.Ordinal)
                        && !normPromptSource.Contains(normQuote, StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException($"Citation quote for sourceIndex {srcIdx} could not be grounded verbatim in source text.");
                }

                var boundedQuote = rawQuote.Length > 400 ? rawQuote[..400].Trim() : rawQuote;
                if (seen.Add((srcIdx, normQuote)))
                {
                    validCitations.Add(new GroundedQaCitation(
                        SourceType: source.SourceType,
                        SourceId: source.SourceId,
                        DocumentCollectionId: source.DocumentCollectionId,
                        SourceFileName: source.SourceFileName,
                        ChunkOrder: source.ChunkOrder,
                        Title: source.Title,
                        Quote: boundedQuote));
                }
            }
        }

        if (!grounded)
        {
            return new ParsedQaPayload(answer, false, Array.Empty<GroundedQaCitation>());
        }

        if (validCitations.Count == 0)
        {
            throw new InvalidOperationException("Grounded answer must include at least one verified citation.");
        }

        return new ParsedQaPayload(answer, true, validCitations);
    }
}
