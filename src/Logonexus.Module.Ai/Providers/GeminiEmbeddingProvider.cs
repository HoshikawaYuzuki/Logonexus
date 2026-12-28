using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Core.Services;

namespace Logonexus.Module.Ai.Providers;

/// <summary>
/// Google Gemini batchEmbedContents adapter using fixed upstream endpoint (SSRF-safe).
/// </summary>
public sealed class GeminiEmbeddingProvider : IEmbeddingProvider
{
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;

    public GeminiEmbeddingProvider(HttpClient httpClient, string apiKey)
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

        if (request.Inputs.Count == 0)
        {
            var emptyModel = string.IsNullOrWhiteSpace(request.Model)
                ? AiProviderDefaults.DefaultGeminiEmbeddingModel
                : request.Model.Trim();
            return new EmbeddingResponse(Array.Empty<float[]>(), 0, emptyModel);
        }

        var model = string.IsNullOrWhiteSpace(request.Model)
            ? AiProviderDefaults.DefaultGeminiEmbeddingModel
            : request.Model.Trim();
        var endpoint = $"{AiProviderDefaults.FixedGeminiEndpointBase}/{Uri.EscapeDataString(model)}:batchEmbedContents";

        var reqArray = new JsonArray();
        var approxTokens = 0;
        foreach (var text in request.Inputs)
        {
            var safeText = text ?? string.Empty;
            approxTokens += Math.Max(1, safeText.Length / 4);
            reqArray.Add(new JsonObject
            {
                ["model"] = $"models/{model}",
                ["content"] = new JsonObject
                {
                    ["parts"] = new JsonArray
                    {
                        new JsonObject { ["text"] = safeText }
                    }
                }
            });
        }

        var payload = new JsonObject { ["requests"] = reqArray };
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(payload)
        };
        httpRequest.Headers.TryAddWithoutValidation("x-goog-api-key", _apiKey);

        using var httpResponse = await AiHttpProviderHelpers.SendWithProviderHandlingAsync(_httpClient, httpRequest, "Gemini", ct);
        if (!httpResponse.IsSuccessStatusCode)
        {
            var errorBody = await AiHttpProviderHelpers.ReadBodyWithProviderHandlingAsync(httpResponse.Content, "Gemini", ct);
            throw AiHttpProviderHelpers.MapHttpError(httpResponse, errorBody, "Gemini", model);
        }

        using var doc = await AiHttpProviderHelpers.ParseJsonResponseAsync(httpResponse.Content, "Gemini", ct);
        if (!doc.RootElement.TryGetProperty("embeddings", out var embeddingsEl)
            || embeddingsEl.GetArrayLength() != request.Inputs.Count)
        {
            throw new AiProviderError(AiErrorCode.Unknown, "Gemini batchEmbedContents returned mismatched embedding count.");
        }

        var vectors = new List<float[]>(request.Inputs.Count);
        foreach (var embObj in embeddingsEl.EnumerateArray())
        {
            if (!embObj.TryGetProperty("values", out var valsEl))
            {
                throw new AiProviderError(AiErrorCode.Unknown, "Gemini embedding item omitted 'values' array.");
            }

            var vec = new float[valsEl.GetArrayLength()];
            var idx = 0;
            foreach (var v in valsEl.EnumerateArray())
            {
                vec[idx++] = v.GetSingle();
            }
            vectors.Add(vec);
        }

        return new EmbeddingResponse(vectors, approxTokens, model);
    }
}
