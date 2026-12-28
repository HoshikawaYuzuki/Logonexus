using Logonexus.Api.Application.Common;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Data;

internal sealed class InMemoryJobFenceBackend(
    IServiceScopeFactory scopeFactory,
    InMemoryJobFenceGate gate,
    IJobCancellationRegistry cancellationRegistry,
    IJobTransitionFaultHook faultHook) : IJobFenceBackend
{
    public async Task<JobLeaseState?> ReadLatestJobStateAsync(LogonexusDbContext db, Guid jobId, CancellationToken ct)
    {
        return await gate.RunAsync(jobId, ct, async () =>
        {
            using var fenceScope = scopeFactory.CreateScope();
            var fenceDb = fenceScope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
            return await fenceDb.ProcessingJobs
                .AsNoTracking()
                .Where(j => j.Id == jobId)
                .Select(j => new JobLeaseState(j.Status, j.UpdatedAt, j.ActiveClaimId))
                .FirstOrDefaultAsync(ct);
        });
    }

    public async Task<bool> TryClaimJobAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime staleThreshold,
        DateTime claimLease,
        Guid claimId,
        CancellationToken ct)
    {
        return await gate.RunAsync(jobId, ct, async () =>
        {
            using var fenceScope = scopeFactory.CreateScope();
            var fenceDb = fenceScope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
            var entity = await fenceDb.ProcessingJobs.FirstOrDefaultAsync(j => j.Id == jobId, ct);
            if (entity == null) return false;
            if (entity.Status != JobStatus.Queued && !(entity.Status == JobStatus.Processing && entity.UpdatedAt < staleThreshold))
            {
                return false;
            }
            entity.Status = JobStatus.Processing;
            entity.UpdatedAt = claimLease;
            entity.ActiveClaimId = claimId;
            await fenceDb.SaveChangesAsync(ct);
            return true;
        });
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
        return await gate.RunAsync(jobId, ct, async () =>
        {
            using var fenceScope = scopeFactory.CreateScope();
            var fenceDb = fenceScope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
            var entity = await fenceDb.ProcessingJobs.FirstOrDefaultAsync(j => j.Id == jobId, ct);
            if (entity == null || entity.Status != JobStatus.Processing || entity.UpdatedAt != currentLease || entity.ActiveClaimId != claimId)
            {
                return false;
            }
            entity.Status = targetStatus;
            entity.ErrorMessage = errorMessage;
            entity.ErrorCode = errorCode;
            entity.ActiveClaimId = null;
            if (durationDeltaMs.HasValue)
            {
                entity.ProcessingDurationMs = (entity.ProcessingDurationMs ?? 0L) + durationDeltaMs.Value;
            }
            entity.UpdatedAt = nextLease;
            await fenceDb.SaveChangesAsync(ct);
            return true;
        });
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
        return await gate.RunAsync(jobId, ct, async () =>
        {
            using var fenceScope = scopeFactory.CreateScope();
            var fenceDb = fenceScope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
            var entity = await fenceDb.ProcessingJobs.FirstOrDefaultAsync(j => j.Id == jobId, ct);
            if (entity == null || entity.Status != JobStatus.Processing || entity.UpdatedAt != currentLease || entity.ActiveClaimId != claimId)
            {
                return false;
            }
            entity.UpdatedAt = nextLease;
            entity.RequestCount++;
            if (incrementRepairCounter) entity.RepairCount++;
            if (incrementTransientCounter) entity.TransientRetryCount++;
            await fenceDb.SaveChangesAsync(ct);
            return true;
        });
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
        return await gate.RunAsync(jobId, ct, async () =>
        {
            using var fenceScope = scopeFactory.CreateScope();
            var fenceDb = fenceScope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
            var entity = await fenceDb.ProcessingJobs.FirstOrDefaultAsync(j => j.Id == jobId, ct);
            if (entity == null || entity.Status != JobStatus.Processing || entity.UpdatedAt != currentLease || entity.ActiveClaimId != claimId)
            {
                return false;
            }
            entity.PromptTokens = JobPersistenceHelpers.ClampSum(entity.PromptTokens, promptDelta);
            entity.CompletionTokens = JobPersistenceHelpers.ClampSum(entity.CompletionTokens, completionDelta);
            entity.TotalTokens = JobPersistenceHelpers.ClampSum(entity.TotalTokens, totalDelta);
            if (durationDeltaMs.HasValue)
            {
                entity.ProcessingDurationMs = (entity.ProcessingDurationMs ?? 0L) + durationDeltaMs.Value;
            }
            if (!string.IsNullOrWhiteSpace(actualModel)) entity.ActualModel = actualModel;
            entity.UpdatedAt = nextLease;
            await fenceDb.SaveChangesAsync(ct);
            return true;
        });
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
        return await gate.RunAsync(jobId, ct, async () =>
        {
            using var fenceScope = scopeFactory.CreateScope();
            var fenceDb = fenceScope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
            var entity = await fenceDb.ProcessingJobs.FirstOrDefaultAsync(j => j.Id == jobId, ct);
            if (entity == null || entity.Status != JobStatus.Processing || entity.UpdatedAt != currentLease || entity.ActiveClaimId != claimId)
            {
                return false;
            }

            entity.CompletedItems = Math.Min(Math.Max(entity.TotalItems, entity.CompletedItems + completedDelta), entity.CompletedItems + completedDelta);
            if (entity.TotalItems > 0 && entity.CompletedItems > entity.TotalItems)
            {
                entity.CompletedItems = entity.TotalItems;
            }
            entity.PromptTokens = JobPersistenceHelpers.ClampSum(entity.PromptTokens, promptDelta);
            entity.CompletionTokens = JobPersistenceHelpers.ClampSum(entity.CompletionTokens, completionDelta);
            entity.TotalTokens = JobPersistenceHelpers.ClampSum(entity.TotalTokens, totalDelta);
            if (durationDeltaMs.HasValue)
            {
                entity.ProcessingDurationMs = (entity.ProcessingDurationMs ?? 0L) + durationDeltaMs.Value;
            }
            if (!string.IsNullOrWhiteSpace(actualModel)) entity.ActualModel = actualModel;
            entity.UpdatedAt = nextLease;
            await fenceDb.SaveChangesAsync(ct);
            return true;
        });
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
        var isCompleted = finalCompletedItems >= totalItems;
        var targetStatus = isCompleted ? JobStatus.Completed : JobStatus.Failed;
        return await gate.RunAsync(jobId, ct, async () =>
        {
            using var fenceScope = scopeFactory.CreateScope();
            var fenceDb = fenceScope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
            var entity = await fenceDb.ProcessingJobs.FirstOrDefaultAsync(j => j.Id == jobId, ct);
            if (entity == null || entity.Status != JobStatus.Processing || entity.UpdatedAt != currentLease || entity.ActiveClaimId != claimId)
            {
                return false;
            }
            entity.Status = targetStatus;
            entity.ActiveClaimId = null;
            if (isCompleted)
            {
                entity.CompletedItems = totalItems;
                entity.ErrorMessage = null;
                entity.ErrorCode = null;
            }
            else
            {
                entity.CompletedItems = Math.Max(0, finalCompletedItems);
                entity.ErrorMessage = errorMessage;
                entity.ErrorCode = errorCode;
            }
            if (durationDeltaMs.HasValue)
            {
                entity.ProcessingDurationMs = (entity.ProcessingDurationMs ?? 0L) + durationDeltaMs.Value;
            }
            entity.UpdatedAt = nextLease;
            await fenceDb.SaveChangesAsync(ct);
            return true;
        });
    }

    public async Task HandleCancellationCleanupAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        DateTime nextLease,
        Guid claimId,
        long? durationDeltaMs)
    {
        await gate.RunAsync(jobId, CancellationToken.None, async () =>
        {
            using var fenceScope = scopeFactory.CreateScope();
            var fenceDb = fenceScope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
            var entity = await fenceDb.ProcessingJobs.FirstOrDefaultAsync(j => j.Id == jobId, CancellationToken.None);
            var canCleanup = entity != null
                && entity.ActiveClaimId == claimId
                && (entity.Status == JobStatus.Cancelled || (entity.Status == JobStatus.Processing && entity.UpdatedAt == currentLease));

            if (!canCleanup)
            {
                return;
            }

            entity!.Status = JobStatus.Cancelled;
            entity.ActiveClaimId = null;
            if (durationDeltaMs.HasValue)
            {
                entity.ProcessingDurationMs = (entity.ProcessingDurationMs ?? 0L) + durationDeltaMs.Value;
            }
            entity.UpdatedAt = nextLease;
            await fenceDb.SaveChangesAsync(CancellationToken.None);
        });
    }

    public async Task<UseCaseResult<object>> ExecuteRetryTransitionAsync(
        LogonexusDbContext db,
        Guid jobId,
        Guid ownerId,
        DateTime now,
        CancellationToken ct)
    {
        return await gate.RunAsync(jobId, ct, async () =>
        {
            var entity = await db.ProcessingJobs.FirstOrDefaultAsync(j => j.Id == jobId && j.OwnerId == ownerId, ct);
            if (entity is null) return UseCaseResult<object>.NotFound("Processing job not found.");

            if (entity.Status is JobStatus.Queued or JobStatus.Processing || entity.ActiveClaimId is not null)
            {
                return UseCaseResult<object>.Conflict(new
                {
                    error = $"Job is currently {entity.Status} and cannot be retried.",
                    status = entity.Status.ToString()
                });
            }

            if (entity.Status != JobStatus.Failed)
            {
                return UseCaseResult<object>.BadRequest($"Only Failed jobs can be retried (current status: {entity.Status}).");
            }

            if (entity.RequestCount >= entity.MaxRequests || entity.TotalTokens >= entity.MaxTotalTokens)
            {
                return UseCaseResult<object>.BadRequest(
                    "Job budget is exhausted. Increase budget before retrying.",
                    errorCode: "BudgetExceeded");
            }

            entity.Status = JobStatus.Queued;
            entity.ErrorMessage = null;
            entity.ErrorCode = null;
            entity.ActiveClaimId = null;
            entity.UpdatedAt = now;

            await faultHook.CustomCommitAsync(() => db.SaveChangesAsync(ct), null, db, jobId, ct);
            return UseCaseResult<object>.Ok(JobPersistenceHelpers.ToRetrySuccessPayload(entity));
        });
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
        return await gate.RunAsync(jobId, ct, async () =>
        {
            var entity = await db.ProcessingJobs.FirstOrDefaultAsync(j => j.Id == jobId && j.OwnerId == ownerId, ct);
            if (entity is null
                || entity.Status != JobStatus.Failed
                || entity.ActiveClaimId is not null
                || entity.BudgetRevision != expectedBudgetRevision
                || newMaxTotalTokens < entity.MaxTotalTokens
                || newMaxTotalTokens < entity.TotalTokens
                || newMaxRequests < entity.MaxRequests
                || newMaxRequests < entity.RequestCount
                || (newMaxTotalTokens == entity.MaxTotalTokens && newMaxRequests == entity.MaxRequests))
            {
                return JobPersistenceHelpers.EvaluateBudgetRejectionReason(entity, expectedBudgetRevision, newMaxTotalTokens, newMaxRequests);
            }

            entity.MaxTotalTokens = newMaxTotalTokens;
            entity.MaxRequests = newMaxRequests;
            entity.BudgetRevision += 1;
            entity.UpdatedAt = now;
            await db.SaveChangesAsync(ct);

            return UseCaseResult<object>.Ok(JobPersistenceHelpers.ToJobBudgetUpdatePayload(entity));
        });
    }

    public async Task<UseCaseResult<object>> ExecuteCancelTransitionAsync(
        LogonexusDbContext db,
        Guid jobId,
        Guid ownerId,
        DateTime now,
        CancellationToken ct)
    {
        return await gate.RunAsync(jobId, ct, async () =>
        {
            var entity = await db.ProcessingJobs.FirstOrDefaultAsync(j => j.Id == jobId && j.OwnerId == ownerId, ct);
            if (entity is null) return UseCaseResult<object>.NotFound("Processing job not found.");
            if (entity.Status is JobStatus.Completed or JobStatus.Failed or JobStatus.Cancelled)
            {
                return UseCaseResult<object>.BadRequest($"Cannot cancel job in '{entity.Status}' status.");
            }

            entity.Status = JobStatus.Cancelled;
            entity.UpdatedAt = now;
            await db.SaveChangesAsync(ct);

            cancellationRegistry.TryCancelJob(jobId);

            return UseCaseResult<object>.Ok(new { id = entity.Id, status = entity.Status.ToString() });
        });
    }
}
