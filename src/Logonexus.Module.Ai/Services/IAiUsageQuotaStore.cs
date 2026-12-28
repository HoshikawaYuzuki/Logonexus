using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;

namespace Logonexus.Module.Ai.Services;

public sealed record QuotaReserveCommand(
    Guid UserId,
    DateOnly TodayUtc,
    int DefaultDailyRequestsLimit,
    int DefaultDailyTokensLimit,
    int DefaultMaxActiveJobsPerUser,
    bool CheckActiveJobCap,
    int EstimatedTokens,
    bool AiServiceEnabled,
    Guid? WorkspaceId = null,
    int DefaultWorkspaceDailyRequestsLimit = 500,
    int DefaultWorkspaceDailyTokensLimit = 500_000);

/// <summary>
/// Persistence boundary for atomic per-user & per-workspace AI quota updates and usage audit logs.
/// Implemented in Logonexus.Api.Data using PostgreSQL atomic UPDATE/TX or InMemory gate.
/// </summary>
public interface IAiUsageQuotaStore
{
    Task<UserAiQuotaSnapshot> GetOrCreateSnapshotAsync(
        Guid userId,
        DateOnly todayUtc,
        int defaultDailyRequestsLimit,
        int defaultDailyTokensLimit,
        int defaultMaxActiveJobsPerUser,
        bool aiServiceEnabled,
        CancellationToken ct);

    Task<WorkspaceAiQuotaSnapshot> GetOrCreateWorkspaceSnapshotAsync(
        Guid workspaceId,
        DateOnly todayUtc,
        int defaultWorkspaceDailyRequestsLimit,
        int defaultWorkspaceDailyTokensLimit,
        bool aiServiceEnabled,
        CancellationToken ct);

    Task<WorkspaceAiQuotaSnapshot> UpdateWorkspaceQuotaLimitsAsync(
        Guid workspaceId,
        DateOnly todayUtc,
        int defaultWorkspaceDailyRequestsLimit,
        int defaultWorkspaceDailyTokensLimit,
        int newDailyRequestsLimit,
        int newDailyTokensLimit,
        bool aiServiceEnabled,
        CancellationToken ct);

    Task<AiQuotaReservationResult> CheckAvailabilityAsync(
        QuotaReserveCommand cmd,
        CancellationToken ct);

    Task<AiQuotaReservationResult> TryReserveAtomicAsync(
        QuotaReserveCommand cmd,
        CancellationToken ct);

    Task RecordUsageAtomicAsync(
        AiUsageAuditLog auditEntry,
        DateOnly todayUtc,
        int defaultDailyRequestsLimit,
        int defaultDailyTokensLimit,
        int defaultMaxActiveJobsPerUser,
        bool requestAlreadyReserved,
        CancellationToken ct,
        int defaultWorkspaceDailyRequestsLimit = 500,
        int defaultWorkspaceDailyTokensLimit = 500_000);
}
