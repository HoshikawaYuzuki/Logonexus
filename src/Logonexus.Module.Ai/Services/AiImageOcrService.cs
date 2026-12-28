using System.Text;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Module.Ai.Providers;
using Microsoft.Extensions.Options;

namespace Logonexus.Module.Ai.Services;

/// <summary>
/// Implements IImageOcrProvider using the active operator-configured multimodal AI provider (ADR-003 / ADR-004).
/// </summary>
public sealed class AiImageOcrService(
    IAiProviderFactory providerFactory,
    ISystemAiCredentialProvider credentialProvider,
    IOptionsMonitor<AiServiceOptions> serviceOptions) : IImageOcrProvider
{
    private const string OcrSystemPrompt =
        """
        You are an accurate OCR transcription engine for workspace documents.
        Extract ALL readable text verbatim from the provided image or scanned PDF file.
        Preserve natural paragraphs separated by blank lines. Do not summarize, translate, or wrap in markdown code fences.
        """;

    public async Task<ImageOcrResult> ExtractTextAsync(ImageOcrRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.FileBytes is null || request.FileBytes.Length == 0)
        {
            throw new ArgumentException("File bytes must be non-empty for OCR.", nameof(request));
        }

        var cred = credentialProvider.ResolveActiveCredential();
        if (!cred.Succeeded)
        {
            var code = cred.ErrorCode == "AiServiceDisabled" ? AiErrorCode.InvalidApiKey : AiErrorCode.InvalidApiKey;
            throw new AiProviderError(code, cred.ErrorMessage ?? "AI service is unavailable.");
        }

        var opts = serviceOptions.CurrentValue;
        var model = !string.IsNullOrWhiteSpace(cred.Model)
            ? cred.Model
            : request.Model ?? string.Empty;

        var provider = providerFactory.GetActiveProvider();
        var maxOut = Math.Clamp(opts.MaxOutputTokensCap, 256, 8192);
        var temperature = Math.Clamp(opts.DefaultTemperature, 0.0, 0.4);

        var userPrompt = BuildUserPrompt(request);
        AiResponse response;

        if (provider is IMultimodalAiProvider multimodal)
        {
            var mmRequest = new MultimodalAiRequest(
                Model: model,
                SystemPrompt: OcrSystemPrompt,
                UserPrompt: userPrompt,
                Attachments: [new AiBinaryAttachment(request.FileBytes, request.MimeType, request.FileName)],
                MaxTokens: maxOut,
                Temperature: temperature);

            response = await multimodal.CompleteMultimodalAsync(mmRequest, ct);
        }
        else
        {
            // Support custom test DelegateAiProvider doubles that only implement IAiProvider.
            response = await provider.CompleteAsync(
                new AiRequest(model, OcrSystemPrompt, userPrompt, maxOut, temperature),
                ct);
        }

        if (response.FinishReason == FinishReason.ContentFiltered)
        {
            throw new AiProviderError(
                AiErrorCode.ContentFiltered,
                "OCR response was blocked by content safety filter.",
                promptTokens: response.PromptTokens,
                completionTokens: response.CompletionTokens,
                totalTokens: response.TotalTokens,
                modelUsed: response.ModelUsed);
        }

        if (response.FinishReason != FinishReason.Stop)
        {
            throw new AiProviderError(
                AiErrorCode.Unknown,
                $"OCR transcription did not finish cleanly (FinishReason: {response.FinishReason}).",
                promptTokens: response.PromptTokens,
                completionTokens: response.CompletionTokens,
                totalTokens: response.TotalTokens,
                modelUsed: response.ModelUsed);
        }

        var cleanText = NormalizeOcrOutput(response.Content);
        return new ImageOcrResult(
            cleanText,
            response.PromptTokens,
            response.CompletionTokens,
            response.TotalTokens,
            response.ModelUsed);
    }

    private static string BuildUserPrompt(ImageOcrRequest request)
    {
        var sb = new StringBuilder();
        sb.AppendLine("--- DOCUMENT OCR ---");
        sb.AppendLine($"FILE_NAME: {request.FileName}");
        sb.AppendLine($"MIME_TYPE: {request.MimeType}");
        sb.AppendLine($"BYTE_LENGTH: {request.FileBytes.LongLength}");
        if (!string.IsNullOrWhiteSpace(request.LanguageHint))
        {
            sb.AppendLine($"LANGUAGE_HINT: {request.LanguageHint.Trim()}");
        }
        sb.Append("Transcribe all legible text in reading order.");
        return sb.ToString();
    }

    private static string NormalizeOcrOutput(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var lf = raw.Replace("\r\n", "\n").Replace("\r", "\n");
        var sb = new StringBuilder(lf.Length);
        var consecutiveNewlines = 0;

        foreach (var ch in lf)
        {
            if (ch == '\n')
            {
                if (consecutiveNewlines < 2)
                {
                    sb.Append('\n');
                }
                consecutiveNewlines++;
                continue;
            }

            consecutiveNewlines = 0;

            if (ch == '\t' || !char.IsControl(ch))
            {
                sb.Append(ch);
            }
        }

        return sb.ToString().Trim();
    }
}
