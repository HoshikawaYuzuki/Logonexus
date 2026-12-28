using Logonexus.Core.Services;

namespace Logonexus.Api.Application.Jobs;

internal enum PreDispatchStopDecisionKind
{
    Proceed,
    RunDeadlineExceeded,
    RequestBudgetExceeded,
    TokenBudgetExceeded
}

internal sealed record PreDispatchStopDecision(
    PreDispatchStopDecisionKind Kind,
    string? ErrorCode = null,
    string? ErrorMessage = null);

/// <summary>
/// Pure batching, budget preflight estimation, stop policy, and error sanitization rules.
/// </summary>
internal static class JobBatchPolicy
{
    public const int MaxBatchSize = 5;
    public const int MaxBatchChars = 3000;
    public const int MaxSingleChunkChars = 12000;
    public const int MaxJobTotalTokens = 100_000;
    public const int MaxJobRequests = 200;
    public static readonly TimeSpan MaxJobRunDuration = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan LeaseTimeout = TimeSpan.FromMinutes(5);

    public static PreDispatchStopDecision EvaluateLoopBoundary(
        TimeSpan remainingRunTime,
        TimeSpan configuredDuration,
        int currentRequestCount,
        int jobMaxRequests,
        int currentTotalTokens,
        int jobMaxTotalTokens)
    {
        if (remainingRunTime <= TimeSpan.Zero)
        {
            return new PreDispatchStopDecision(
                PreDispatchStopDecisionKind.RunDeadlineExceeded,
                "RunDeadlineExceeded",
                $"Job exceeded maximum processing time budget of {configuredDuration.TotalMinutes:0.##} minutes.");
        }

        if (currentRequestCount >= jobMaxRequests)
        {
            return new PreDispatchStopDecision(
                PreDispatchStopDecisionKind.RequestBudgetExceeded,
                "BudgetExceeded",
                $"Job exceeded maximum request budget of {jobMaxRequests:N0} requests.");
        }

        if (currentTotalTokens >= jobMaxTotalTokens)
        {
            return new PreDispatchStopDecision(
                PreDispatchStopDecisionKind.TokenBudgetExceeded,
                "BudgetExceeded",
                $"Job exceeded total token budget of {jobMaxTotalTokens:N0} tokens.");
        }

        return new PreDispatchStopDecision(PreDispatchStopDecisionKind.Proceed);
    }

    public static PreDispatchStopDecision EvaluatePreDispatch(
        TimeSpan remainingRunTime,
        TimeSpan configuredDuration,
        int currentRequestCount,
        int jobMaxRequests,
        int currentTotalTokens,
        int jobMaxTotalTokens,
        int estimatedBatchTokens)
    {
        var loopCheck = EvaluateLoopBoundary(
            remainingRunTime,
            configuredDuration,
            currentRequestCount,
            jobMaxRequests,
            currentTotalTokens,
            jobMaxTotalTokens);
        if (loopCheck.Kind != PreDispatchStopDecisionKind.Proceed)
        {
            return loopCheck;
        }

        var remainingBudgetLong = Math.Max(0L, (long)jobMaxTotalTokens - currentTotalTokens);
        if ((long)currentTotalTokens + estimatedBatchTokens > jobMaxTotalTokens)
        {
            return new PreDispatchStopDecision(
                PreDispatchStopDecisionKind.TokenBudgetExceeded,
                "BudgetExceeded",
                $"Job exceeded total token budget of {jobMaxTotalTokens:N0} tokens (preflight estimated {estimatedBatchTokens:N0} tokens exceed remaining {remainingBudgetLong:N0}).");
        }

        return new PreDispatchStopDecision(PreDispatchStopDecisionKind.Proceed);
    }

    public static int ComputeMaxOutputTokensForRequest(long remainingBudget, int estimatedInputTokens, int maxCap = 4096)
        => (int)Math.Clamp(Math.Max(1L, remainingBudget - estimatedInputTokens), 1L, Math.Max(1, maxCap));

    public static int CheckedAddClamped(int current, int delta)
    {
        if (delta <= 0) return current;
        var sum = (long)current + delta;
        return sum >= int.MaxValue ? int.MaxValue : (int)sum;
    }

    public static string SanitizeErrorMessage(string? rawMessage)
    {
        if (string.IsNullOrWhiteSpace(rawMessage)) return "An error occurred during background processing.";
        var redacted = AiSecretRedactor.Redact(rawMessage);
        if (redacted.Contains("truncated", StringComparison.OrdinalIgnoreCase))
            return "Output was truncated due to token limit.";
        if (redacted.Contains("content filter", StringComparison.OrdinalIgnoreCase) || redacted.Contains("safety", StringComparison.OrdinalIgnoreCase))
            return "Processing was blocked by safety policy.";
        if (redacted.Contains("Retry-After", StringComparison.OrdinalIgnoreCase) || redacted.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
            return "AI provider rate limit exceeded. Please retry later.";
        if (redacted.Contains("timed out", StringComparison.OrdinalIgnoreCase) || redacted.Contains("transient", StringComparison.OrdinalIgnoreCase) || redacted.Contains("Network", StringComparison.OrdinalIgnoreCase))
            return "Upstream AI service failed or timed out temporarily. Please retry.";
        if (redacted.Contains("not found", StringComparison.OrdinalIgnoreCase))
            return "Configured AI model was not found or unavailable.";
        if (redacted.Contains("API key", StringComparison.OrdinalIgnoreCase))
            return "Server AI credential is unavailable or invalid.";

        return "Background processing batch failed. Please retry.";
    }
}
