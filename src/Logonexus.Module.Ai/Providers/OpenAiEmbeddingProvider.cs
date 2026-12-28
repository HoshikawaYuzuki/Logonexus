using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Core.Services;

namespace Logonexus.Module.Ai.Providers;

/// <summary>
/// OpenAI Embeddings API adapter using fixed upstream endpoint (SSRF-safe).
/// </summary>
public sealed class OpenAiEmbeddingProvider : IEmbeddingProvider
{
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;

    public OpenAiEmbeddingProvider(HttpClient httpClient, string apiKey)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _apiKey = !string.IsNullOrWhiteSpace(apiKey)
            ? apiKey.Trim()
            : throw new ArgumentException("API key cannot be empty.", nameof(apiKey));
    }

    public async Task<EmbeddingResponse> EmbedAsync(EmbeddingRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var model = string.IsNullOrWhiteSpace(request.Model)
            ? AiProviderDefaults.DefaultOpenAiEmbeddingModel
            : request.Model.Trim();

        if (request.Inputs.Count == 0)
        {
            return new EmbeddingResponse(Array.Empty<float[]>(), 0, model);
        }

        var inputArray = new JsonArray();
        foreach (var text in request.Inputs)
        {
            inputArray.Add(text ?? string.Empty);
        }

        var payload = new JsonObject
        {
            ["model"] = model,
            ["input"] = inputArray
        };

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, AiProviderDefaults.FixedOpenAiEmbeddingsEndpoint)
        {
            Content = JsonContent.Create(payload)
        };
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

        using var httpResponse = await AiHttpProviderHelpers.SendWithProviderHandlingAsync(_httpClient, httpRequest, "OpenAI", ct);
        if (!httpResponse.IsSuccessStatusCode)
        {
            var errorBody = await AiHttpProviderHelpers.ReadBodyWithProviderHandlingAsync(httpResponse.Content, "OpenAI", ct);
            throw AiHttpProviderHelpers.MapHttpError(httpResponse, errorBody, "OpenAI", model);
        }

        using var doc = await AiHttpProviderHelpers.ParseJsonResponseAsync(httpResponse.Content, "OpenAI", ct);
        var root = doc.RootElement;

        var totalTokens = 0;
        if (root.TryGetProperty("usage", out var usageEl)
            && usageEl.TryGetProperty("total_tokens", out var ttEl))
        {
            totalTokens = ttEl.GetInt32();
        }

        if (!root.TryGetProperty("data", out var dataEl)
            || dataEl.GetArrayLength() != request.Inputs.Count)
        {
            throw new AiProviderError(AiErrorCode.Unknown, "OpenAI embeddings response returned mismatched data array.");
        }

        var indexed = new SortedDictionary<int, float[]>();
        foreach (var item in dataEl.EnumerateArray())
        {
            var index = item.TryGetProperty("index", out var idxEl) ? idxEl.GetInt32() : indexed.Count;
            if (!item.TryGetProperty("embedding", out var embEl))
            {
                throw new AiProviderError(AiErrorCode.Unknown, "OpenAI embedding item omitted 'embedding' array.");
            }

            var vec = new float[embEl.GetArrayLength()];
            var i = 0;
            foreach (var v in embEl.EnumerateArray())
            {
                vec[i++] = v.GetSingle();
            }
            indexed[index] = vec;
        }

        var actualModel = root.TryGetProperty("model", out var mEl) ? mEl.GetString() : null;
        var effectiveModel = !string.IsNullOrWhiteSpace(actualModel) ? actualModel : model;

        return new EmbeddingResponse(indexed.Values.ToList(), totalTokens, effectiveModel);
    }
}
