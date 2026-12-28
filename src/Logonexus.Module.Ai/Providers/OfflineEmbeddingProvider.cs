using System.Text.RegularExpressions;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Core.Services;

namespace Logonexus.Module.Ai.Providers;

/// <summary>
/// Deterministic normalized semantic projection for offline use implementing IEmbeddingProvider (ADR-003).
/// Uses shared word and trigram FNV-1a projections so lexically related texts yield high cosine similarity cleanly.
/// </summary>
public sealed partial class OfflineEmbeddingProvider : IEmbeddingProvider
{
    public const int VectorDimensions = 128;

    public Task<EmbeddingResponse> EmbedAsync(EmbeddingRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var model = string.IsNullOrWhiteSpace(request.Model)
            ? AiProviderDefaults.DefaultMockEmbeddingModel
            : request.Model.Trim();

        var vectors = new List<float[]>(request.Inputs.Count);
        var totalTokens = 0;

        foreach (var text in request.Inputs)
        {
            ct.ThrowIfCancellationRequested();
            vectors.Add(ComputeDeterministicVector(text));
            totalTokens += Math.Max(1, (text?.Length ?? 0) / 4);
        }

        return Task.FromResult(new EmbeddingResponse(vectors, totalTokens, model));
    }

    public static float[] ComputeDeterministicVector(string? rawText)
    {
        var vec = new float[VectorDimensions];
        var normalized = TextNormalizationHelpers.NormalizeKey(rawText);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return vec;
        }

        var hasSignal = false;
        foreach (Match match in WordRegex().Matches(normalized))
        {
            var word = match.Value;
            ProjectFeature(vec, $"w:{word}", weight: 2.0f);
            hasSignal = true;

            if (word.Length >= 3)
            {
                for (var i = 0; i <= word.Length - 3; i++)
                {
                    ProjectFeature(vec, $"g:{word.Substring(i, 3)}", weight: 0.7f);
                }
            }
        }

        if (!hasSignal)
        {
            ProjectFeature(vec, normalized, 1.0f);
        }

        var normSq = 0.0;
        for (var i = 0; i < VectorDimensions; i++)
        {
            normSq += vec[i] * (double)vec[i];
        }

        if (normSq > 0)
        {
            var invNorm = (float)(1.0 / Math.Sqrt(normSq));
            for (var i = 0; i < VectorDimensions; i++)
            {
                vec[i] *= invNorm;
            }
        }

        return vec;
    }

    private static void ProjectFeature(float[] vec, string feature, float weight)
    {
        var hash = 2166136261u;
        foreach (var ch in feature)
        {
            hash ^= ch;
            hash *= 16777619u;
        }

        var idx = (int)(hash % VectorDimensions);
        var sign = ((hash >> 15) & 1u) == 0 ? 1.0f : -1.0f;
        vec[idx] += sign * weight;
    }

    [GeneratedRegex(@"[\p{L}\p{N}_]+")]
    private static partial Regex WordRegex();
}
