using System.Text.RegularExpressions;
using Logonexus.Core.Services;

namespace Logonexus.Module.Documents.Search;

public sealed record HybridRankedCandidate<T>(
    T Item,
    double CombinedScore,
    double LexicalScore,
    double VectorScore);

/// <summary>
/// Shared Reciprocal Rank Fusion (RRF), cosine similarity, lexical fallback scoring,
/// and snippet extraction helpers for Workspace Hybrid Search & RAG retrieval (ADR-009).
/// </summary>
public static partial class HybridSearchScorer
{
    public const int RrfK = 60;

    public static IReadOnlyList<string> TokenizeQuery(string? query)
    {
        var norm = TextNormalizationHelpers.NormalizeKey(query);
        if (string.IsNullOrWhiteSpace(norm))
        {
            return Array.Empty<string>();
        }

        var tokens = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in QueryWordRegex().Matches(norm))
        {
            if (seen.Add(match.Value))
            {
                tokens.Add(match.Value);
            }
        }

        return tokens;
    }

    public static double ComputeCosineSimilarity(float[]? a, float[]? b)
    {
        if (a is null || b is null || a.Length == 0 || a.Length != b.Length)
        {
            return 0.0;
        }

        double dot = 0, normA = 0, normB = 0;
        for (var i = 0; i < a.Length; i++)
        {
            var va = (double)a[i];
            var vb = (double)b[i];
            dot += va * vb;
            normA += va * va;
            normB += vb * vb;
        }

        if (normA <= 0 || normB <= 0)
        {
            return 0.0;
        }

        var sim = dot / (Math.Sqrt(normA) * Math.Sqrt(normB));
        return Math.Clamp(sim, -1.0, 1.0);
    }

    public static double ComputeLexicalScore(
        string normalizedQuery,
        IReadOnlyList<string> queryTokens,
        string? titleOrLabel,
        string? content)
    {
        if (string.IsNullOrWhiteSpace(normalizedQuery) || queryTokens.Count == 0)
        {
            return 0.0;
        }

        var normTitle = TextNormalizationHelpers.NormalizeKey(titleOrLabel);
        var normBody = TextNormalizationHelpers.NormalizeKey(content);

        var matchedTokens = 0;
        var titleHits = 0;
        foreach (var tok in queryTokens)
        {
            var inTitle = normTitle.Contains(tok, StringComparison.Ordinal);
            var inBody = !inTitle && normBody.Contains(tok, StringComparison.Ordinal);
            if (inTitle || inBody)
            {
                matchedTokens++;
            }
            if (inTitle)
            {
                titleHits++;
            }
        }

        if (matchedTokens == 0)
        {
            return 0.0;
        }

        var coverage = matchedTokens / (double)queryTokens.Count;
        var phraseBoost = normBody.Contains(normalizedQuery, StringComparison.Ordinal)
            || normTitle.Contains(normalizedQuery, StringComparison.Ordinal)
            ? 0.25
            : 0.0;
        var titleBoost = (titleHits / (double)queryTokens.Count) * 0.2;

        return Math.Min(1.0, coverage * 0.75 + phraseBoost + titleBoost);
    }

    public static IReadOnlyList<HybridRankedCandidate<T>> RankHybrid<T>(
        IReadOnlyList<(T Item, double LexicalScore, float[]? Embedding)> items,
        float[]? queryEmbedding,
        double minScoreThreshold = 0.01)
    {
        if (items.Count == 0)
        {
            return Array.Empty<HybridRankedCandidate<T>>();
        }

        var hasQueryVector = queryEmbedding is { Length: > 0 };
        var scored = items.Select((entry, idx) =>
        {
            var vecScore = hasQueryVector && entry.Embedding is { Length: > 0 }
                ? Math.Max(0.0, ComputeCosineSimilarity(queryEmbedding, entry.Embedding))
                : 0.0;
            return (Idx: idx, entry.Item, LexScore: Math.Max(0.0, entry.LexicalScore), VecScore: vecScore);
        }).ToList();

        // Candidate indices are dense, so arrays preserve rank lookup without hashing.
        var lexOrder = new int[items.Count];
        var vecOrder = new int[items.Count];
        Array.Fill(lexOrder, -1);
        Array.Fill(vecOrder, -1);
        var rank = 0;
        foreach (var entry in scored.Where(s => s.LexScore > 0).OrderByDescending(s => s.LexScore))
            lexOrder[entry.Idx] = rank++;
        rank = 0;
        foreach (var entry in scored.Where(s => s.VecScore > 0.08).OrderByDescending(s => s.VecScore))
            vecOrder[entry.Idx] = rank++;

        var ranked = new List<HybridRankedCandidate<T>>();
        foreach (var entry in scored)
        {
            var lRank = lexOrder[entry.Idx];
            var hasLex = lRank >= 0;
            var vRank = vecOrder[entry.Idx];
            var hasVec = vRank >= 0;

            if (!hasLex && !hasVec)
            {
                continue;
            }

            var rrfLex = hasLex ? 1.0 / (RrfK + lRank + 1) : 0.0;
            var rrfVec = hasVec ? 1.0 / (RrfK + vRank + 1) : 0.0;
            var rawBlend = (entry.LexScore * 0.55) + (entry.VecScore * 0.45) + ((rrfLex + rrfVec) * 15.0);

            if (rawBlend < minScoreThreshold)
            {
                continue;
            }

            ranked.Add(new HybridRankedCandidate<T>(entry.Item, rawBlend, entry.LexScore, entry.VecScore));
        }

        return ranked
            .OrderByDescending(r => r.CombinedScore)
            .ThenByDescending(r => r.LexicalScore)
            .ToList();
    }

    public static string ExtractSnippet(string? text, IReadOnlyList<string> queryTokens, int maxLength = 240)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var clean = text.Replace("\r\n", "\n").Trim();
        if (clean.Length <= maxLength)
        {
            return clean;
        }

        var hitIndex = -1;
        foreach (var token in queryTokens)
        {
            var idx = clean.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0 && (hitIndex < 0 || idx < hitIndex))
            {
                hitIndex = idx;
            }
        }

        var start = hitIndex > 40 ? Math.Max(0, hitIndex - 40) : 0;
        var length = Math.Min(maxLength, clean.Length - start);

        if (start > 0 && char.IsLowSurrogate(clean[start]))
        {
            start++;
            length = Math.Min(maxLength, clean.Length - start);
        }

        var slice = clean.Substring(start, length);
        if (slice.Length > 0 && char.IsHighSurrogate(slice[^1]))
        {
            slice = slice[..^1];
        }

        var prefix = start > 0 ? "…" : string.Empty;
        var suffix = start + slice.Length < clean.Length ? "…" : string.Empty;
        return $"{prefix}{slice.Trim()}{suffix}";
    }

    [GeneratedRegex(@"[\p{L}\p{N}_]+")]
    private static partial Regex QueryWordRegex();
}
