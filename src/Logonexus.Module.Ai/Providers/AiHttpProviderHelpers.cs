using System.Net;
using System.Text.Json;
using Logonexus.Core.Models;
using Logonexus.Core.Services;

namespace Logonexus.Module.Ai.Providers;

internal static class AiHttpProviderHelpers
{
    public static async Task<HttpResponseMessage> SendWithProviderHandlingAsync(
        HttpClient httpClient,
        HttpRequestMessage request,
        string providerLabel,
        CancellationToken ct)
    {
        try
        {
            return await httpClient.SendAsync(request, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new AiProviderError(AiErrorCode.TransientUpstream, $"{providerLabel} API request timed out.", ex);
        }
        catch (TimeoutException ex)
        {
            throw new AiProviderError(AiErrorCode.TransientUpstream, $"{providerLabel} API request timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, $"Network error connecting to {providerLabel} API.", ex);
        }
    }

    public static async Task<string> ReadBodyWithProviderHandlingAsync(
        HttpContent content,
        string providerLabel,
        CancellationToken ct)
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
            throw new AiProviderError(AiErrorCode.TransientUpstream, $"{providerLabel} API error read timed out.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, $"Network error reading {providerLabel} API error response.", ex);
        }
    }

    public static async Task<JsonDocument> ParseJsonResponseAsync(
        HttpContent content,
        string providerLabel,
        CancellationToken ct)
    {
        try
        {
            var stream = await content.ReadAsStreamAsync(ct);
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new AiProviderError(AiErrorCode.TransientUpstream, $"{providerLabel} API request timed out while reading response.", ex);
        }
        catch (TimeoutException ex)
        {
            throw new AiProviderError(AiErrorCode.TransientUpstream, $"{providerLabel} API request timed out while reading response.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, $"Network error while reading {providerLabel} API response.", ex);
        }
        catch (IOException ex)
        {
            throw new AiProviderError(AiErrorCode.NetworkError, $"Stream error while reading {providerLabel} API response.", ex);
        }
        catch (JsonException)
        {
            throw new AiProviderError(AiErrorCode.Unknown, $"Failed to parse {providerLabel} response JSON.");
        }
    }

    public static AiProviderError MapHttpError(
        HttpResponseMessage response,
        string errorBody,
        string providerLabel,
        string model)
    {
        var status = response.StatusCode;
        var retryAfter = AiRetryPolicy.ParseRetryAfter(response.Headers);

        return status switch
        {
            HttpStatusCode.TooManyRequests => new AiProviderError(
                AiErrorCode.RateLimited,
                $"{providerLabel} rate limit exceeded. Please retry later.",
                retryAfter: retryAfter),
            HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout => new AiProviderError(
                AiErrorCode.TransientUpstream,
                $"{providerLabel} upstream transient failure (HTTP {(int)status}).",
                retryAfter: retryAfter),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AiProviderError(
                AiErrorCode.InvalidApiKey,
                $"{providerLabel} API key is invalid or unauthorized."),
            HttpStatusCode.NotFound => new AiProviderError(
                AiErrorCode.ModelNotFound,
                $"{providerLabel} model '{model}' not found."),
            HttpStatusCode.BadRequest when errorBody.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase)
                                       || errorBody.Contains("API key not valid", StringComparison.OrdinalIgnoreCase)
                => new AiProviderError(AiErrorCode.InvalidApiKey, $"{providerLabel} API key is invalid."),
            _ => new AiProviderError(AiErrorCode.Unknown, $"{providerLabel} API request failed with HTTP {(int)status}.")
        };
    }
}
