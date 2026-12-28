namespace Logonexus.Api.Services;

/// <summary>
/// Extracts non-sensitive structured diagnostic fields from an exception without leaking messages or stack traces to logs.
/// </summary>
internal readonly record struct SafeExceptionLogInfo(
    string ExceptionType,
    string InnerExceptionType,
    string SqlState)
{
    public static SafeExceptionLogInfo Inspect(Exception? ex)
    {
        if (ex is null)
        {
            return new SafeExceptionLogInfo("Unknown", "None", "None");
        }

        var sqlState = (ex as Npgsql.PostgresException)?.SqlState
            ?? (ex.InnerException as Npgsql.PostgresException)?.SqlState
            ?? "None";

        return new SafeExceptionLogInfo(
            ex.GetType().Name,
            ex.InnerException?.GetType().Name ?? "None",
            sqlState);
    }
}
