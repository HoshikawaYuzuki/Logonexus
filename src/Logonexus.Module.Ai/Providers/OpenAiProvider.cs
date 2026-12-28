using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Core.Services;

namespace Logonexus.Module.Ai.Providers;

/// <summary>
/// OpenAI Chat Completions API adapter implementing IAiProvider using fixed upstream endpoint (SSRF-safe).
/// </summary>
public sealed class OpenAiProvider : IMultimodalAiProvider
{
    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly bool _useDeepSeek;
    private string ProviderName => _useDeepSeek ? "DeepSeek" : "OpenAI";

    public OpenAiProvider(HttpClient httpClient, string apiKey)
        : this(httpClient, apiKey, useDeepSeek: false)
    {
    }

    internal OpenAiProvider(HttpClient httpClient, string apiKey, bool useDeepSeek)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _apiKey = !string.IsNullOrWhiteSpace(apiKey) ? apiKey.Trim() : throw new ArgumentException("API key cannot be empty.", nameof(apiKey));
        _useDeepSeek = useDeepSeek;
    }

    public Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var userMessage = new JsonObject
        {
            ["role"] = "user",
            ["content"] = request.UserPrompt
        };

        return SendMessagesAsync(
            request.Model,
            request.SystemPrompt,
            userMessage,
            request.MaxTokens,
            request.Temperature,
            ct);
    }

    public Task<AiResponse> CompleteMultimodalAsync(MultimodalAiRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var contentParts = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "text",
                ["text"] = request.UserPrompt
            }
        };

        foreach (var attachment in request.Attachments)
        {
            var dataUri = $"data:{attachment.MimeType};base64,{Convert.ToBase64String(attachment.Data)}";
            if (attachment.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                contentParts.Add(new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject
                    {
                        ["url"] = dataUri
                    }
                });
            }
            else if (string.Equals(attachment.MimeType, "application/pdf", StringComparison.OrdinalIgnoreCase))
            {
                contentParts.Add(new JsonObject
                {
                    ["type"] = "file",
                    ["file"] = new JsonObject
                    {
                        ["filename"] = attachment.FileName,
                        ["file_data"] = dataUri
                    }
                });
            }
            else
            {
                throw new AiProviderError(
                    AiErrorCode.Unknown,
                    $"{ProviderName} multimodal input does not support MIME type '{attachment.MimeType}'.");
            }
        }

        var userMessage = new JsonObject
        {
            ["role"] = "user",
            ["content"] = contentParts
        };

        return SendMessagesAsync(
            request.Model,
            request.SystemPrompt,
            userMessage,
            request.MaxTokens,
            request.Temperature,
            ct);
    }

    private async Task<AiResponse> SendMessagesAsync(
        string requestedModel,
        string systemPrompt,
        JsonObject userMessage,
        int maxTokens,
        double temperature,
        CancellationToken ct)
    {
        var model = !string.IsNullOrWhiteSpace(requestedModel) ? requestedModel.Trim()
            : _useDeepSeek ? AiProviderDefaults.DefaultDeepSeekModel : AiProviderDefaults.DefaultOpenAiModel;

        var messages = new JsonArray();
        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            messages.Add(new JsonObject
            {
                ["role"] = "system",
                ["content"] = systemPrompt
            });
        }
        messages.Add(userMessage);

        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = messages,
            [_useDeepSeek ? "max_tokens" : "max_completion_tokens"] = maxTokens
        };
        if (_useDeepSeek)
        {
            payload["thinking"] = new JsonObject { ["type"] = "disabled" };
        }
        if (_useDeepSeek || !AiProviderDefaults.IsOpenAiReasoningModel(model))
        {
            payload["temperature"] = temperature;
        }

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post,
            _useDeepSeek ? AiProviderDefaults.FixedDeepSeekEndpoint : AiProviderDefaults.FixedOpenAiEndpoint)
        {
            Content = JsonContent.Create(payload)
        };
        httpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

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
            throw new AiProviderError(AiErrorCode.TransientUpstream, $"{ProviderName} API request timed out while reading response.", ex);
        }
        catch (TimeoutException ex)
        {
            throw new AiProviderError(AiErrorCode.TransientUpstream, $"{ProviderName} API request timed out while reading response.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, $"Network error while reading {ProviderName} API response.", ex);
        }
        catch (IOException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, $"Stream error while reading {ProviderName} API response.", ex);
        }
        catch (JsonException)
        {
            throw new AiProviderError(AiErrorCode.Unknown, $"Failed to parse {ProviderName} response JSON.");
        }

        using (doc)
        {
            var root = doc.RootElement;

            int promptTokens = 0;
            int completionTokens = 0;
            int totalTokens = 0;

            if (root.TryGetProperty("usage", out var usage))
            {
                if (usage.TryGetProperty("prompt_tokens", out var pt)) promptTokens = pt.GetInt32();
                if (usage.TryGetProperty("completion_tokens", out var ctEl)) completionTokens = ctEl.GetInt32();
                if (usage.TryGetProperty("total_tokens", out var tt)) totalTokens = tt.GetInt32();
            }
            if (totalTokens == 0 && (promptTokens > 0 || completionTokens > 0))
            {
                totalTokens = promptTokens + completionTokens;
            }

            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            {
                throw new AiProviderError(
                    AiErrorCode.Unknown,
                    $"{ProviderName} returned an empty choices array.",
                    promptTokens: promptTokens,
                    completionTokens: completionTokens,
                    totalTokens: totalTokens,
                    modelUsed: model);
            }

            var firstChoice = choices[0];
            var finishReasonStr = firstChoice.TryGetProperty("finish_reason", out var frEl) ? frEl.GetString() : null;
            var finishReason = finishReasonStr switch
            {
                "stop" => FinishReason.Stop,
                "length" => FinishReason.MaxTokens,
                "content_filter" => FinishReason.ContentFiltered,
                _ => FinishReason.Error
            };

            var actualModel = doc.RootElement.TryGetProperty("model", out var modelEl) ? modelEl.GetString() : null;
            var effectiveModel = !string.IsNullOrWhiteSpace(actualModel) ? actualModel : model;

            if (finishReason == FinishReason.ContentFiltered)
            {
                throw new AiProviderError(
                    AiErrorCode.ContentFiltered,
                    $"{ProviderName} blocked the completion due to content safety policy.",
                    promptTokens: promptTokens,
                    completionTokens: completionTokens,
                    totalTokens: totalTokens,
                    modelUsed: effectiveModel);
            }

            if (finishReason == FinishReason.Error)
            {
                throw new AiProviderError(
                    AiErrorCode.Unknown,
                    $"{ProviderName} completion did not finish successfully.",
                    promptTokens: promptTokens,
                    completionTokens: completionTokens,
                    totalTokens: totalTokens,
                    modelUsed: effectiveModel);
            }

            var contentText = string.Empty;
            if (firstChoice.TryGetProperty("message", out var msgObj)
                && msgObj.TryGetProperty("content", out var contentEl))
            {
                contentText = contentEl.GetString() ?? string.Empty;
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
            throw new AiProviderError(AiErrorCode.TransientUpstream, $"{ProviderName} API request timed out.", ex);
        }
        catch (TimeoutException ex)
        {
            throw new AiProviderError(AiErrorCode.TransientUpstream, $"{ProviderName} API request timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, $"Network error connecting to {ProviderName} API.", ex);
        }
    }

    private async Task<string> ReadBodyWithProviderHandlingAsync(HttpContent content, CancellationToken ct)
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
            throw new AiProviderError(AiErrorCode.TransientUpstream, $"{ProviderName} API error read timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, $"Network error reading {ProviderName} API error response.", ex);
        }
    }

    private async Task<Stream> ReadStreamWithProviderHandlingAsync(HttpContent content, CancellationToken ct)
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
            throw new AiProviderError(AiErrorCode.TransientUpstream, $"{ProviderName} API response stream timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, $"Network error reading {ProviderName} API response stream.", ex);
        }
    }

    private AiProviderError MapHttpError(HttpResponseMessage response, string errorBody, string model)
    {
        var status = response.StatusCode;
        var retryAfter = AiRetryPolicy.ParseRetryAfter(response.Headers);

        return status switch
        {
            HttpStatusCode.TooManyRequests => new AiProviderError(
                AiErrorCode.RateLimited,
                $"{ProviderName} rate limit exceeded. Please retry later.",
                retryAfter: retryAfter),
            HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout => new AiProviderError(
                AiErrorCode.TransientUpstream,
                $"{ProviderName} upstream transient failure (HTTP {(int)status}).",
                retryAfter: retryAfter),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AiProviderError(AiErrorCode.InvalidApiKey, $"{ProviderName} API key is invalid or unauthorized."),
            HttpStatusCode.NotFound => new AiProviderError(AiErrorCode.ModelNotFound, $"{ProviderName} model '{model}' not found."),
            HttpStatusCode.BadRequest when errorBody.Contains("content_filter", StringComparison.OrdinalIgnoreCase)
                => new AiProviderError(AiErrorCode.ContentFiltered, $"{ProviderName} content filter triggered."),
            _ => new AiProviderError(AiErrorCode.Unknown, $"{ProviderName} API request failed with HTTP {(int)status}.")
        };
    }
}
