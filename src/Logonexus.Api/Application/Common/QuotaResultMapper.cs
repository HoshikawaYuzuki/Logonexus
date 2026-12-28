using Logonexus.Core.Interfaces;

namespace Logonexus.Api.Application.Common;

internal static class QuotaResultMapper
{
    public static UseCaseResult<object> ToFailureResult(AiQuotaReservationResult quotaCheck)
        => quotaCheck.HttpStatusCode switch
        {
            503 => UseCaseResult<object>.ServiceUnavailable(
                quotaCheck.ErrorMessage ?? "AI service is unavailable.",
                quotaCheck.ErrorCode),
            403 => UseCaseResult<object>.Forbidden(
                quotaCheck.ErrorMessage ?? "AI access is disabled.",
                quotaCheck.ErrorCode),
            429 => UseCaseResult<object>.TooManyRequests(
                quotaCheck.ErrorMessage ?? "AI quota exceeded.",
                quotaCheck.ErrorCode),
            _ => UseCaseResult<object>.BadRequest(
                quotaCheck.ErrorMessage ?? "AI quota check failed.",
                quotaCheck.ErrorCode)
        };
}
