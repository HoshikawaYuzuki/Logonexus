using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Core.Services;

namespace Logonexus.Module.Ai.Providers;

/// <summary>
/// Google Gemini API adapter implementing IAiProvider using fixed upstream endpoint (SSRF-safe).
/// </summary>
public sealed class GeminiProvider : IMultimodalAiProvider
{
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;

    public GeminiProvider(HttpClient httpClient, string apiKey)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _apiKey = !string.IsNullOrWhiteSpace(apiKey) ? apiKey.Trim() : throw new ArgumentException("API key cannot be empty.", nameof(apiKey));
    }

    public Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var parts = new JsonArray
        {
            new JsonObject { ["text"] = request.UserPrompt }
        };

        return SendPartsAsync(
            request.Model,
            request.SystemPrompt,
            parts,
            request.MaxTokens,
            request.Temperature,
            ct);
    }

    public Task<AiResponse> CompleteMultimodalAsync(MultimodalAiRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var parts = new JsonArray
        {
            new JsonObject { ["text"] = request.UserPrompt }
        };

        foreach (var attachment in request.Attachments)
        {
            parts.Add(new JsonObject
            {
                ["inlineData"] = new JsonObject
                {
                    ["mimeType"] = attachment.MimeType,
                    ["data"] = Convert.ToBase64String(attachment.Data)
                }
            });
        }

        return SendPartsAsync(
            request.Model,
            request.SystemPrompt,
            parts,
            request.MaxTokens,
            request.Temperature,
            ct);
    }

    private async Task<AiResponse> SendPartsAsync(
        string requestedModel,
        string systemPrompt,
        JsonArray userParts,
        int maxTokens,
        double temperature,
        CancellationToken ct)
    {
        var model = !string.IsNullOrWhiteSpace(requestedModel) ? requestedModel.Trim() : AiProviderDefaults.DefaultGeminiModel;
        var endpoint = $"{AiProviderDefaults.FixedGeminiEndpointBase}/{Uri.EscapeDataString(model)}:generateContent";

        var generationConfig = new JsonObject
        {
            ["maxOutputTokens"] = maxTokens
        };
        if (AiProviderDefaults.IsGemini3FlashFamily(model))
        {
            generationConfig["thinkingConfig"] = new JsonObject
            {
                ["thinkingLevel"] = "MINIMAL"
            };
        }
        if (AiProviderDefaults.SupportsGeminiCustomSampling(model))
        {
            generationConfig["temperature"] = temperature;
        }

        var payload = new JsonObject
        {
            ["contents"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = userParts
                }
            },
            ["generationConfig"] = generationConfig
        };

        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            payload["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray
                {
                    new JsonObject { ["text"] = systemPrompt }
                }
            };
        }

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(payload)
        };
        httpRequest.Headers.TryAddWithoutValidation("x-goog-api-key", _apiKey);

        using var httpResponse = await SendWithProviderHandlingAsync(httpRequest, ct);

        if (!httpResponse.IsSuccessStatusCode)
        {
            var errorBody = await ReadBodyWithProviderHandlingAsync(httpResponse.Content, ct);
            throw MapHttpError(httpResponse, errorBody, model);
        }

        JsonDocument doc;
        try
        {
            var stream = await ReadStreamWithProviderHandlingAsync(httpResponse.Content, ct);
            doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new AiProviderError(AiErrorCode.TransientUpstream, "Gemini API request timed out while reading response.", ex);
        }
        catch (TimeoutException ex)
        {
            throw new AiProviderError(AiErrorCode.TransientUpstream, "Gemini API request timed out while reading response.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, "Network error while reading Gemini API response.", ex);
        }
        catch (IOException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, "Stream error while reading Gemini API response.", ex);
        }
        catch (JsonException)
        {
            throw new AiProviderError(AiErrorCode.Unknown, "Failed to parse Gemini response JSON.");
        }

        using (doc)
        {
            var root = doc.RootElement;

            int promptTokens = 0;
            int completionTokens = 0;
            int totalTokens = 0;

            if (root.TryGetProperty("usageMetadata", out var usage))
            {
                if (usage.TryGetProperty("promptTokenCount", out var pt)) promptTokens = pt.GetInt32();
                if (usage.TryGetProperty("candidatesTokenCount", out var ctEl)) completionTokens = ctEl.GetInt32();
                if (usage.TryGetProperty("totalTokenCount", out var tt)) totalTokens = tt.GetInt32();
            }
            if (totalTokens == 0 && (promptTokens > 0 || completionTokens > 0))
            {
                totalTokens = promptTokens + completionTokens;
            }

            if (root.TryGetProperty("promptFeedback", out var promptFeedback)
                && promptFeedback.TryGetProperty("blockReason", out var blockReasonEl))
            {
                var blockReason = blockReasonEl.GetString();
                if (!string.IsNullOrEmpty(blockReason))
                {
                    throw new AiProviderError(
                        AiErrorCode.ContentFiltered,
                        "Gemini blocked prompt due to content safety policy.",
                        promptTokens: promptTokens,
                        completionTokens: completionTokens,
                        totalTokens: totalTokens,
                        modelUsed: model);
                }
            }

            if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
            {
                throw new AiProviderError(
                    AiErrorCode.ContentFiltered,
                    "Gemini returned no candidates in response (possible safety block).",
                    promptTokens: promptTokens,
                    completionTokens: completionTokens,
                    totalTokens: totalTokens,
                    modelUsed: model);
            }

            var firstCandidate = candidates[0];
            var finishReasonStr = firstCandidate.TryGetProperty("finishReason", out var frEl) ? frEl.GetString() : null;
            var finishReason = finishReasonStr switch
            {
                "STOP" => FinishReason.Stop,
                "MAX_TOKENS" => FinishReason.MaxTokens,
                "SAFETY" or "RECITATION" or "BLOCKLIST" or "PROHIBITED_CONTENT" or "SPII" => FinishReason.ContentFiltered,
                _ => FinishReason.Error
            };

            var actualModel = doc.RootElement.TryGetProperty("modelVersion", out var mvEl) ? mvEl.GetString() : null;
            var effectiveModel = !string.IsNullOrWhiteSpace(actualModel) ? actualModel : model;

            if (finishReason == FinishReason.ContentFiltered)
            {
                throw new AiProviderError(
                    AiErrorCode.ContentFiltered,
                    "Gemini candidate blocked by content filter.",
                    promptTokens: promptTokens,
                    completionTokens: completionTokens,
                    totalTokens: totalTokens,
                    modelUsed: effectiveModel);
            }

            if (finishReason == FinishReason.Error)
            {
                throw new AiProviderError(
                    AiErrorCode.Unknown,
                    "Gemini candidate did not complete successfully.",
                    promptTokens: promptTokens,
                    completionTokens: completionTokens,
                    totalTokens: totalTokens,
                    modelUsed: effectiveModel);
            }

            var contentText = string.Empty;
            if (firstCandidate.TryGetProperty("content", out var contentObj)
                && contentObj.TryGetProperty("parts", out var parts)
                && parts.GetArrayLength() > 0)
            {
                var textParts = new List<string>();
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("text", out var textEl))
                    {
                        textParts.Add(textEl.GetString() ?? string.Empty);
                    }
                }
                contentText = string.Join("\n", textParts);
            }

            return new AiResponse(
                Content: contentText,
                PromptTokens: promptTokens,
                CompletionTokens: completionTokens,
                TotalTokens: totalTokens,
                ModelUsed: effectiveModel,
                FinishReason: finishReason
            );
        }
    }

    private async Task<HttpResponseMessage> SendWithProviderHandlingAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await _httpClient.SendAsync(request, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new AiProviderError(AiErrorCode.TransientUpstream, "Gemini API request timed out.", ex);
        }
        catch (TimeoutException ex)
        {
            throw new AiProviderError(AiErrorCode.TransientUpstream, "Gemini API request timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, "Network error connecting to Gemini API.", ex);
        }
    }

    private static async Task<string> ReadBodyWithProviderHandlingAsync(HttpContent content, CancellationToken ct)
    {
        try
        {
            return await content.ReadAsStringAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new AiProviderError(AiErrorCode.TransientUpstream, "Gemini API error read timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, "Network error reading Gemini API error response.", ex);
        }
    }

    private static async Task<Stream> ReadStreamWithProviderHandlingAsync(HttpContent content, CancellationToken ct)
    {
        try
        {
            return await content.ReadAsStreamAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new AiProviderError(AiErrorCode.TransientUpstream, "Gemini API response stream timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, "Network error reading Gemini API response stream.", ex);
        }
    }

    private static AiProviderError MapHttpError(HttpResponseMessage response, string errorBody, string model)
    {
        var status = response.StatusCode;
        var retryAfter = AiRetryPolicy.ParseRetryAfter(response.Headers);

        return status switch
        {
            HttpStatusCode.TooManyRequests => new AiProviderError(
                AiErrorCode.RateLimited,
                "Gemini rate limit exceeded. Please retry later.",
                retryAfter: retryAfter),
            HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout => new AiProviderError(
                AiErrorCode.TransientUpstream,
                $"Gemini upstream transient failure (HTTP {(int)status}).",
                retryAfter: retryAfter),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AiProviderError(AiErrorCode.InvalidApiKey, "Gemini API key is invalid or lacks permission."),
            HttpStatusCode.NotFound => new AiProviderError(AiErrorCode.ModelNotFound, $"Gemini model '{model}' not found."),
            HttpStatusCode.BadRequest when errorBody.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase)
                                       || errorBody.Contains("API key not valid", StringComparison.OrdinalIgnoreCase)
                => new AiProviderError(AiErrorCode.InvalidApiKey, "Gemini API key is invalid."),
            HttpStatusCode.BadRequest when errorBody.Contains("SAFETY", StringComparison.OrdinalIgnoreCase)
                                       || errorBody.Contains("HARM_CATEGORY", StringComparison.OrdinalIgnoreCase)
                => new AiProviderError(AiErrorCode.ContentFiltered, "Gemini blocked the prompt due to safety policy."),
            _ => new AiProviderError(AiErrorCode.Unknown, $"Gemini API request failed with HTTP {(int)status}.")
        };
    }
}
