using System.Data;
using Logonexus.Api.Application.Common;
using Logonexus.Api.Services;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Data;

/// <summary>
/// PostgreSQL / relational fenced persistence implementation using atomic WHERE CAS predicates and transactions.
/// </summary>
internal sealed class RelationalJobFenceBackend(
    IJobCancellationRegistry cancellationRegistry,
    IJobTransitionFaultHook faultHook) : IJobFenceBackend
{
    public async Task<JobLeaseState?> ReadLatestJobStateAsync(LogonexusDbContext db, Guid jobId, CancellationToken ct)
    {
        return await db.ProcessingJobs
            .AsNoTracking()
            .Where(j => j.Id == jobId)
            .Select(j => new JobLeaseState(j.Status, j.UpdatedAt, j.ActiveClaimId))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<bool> TryClaimJobAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime staleThreshold,
        DateTime claimLease,
        Guid claimId,
        CancellationToken ct)
    {
        var rowsClaimed = await db.ProcessingJobs
            .Where(j => j.Id == jobId && (j.Status == JobStatus.Queued || (j.Status == JobStatus.Processing && j.UpdatedAt < staleThreshold)))
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, JobStatus.Processing)
                .SetProperty(j => j.UpdatedAt, claimLease)
                .SetProperty(j => j.ActiveClaimId, claimId), ct);

        return rowsClaimed > 0;
    }

    public async Task<bool> TryFencedUpdateJobStatusAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        DateTime nextLease,
        Guid claimId,
        JobStatus targetStatus,
        string? errorMessage,
        string? errorCode,
        CancellationToken ct,
        long? durationDeltaMs)
    {
        var applyDuration = durationDeltaMs.HasValue;
        var deltaVal = durationDeltaMs ?? 0L;
        var rows = await db.ProcessingJobs
            .Where(j => j.Id == jobId && j.Status == JobStatus.Processing && j.UpdatedAt == currentLease && j.ActiveClaimId == claimId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, targetStatus)
                .SetProperty(j => j.ErrorMessage, errorMessage)
                .SetProperty(j => j.ErrorCode, errorCode)
                .SetProperty(j => j.ActiveClaimId, (Guid?)null)
                .SetProperty(j => j.ProcessingDurationMs, j => applyDuration ? (j.ProcessingDurationMs ?? 0L) + deltaVal : j.ProcessingDurationMs)
                .SetProperty(j => j.UpdatedAt, nextLease), ct);

        return rows > 0;
    }

    public async Task<bool> TryMarkDispatchAndIncrementCountersAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        DateTime nextLease,
        Guid claimId,
        bool incrementRepairCounter,
        bool incrementTransientCounter,
        CancellationToken ct)
    {
        var repairInc = incrementRepairCounter ? 1 : 0;
        var transientInc = incrementTransientCounter ? 1 : 0;
        var rows = await db.ProcessingJobs
            .Where(j => j.Id == jobId && j.Status == JobStatus.Processing && j.UpdatedAt == currentLease && j.ActiveClaimId == claimId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.UpdatedAt, nextLease)
                .SetProperty(j => j.RequestCount, j => j.RequestCount + 1)
                .SetProperty(j => j.RepairCount, j => j.RepairCount + repairInc)
                .SetProperty(j => j.TransientRetryCount, j => j.TransientRetryCount + transientInc), ct);

        return rows > 0;
    }

    public async Task<bool> TryCommitTransientUsageOnlyAsync(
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
        long? durationDeltaMs)
    {
        var applyDuration = durationDeltaMs.HasValue;
        var deltaVal = durationDeltaMs ?? 0L;
        var rows = await db.ProcessingJobs
            .Where(j => j.Id == jobId && j.Status == JobStatus.Processing && j.UpdatedAt == currentLease && j.ActiveClaimId == claimId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.UpdatedAt, nextLease)
                .SetProperty(j => j.PromptTokens, j => j.PromptTokens + promptDelta)
                .SetProperty(j => j.CompletionTokens, j => j.CompletionTokens + completionDelta)
                .SetProperty(j => j.TotalTokens, j => j.TotalTokens + totalDelta)
                .SetProperty(j => j.ProcessingDurationMs, j => applyDuration ? (j.ProcessingDurationMs ?? 0L) + deltaVal : j.ProcessingDurationMs)
                .SetProperty(j => j.ActualModel, actualModel), ct);
        return rows > 0;
    }

    public async Task<bool> TryCommitBatchProgressAndUsageAsync(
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
        long? durationDeltaMs)
    {
        var applyDuration = durationDeltaMs.HasValue;
        var deltaVal = durationDeltaMs ?? 0L;
        var rows = await db.ProcessingJobs
            .Where(j => j.Id == jobId && j.Status == JobStatus.Processing && j.UpdatedAt == currentLease && j.ActiveClaimId == claimId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.UpdatedAt, nextLease)
                .SetProperty(j => j.CompletedItems, j => j.TotalItems > 0 && j.CompletedItems + completedDelta > j.TotalItems ? j.TotalItems : j.CompletedItems + completedDelta)
                .SetProperty(j => j.PromptTokens, j => j.PromptTokens + promptDelta)
                .SetProperty(j => j.CompletionTokens, j => j.CompletionTokens + completionDelta)
                .SetProperty(j => j.TotalTokens, j => j.TotalTokens + totalDelta)
                .SetProperty(j => j.ProcessingDurationMs, j => applyDuration ? (j.ProcessingDurationMs ?? 0L) + deltaVal : j.ProcessingDurationMs)
                .SetProperty(j => j.ActualModel, actualModel), ct);

        return rows > 0;
    }

    public async Task<bool> TryFinalizeJobAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        DateTime nextLease,
        Guid claimId,
        int totalItems,
        int finalCompletedItems,
        string? errorMessage,
        CancellationToken ct,
        long? durationDeltaMs,
        string? errorCode)
    {
        var applyDuration = durationDeltaMs.HasValue;
        var deltaVal = durationDeltaMs ?? 0L;
        var isCompleted = finalCompletedItems >= totalItems;

        var rows = isCompleted
            ? await db.ProcessingJobs
                .Where(j => j.Id == jobId && j.Status == JobStatus.Processing && j.UpdatedAt == currentLease && j.ActiveClaimId == claimId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(j => j.Status, JobStatus.Completed)
                    .SetProperty(j => j.CompletedItems, totalItems)
                    .SetProperty(j => j.ErrorMessage, (string?)null)
                    .SetProperty(j => j.ErrorCode, (string?)null)
                    .SetProperty(j => j.ActiveClaimId, (Guid?)null)
                    .SetProperty(j => j.ProcessingDurationMs, j => applyDuration ? (j.ProcessingDurationMs ?? 0L) + deltaVal : j.ProcessingDurationMs)
                    .SetProperty(j => j.UpdatedAt, nextLease), ct)
            : await db.ProcessingJobs
                .Where(j => j.Id == jobId && j.Status == JobStatus.Processing && j.UpdatedAt == currentLease && j.ActiveClaimId == claimId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(j => j.Status, JobStatus.Failed)
                    .SetProperty(j => j.CompletedItems, Math.Max(0, finalCompletedItems))
                    .SetProperty(j => j.ErrorMessage, errorMessage)
                    .SetProperty(j => j.ErrorCode, errorCode)
                    .SetProperty(j => j.ActiveClaimId, (Guid?)null)
                    .SetProperty(j => j.ProcessingDurationMs, j => applyDuration ? (j.ProcessingDurationMs ?? 0L) + deltaVal : j.ProcessingDurationMs)
                    .SetProperty(j => j.UpdatedAt, nextLease), ct);

        return rows > 0;
    }

    public async Task HandleCancellationCleanupAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        DateTime nextLease,
        Guid claimId,
        long? durationDeltaMs)
    {
        var applyDuration = durationDeltaMs.HasValue;
        var deltaVal = durationDeltaMs ?? 0L;

        await db.ProcessingJobs
            .Where(j => j.Id == jobId
                && j.ActiveClaimId == claimId
                && (j.Status == JobStatus.Cancelled || (j.Status == JobStatus.Processing && j.UpdatedAt == currentLease)))
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, JobStatus.Cancelled)
                .SetProperty(j => j.ActiveClaimId, (Guid?)null)
                .SetProperty(j => j.ProcessingDurationMs, j => applyDuration ? (j.ProcessingDurationMs ?? 0L) + deltaVal : j.ProcessingDurationMs)
                .SetProperty(j => j.UpdatedAt, nextLease), CancellationToken.None);
    }

    public async Task<UseCaseResult<object>> ExecuteRetryTransitionAsync(
        LogonexusDbContext db,
        Guid jobId,
        Guid ownerId,
        DateTime now,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var jobRows = await db.ProcessingJobs
            .Where(j => j.Id == jobId
                        && j.OwnerId == ownerId
                        && j.Status == JobStatus.Failed
                        && j.ActiveClaimId == null
                        && j.RequestCount < j.MaxRequests
                        && j.TotalTokens < j.MaxTotalTokens)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, JobStatus.Queued)
                .SetProperty(j => j.ErrorMessage, (string?)null)
                .SetProperty(j => j.ErrorCode, (string?)null)
                .SetProperty(j => j.ActiveClaimId, (Guid?)null)
                .SetProperty(j => j.UpdatedAt, now), ct);

        if (jobRows == 0)
        {
            await tx.RollbackAsync(CancellationToken.None);
            return await JobPersistenceHelpers.ClassifyFailedTransitionLoserAsync(db, jobId, ownerId, ct);
        }

        await faultHook.CustomCommitAsync(() => tx.CommitAsync(ct), tx, db, jobId, ct);
        var refreshed = await db.ProcessingJobs.AsNoTracking().FirstAsync(j => j.Id == jobId, CancellationToken.None);
        return UseCaseResult<object>.Ok(JobPersistenceHelpers.ToRetrySuccessPayload(refreshed));
    }

    public async Task<UseCaseResult<object>> ExecuteUpdateBudgetTransitionAsync(
        LogonexusDbContext db,
        Guid jobId,
        Guid ownerId,
        int newMaxTotalTokens,
        int newMaxRequests,
        long expectedBudgetRevision,
        DateTime now,
        CancellationToken ct)
    {
        var existingSnapshot = await db.ProcessingJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId && j.OwnerId == ownerId, ct);
        if (existingSnapshot is null
            || existingSnapshot.Status != JobStatus.Failed
            || existingSnapshot.ActiveClaimId is not null
            || existingSnapshot.BudgetRevision != expectedBudgetRevision
            || newMaxTotalTokens < existingSnapshot.MaxTotalTokens
            || newMaxTotalTokens < existingSnapshot.TotalTokens
            || newMaxRequests < existingSnapshot.MaxRequests
            || newMaxRequests < existingSnapshot.RequestCount
            || (newMaxTotalTokens == existingSnapshot.MaxTotalTokens && newMaxRequests == existingSnapshot.MaxRequests))
        {
            return JobPersistenceHelpers.EvaluateBudgetRejectionReason(existingSnapshot, expectedBudgetRevision, newMaxTotalTokens, newMaxRequests);
        }

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var updatedRows = await db.ProcessingJobs
            .Where(j => j.Id == jobId
                        && j.OwnerId == ownerId
                        && j.Status == JobStatus.Failed
                        && j.ActiveClaimId == null
                        && j.BudgetRevision == expectedBudgetRevision
                        && newMaxTotalTokens >= j.MaxTotalTokens
                        && newMaxTotalTokens >= j.TotalTokens
                        && newMaxRequests >= j.MaxRequests
                        && newMaxRequests >= j.RequestCount
                        && (newMaxTotalTokens > j.MaxTotalTokens || newMaxRequests > j.MaxRequests))
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.MaxTotalTokens, newMaxTotalTokens)
                .SetProperty(j => j.MaxRequests, newMaxRequests)
                .SetProperty(j => j.BudgetRevision, j => j.BudgetRevision + 1)
                .SetProperty(j => j.UpdatedAt, now), ct);

        if (updatedRows == 0)
        {
            await tx.RollbackAsync(CancellationToken.None);
            var latest = await db.ProcessingJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId && j.OwnerId == ownerId, ct);
            return JobPersistenceHelpers.EvaluateBudgetRejectionReason(latest, expectedBudgetRevision, newMaxTotalTokens, newMaxRequests);
        }

        await tx.CommitAsync(ct);
        var refreshed = await db.ProcessingJobs.AsNoTracking().FirstAsync(j => j.Id == jobId, ct);
        return UseCaseResult<object>.Ok(JobPersistenceHelpers.ToJobBudgetUpdatePayload(refreshed));
    }

    public async Task<UseCaseResult<object>> ExecuteCancelTransitionAsync(
        LogonexusDbContext db,
        Guid jobId,
        Guid ownerId,
        DateTime now,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var rows = await db.ProcessingJobs
            .Where(j => j.Id == jobId
                        && j.OwnerId == ownerId
                        && (j.Status == JobStatus.Created
                            || j.Status == JobStatus.Queued
                            || j.Status == JobStatus.Processing))
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, JobStatus.Cancelled)
                .SetProperty(j => j.UpdatedAt, now), ct);

        if (rows == 0)
        {
            await tx.RollbackAsync(CancellationToken.None);
            var existing = await db.ProcessingJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId && j.OwnerId == ownerId, ct);
            if (existing is null) return UseCaseResult<object>.NotFound("Processing job not found.");
            return UseCaseResult<object>.BadRequest($"Cannot cancel job in '{existing.Status}' status.");
        }

        await tx.CommitAsync(ct);

        cancellationRegistry.TryCancelJob(jobId);

        return UseCaseResult<object>.Ok(new { id = jobId, status = JobStatus.Cancelled.ToString() });
    }
}
