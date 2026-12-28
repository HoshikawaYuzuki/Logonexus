using System.Globalization;
using System.Net.Http.Headers;
using Logonexus.Core.Models;

namespace Logonexus.Core.Services;

public sealed record TransientRetryDecision(
    bool ShouldRetry,
    TimeSpan Delay,
    string? StopReason = null);

/// <summary>
/// Shared Layer-1 transient retry and Layer-2 repair bounds policy (ADR-007).
/// </summary>
public static class AiRetryPolicy
{
    public const int MaxTransientRetries = 2;
    public const int MaxRepairAttempts = 2;
    public static readonly TimeSpan MaxSingleRetryDelay = TimeSpan.FromSeconds(10);

    public static bool IsTransientError(AiErrorCode code)
        => code is AiErrorCode.RateLimited or AiErrorCode.NetworkError or AiErrorCode.TransientUpstream;

    public static bool IsTransientHttpStatus(int statusCode)
        => statusCode is 429 or 500 or 502 or 503 or 504;

    /// <summary>
    /// Parses RFC 9110 Retry-After (both delay-seconds and UTC HTTP-date).
    /// Returns null if missing, malformed, or strictly in the past.
    /// </summary>
    public static TimeSpan? ParseRetryAfter(HttpResponseHeaders? headers, DateTimeOffset? utcNowOverride = null)
    {
        if (headers is null) return null;

        var now = (utcNowOverride ?? DateTimeOffset.UtcNow).ToUniversalTime();

        var typed = headers.RetryAfter;
        if (typed is not null)
        {
            if (typed.Delta.HasValue)
            {
                return typed.Delta.Value >= TimeSpan.Zero ? typed.Delta.Value : null;
            }

            if (typed.Date.HasValue)
            {
                var delta = typed.Date.Value.ToUniversalTime() - now;
                return delta > TimeSpan.Zero ? delta : null;
            }
        }

        if (headers.TryGetValues("Retry-After", out var rawValues))
        {
            foreach (var raw in rawValues)
            {
                var parsed = ParseRetryAfterValue(raw, now);
                if (parsed.HasValue)
                {
                    return parsed;
                }
            }
        }

        return null;
    }

    internal static TimeSpan? ParseRetryAfterValue(string? raw, DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();

        // RFC 9110 delay-seconds: 1*DIGIT (non-negative integer seconds only)
        if (long.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            if (seconds >= TimeSpan.MaxValue.TotalSeconds)
            {
                return TimeSpan.FromDays(365);
            }
            return TimeSpan.FromSeconds(seconds);
        }

        // RFC 9110 HTTP-date (IMF-fixdate / RFC 850 / asctime)
        if (DateTimeOffset.TryParse(
                trimmed,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var retryAt))
        {
            var delta = retryAt - utcNow.ToUniversalTime();
            return delta > TimeSpan.Zero ? delta : null;
        }

        return null;
    }

    /// <summary>
    /// Computes whether another transient retry is permitted without clamping delays exceeding MaxSingleRetryDelay or remainingRunTime.
    /// </summary>
    public static TransientRetryDecision EvaluateTransientRetry(
        AiErrorCode errorCode,
        TimeSpan? retryAfter,
        int completedRetriesInTurn,
        TimeSpan remainingRunTime,
        Func<int, TimeSpan>? jitterProvider = null)
    {
        if (!IsTransientError(errorCode))
        {
            return new TransientRetryDecision(false, TimeSpan.Zero, $"Error code {errorCode} is not transient.");
        }

        if (completedRetriesInTurn >= MaxTransientRetries)
        {
            return new TransientRetryDecision(false, TimeSpan.Zero, $"Transient retry limit ({MaxTransientRetries}) reached.");
        }

        if (remainingRunTime <= TimeSpan.Zero)
        {
            return new TransientRetryDecision(false, TimeSpan.Zero, "Active worker run deadline has elapsed.");
        }

        TimeSpan delay;
        if (retryAfter.HasValue)
        {
            if (retryAfter.Value > MaxSingleRetryDelay)
            {
                return new TransientRetryDecision(
                    false,
                    retryAfter.Value,
                    $"Retry-After delay ({retryAfter.Value.TotalSeconds:0.##}s) exceeds maximum single retry wait ({MaxSingleRetryDelay.TotalSeconds:0}s).");
            }

            delay = retryAfter.Value < TimeSpan.Zero ? TimeSpan.Zero : retryAfter.Value;
        }
        else
        {
            var baseMs = completedRetriesInTurn == 0 ? 500.0 : 1500.0;
            var jitter = jitterProvider?.Invoke(completedRetriesInTurn)
                ?? TimeSpan.FromMilliseconds(Random.Shared.Next(0, 250));
            if (jitter < TimeSpan.Zero) jitter = TimeSpan.Zero;
            var totalMs = Math.Min(MaxSingleRetryDelay.TotalMilliseconds, baseMs + jitter.TotalMilliseconds);
            delay = TimeSpan.FromMilliseconds(totalMs);
        }

        if (delay >= remainingRunTime)
        {
            return new TransientRetryDecision(
                false,
                delay,
                $"Required retry wait ({delay.TotalSeconds:0.##}s) exceeds remaining active run time ({remainingRunTime.TotalSeconds:0.##}s).");
        }

        return new TransientRetryDecision(true, delay);
    }
}
