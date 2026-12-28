namespace Logonexus.Core.Interfaces;

public sealed record UserAiQuotaSnapshot(
    DateOnly UsageDateUtc,
    int DailyRequestsUsed,
    int DailyRequestsLimit,
    int DailyTokensUsed,
    int DailyTokensLimit,
    int MaxActiveJobsPerUser,
    int ActiveJobsCount,
    bool AiServiceEnabled,
    bool IsAiAccessEnabled);

public sealed record WorkspaceAiQuotaSnapshot(
    Guid WorkspaceId,
    DateOnly UsageDateUtc,
    int DailyRequestsUsed,
    int DailyRequestsLimit,
    int DailyTokensUsed,
    int DailyTokensLimit,
    bool AiServiceEnabled);

public sealed record AiQuotaReservationResult(
    bool Allowed,
    int HttpStatusCode,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    UserAiQuotaSnapshot? Snapshot = null);

public sealed record AiUsageRecordRequest(
    Guid UserId,
    Guid? JobId,
    string OperationType,
    string Provider,
    string Model,
    int PromptTokens,
    int CompletionTokens,
    int TotalTokens,
    bool Success,
    string? ErrorCode = null,
    string? ClientIp = null,
    bool RequestAlreadyReserved = false,
    Guid? WorkspaceId = null);

/// <summary>
/// Atomic per-user and per-workspace daily AI quota enforcement, kill-switch gate, and audit logger (ADR-004, ADR-010).
/// </summary>
public interface IAiUsageQuotaService
{
    Task<UserAiQuotaSnapshot> GetQuotaSnapshotAsync(Guid userId, CancellationToken ct = default);

    Task<WorkspaceAiQuotaSnapshot> GetWorkspaceQuotaSnapshotAsync(Guid workspaceId, CancellationToken ct = default);

    Task<WorkspaceAiQuotaSnapshot> UpdateWorkspaceQuotaLimitsAsync(
        Guid workspaceId,
        int dailyRequestsLimit,
        int dailyTokensLimit,
        CancellationToken ct = default);

    Task<AiQuotaReservationResult> CheckAvailabilityAsync(
        Guid userId,
        bool checkActiveJobCap,
        int estimatedTokens = 0,
        CancellationToken ct = default);

    Task<AiQuotaReservationResult> CheckAvailabilityAsync(
        Guid userId,
        bool checkActiveJobCap,
        int estimatedTokens,
        Guid? workspaceId,
        CancellationToken ct = default);

    Task<AiQuotaReservationResult> TryReserveForRequestAsync(
        Guid userId,
        bool checkActiveJobCap,
        int estimatedTokens,
        CancellationToken ct = default);

    Task<AiQuotaReservationResult> TryReserveForRequestAsync(
        Guid userId,
        bool checkActiveJobCap,
        int estimatedTokens,
        Guid? workspaceId,
        CancellationToken ct = default);

    Task RecordUsageAsync(AiUsageRecordRequest entry, CancellationToken ct = default);
}
