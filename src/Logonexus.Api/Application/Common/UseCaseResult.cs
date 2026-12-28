namespace Logonexus.Api.Application.Common;

/// <summary>
/// HTTP-agnostic business outcome returned by Application layer services.
/// </summary>
public enum UseCaseOutcomeKind
{
    Ok,
    Created,
    BadRequest,
    Unauthorized,
    Forbidden,
    NotFound,
    Conflict,
    PayloadTooLarge,
    TooManyRequests,
    BadGateway,
    ServerError,
    ServiceUnavailable,
    Aborted
}

public sealed record UseCaseResult<T>(
    UseCaseOutcomeKind Kind,
    T? Value = default,
    object? ErrorPayload = null,
    string? Location = null,
    bool SuppressAbortedStatusWrite = false)
{
    public bool IsSuccess => Kind is UseCaseOutcomeKind.Ok or UseCaseOutcomeKind.Created;

    public static UseCaseResult<T> Ok(T value) => new(UseCaseOutcomeKind.Ok, Value: value);

    public static UseCaseResult<T> Created(string location, T value) =>
        new(UseCaseOutcomeKind.Created, Value: value, Location: location);

    public static UseCaseResult<T> BadRequest(string error, string? errorCode = null) =>
        new(UseCaseOutcomeKind.BadRequest, ErrorPayload: errorCode is null ? new { error } : new { error, errorCode });

    public static UseCaseResult<T> BadRequestRawText(string error) =>
        new(UseCaseOutcomeKind.BadRequest, ErrorPayload: error);

    public static UseCaseResult<T> BadRequestPayload(object payload) =>
        new(UseCaseOutcomeKind.BadRequest, ErrorPayload: payload);

    public static UseCaseResult<T> Unauthorized() => new(UseCaseOutcomeKind.Unauthorized);

    public static UseCaseResult<T> Forbidden(string error, string? errorCode = null) =>
        new(UseCaseOutcomeKind.Forbidden, ErrorPayload: errorCode is null ? new { error } : new { error, errorCode });

    public static UseCaseResult<T> NotFound(string error) =>
        new(UseCaseOutcomeKind.NotFound, ErrorPayload: new { error });

    public static UseCaseResult<T> Conflict(object payload) =>
        new(UseCaseOutcomeKind.Conflict, ErrorPayload: payload);

    public static UseCaseResult<T> Conflict(string error, string? errorCode = null) =>
        new(UseCaseOutcomeKind.Conflict, ErrorPayload: errorCode is null ? new { error } : new { error, errorCode });

    public static UseCaseResult<T> PayloadTooLarge(string error) =>
        new(UseCaseOutcomeKind.PayloadTooLarge, ErrorPayload: new { error });

    public static UseCaseResult<T> TooManyRequests(string error, string? errorCode = null) =>
        new(UseCaseOutcomeKind.TooManyRequests, ErrorPayload: errorCode is null ? new { error } : new { error, errorCode });

    public static UseCaseResult<T> BadGateway(object payload) =>
        new(UseCaseOutcomeKind.BadGateway, ErrorPayload: payload);

    public static UseCaseResult<T> ServerError(string error, string traceId) =>
        new(UseCaseOutcomeKind.ServerError, ErrorPayload: new { error, traceId });

    public static UseCaseResult<T> ServiceUnavailable(string error, string? errorCode = null) =>
        new(UseCaseOutcomeKind.ServiceUnavailable, ErrorPayload: errorCode is null ? new { error } : new { error, errorCode });

    public static UseCaseResult<T> Aborted(bool suppressStatusWrite = false) =>
        new(UseCaseOutcomeKind.Aborted, SuppressAbortedStatusWrite: suppressStatusWrite);

    public static UseCaseResult<T> PropagateError<TOther>(UseCaseResult<TOther> source) =>
        new(source.Kind, ErrorPayload: source.ErrorPayload, Location: source.Location);
}
