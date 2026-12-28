using Logonexus.Core.Models;

namespace Logonexus.Api.Data;

/// <summary>
/// Persistence facade encapsulating atomic job claim, lease-fenced state writes, usage commits, and cancellation cleanup.
/// </summary>
internal sealed class JobPersistenceStore(
    IJobFenceBackendResolver backendResolver,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public static DateTime NextLeaseTimestamp(DateTime previousLease)
        => JobPersistenceHelpers.NextLeaseTimestamp(previousLease);

    public DateTime NextLeaseTimestampFromProvider(DateTime previousLease)
        => JobPersistenceHelpers.NextLeaseTimestamp(previousLease, _timeProvider);

    public Task<JobLeaseState?> ReadLatestJobStateAsync(LogonexusDbContext db, Guid jobId, CancellationToken ct)
        => backendResolver.Resolve(db).ReadLatestJobStateAsync(db, jobId, ct);

    public Task<bool> TryClaimJobAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime staleThreshold,
        DateTime claimLease,
        Guid claimId,
        CancellationToken ct)
        => backendResolver.Resolve(db).TryClaimJobAsync(db, jobId, staleThreshold, claimLease, claimId, ct);

    public Task<bool> TryFencedFailJobAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        Guid claimId,
        string errorMessage,
        CancellationToken ct,
        long? durationDeltaMs = null,
        string? errorCode = null)
        => backendResolver.Resolve(db).TryFencedUpdateJobStatusAsync(
            db,
            jobId,
            currentLease,
            NextLeaseTimestampFromProvider(currentLease),
            claimId,
            JobStatus.Failed,
            errorMessage,
            errorCode,
            ct,
            durationDeltaMs);

    public Task<bool> TryMarkDispatchAndIncrementCountersAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        DateTime nextLease,
        Guid claimId,
        bool incrementRepairCounter,
        bool incrementTransientCounter,
        CancellationToken ct)
        => backendResolver.Resolve(db).TryMarkDispatchAndIncrementCountersAsync(
            db, jobId, currentLease, nextLease, claimId, incrementRepairCounter, incrementTransientCounter, ct);

    public Task<bool> TryCommitTransientUsageOnlyAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        DateTime nextLease,
        Guid claimId,
        int promptDelta,
        int completionDelta,
        int totalDelta,
        string? actualModel,
        CancellationToken ct,
        long? durationDeltaMs = null)
        => backendResolver.Resolve(db).TryCommitTransientUsageOnlyAsync(
            db, jobId, currentLease, nextLease, claimId, promptDelta, completionDelta, totalDelta, actualModel, ct, durationDeltaMs);

    public Task<bool> TryCommitBatchProgressAndUsageAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        DateTime nextLease,
        Guid claimId,
        int completedDelta,
        int promptDelta,
        int completionDelta,
        int totalDelta,
        string? actualModel,
        CancellationToken ct,
        long? durationDeltaMs = null)
        => backendResolver.Resolve(db).TryCommitBatchProgressAndUsageAsync(
            db, jobId, currentLease, nextLease, claimId, completedDelta, promptDelta, completionDelta, totalDelta, actualModel, ct, durationDeltaMs);

    public Task<bool> TryFinalizeJobAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        Guid claimId,
        int totalItems,
        int finalCompletedItems,
        string? errorMessage,
        CancellationToken ct,
        long? durationDeltaMs = null,
        string? errorCode = null)
        => backendResolver.Resolve(db).TryFinalizeJobAsync(
            db, jobId, currentLease, NextLeaseTimestampFromProvider(currentLease), claimId, totalItems, finalCompletedItems, errorMessage, ct, durationDeltaMs, errorCode);

    public Task HandleCancellationCleanupAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        Guid claimId,
        long? durationDeltaMs = null)
        => backendResolver.Resolve(db).HandleCancellationCleanupAsync(
            db, jobId, currentLease, NextLeaseTimestampFromProvider(currentLease), claimId, durationDeltaMs);
}
