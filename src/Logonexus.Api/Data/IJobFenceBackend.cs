using Logonexus.Api.Application.Common;
using Logonexus.Api.Services;
using Logonexus.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Data;

internal sealed record JobLeaseState(JobStatus Status, DateTime UpdatedAt, Guid? ActiveClaimId);

/// <summary>
/// Container-scoped serialization gate for non-relational (InMemory EF) job transition / fenced lease tests.
/// Relational PostgreSQL uses atomic WHERE + Transaction/ExecuteUpdate CAS predicates.
/// </summary>
internal sealed class InMemoryJobFenceGate
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    public async Task RunAsync(Guid jobId, CancellationToken ct, Func<Task> action)
    {
        var gate = _gates.GetOrAdd(jobId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await action();
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<T> RunAsync<T>(Guid jobId, CancellationToken ct, Func<Task<T>> action)
    {
        var gate = _gates.GetOrAdd(jobId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            return await action();
        }
        finally
        {
            gate.Release();
        }
    }
}

internal interface IJobFenceBackend
{
    Task<JobLeaseState?> ReadLatestJobStateAsync(LogonexusDbContext db, Guid jobId, CancellationToken ct);

    Task<bool> TryClaimJobAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime staleThreshold,
        DateTime claimLease,
        Guid claimId,
        CancellationToken ct);

    Task<bool> TryFencedUpdateJobStatusAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        DateTime nextLease,
        Guid claimId,
        JobStatus targetStatus,
        string? errorMessage,
        string? errorCode,
        CancellationToken ct,
        long? durationDeltaMs);

    Task<bool> TryMarkDispatchAndIncrementCountersAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        DateTime nextLease,
        Guid claimId,
        bool incrementRepairCounter,
        bool incrementTransientCounter,
        CancellationToken ct);

    Task<bool> TryCommitTransientUsageOnlyAsync(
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
        long? durationDeltaMs);

    Task<bool> TryCommitBatchProgressAndUsageAsync(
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
        long? durationDeltaMs);

    Task<bool> TryFinalizeJobAsync(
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
        string? errorCode);

    Task HandleCancellationCleanupAsync(
        LogonexusDbContext db,
        Guid jobId,
        DateTime currentLease,
        DateTime nextLease,
        Guid claimId,
        long? durationDeltaMs);

    Task<UseCaseResult<object>> ExecuteRetryTransitionAsync(
        LogonexusDbContext db,
        Guid jobId,
        Guid ownerId,
        DateTime now,
        CancellationToken ct);

    Task<UseCaseResult<object>> ExecuteUpdateBudgetTransitionAsync(
        LogonexusDbContext db,
        Guid jobId,
        Guid ownerId,
        int newMaxTotalTokens,
        int newMaxRequests,
        long expectedBudgetRevision,
        DateTime now,
        CancellationToken ct);

    Task<UseCaseResult<object>> ExecuteCancelTransitionAsync(
        LogonexusDbContext db,
        Guid jobId,
        Guid ownerId,
        DateTime now,
        CancellationToken ct);
}

internal interface IJobFenceBackendResolver
{
    IJobFenceBackend Resolve(LogonexusDbContext db);
}

internal sealed class JobFenceBackendResolver(
    RelationalJobFenceBackend relationalBackend,
    InMemoryJobFenceBackend inMemoryBackend) : IJobFenceBackendResolver
{
    public IJobFenceBackend Resolve(LogonexusDbContext db)
        => db.Database.IsRelational() ? relationalBackend : inMemoryBackend;
}

internal static class JobPersistenceHelpers
{
    public static DateTime NextLeaseTimestamp(DateTime previousLease, TimeProvider? timeProvider = null)
    {
        var baseUtc = previousLease.Kind == DateTimeKind.Utc ? previousLease : previousLease.ToUniversalTime();
        var baseMicro = new DateTime(baseUtc.Ticks - (baseUtc.Ticks % 10), DateTimeKind.Utc);
        var nowUtc = timeProvider?.GetUtcNow().UtcDateTime ?? DateTime.UtcNow;
        var nowMicro = new DateTime(nowUtc.Ticks - (nowUtc.Ticks % 10), DateTimeKind.Utc);
        return nowMicro <= baseMicro ? baseMicro.AddTicks(10) : nowMicro;
    }

    public static int ClampSum(int current, int delta)
    {
        var sum = (long)current + delta;
        if (sum >= int.MaxValue) return int.MaxValue;
        if (sum <= 0) return 0;
        return (int)sum;
    }

    public static async Task<UseCaseResult<object>> ClassifyFailedTransitionLoserAsync(
        LogonexusDbContext db,
        Guid jobId,
        Guid ownerId,
        CancellationToken ct)
    {
        var current = await db.ProcessingJobs
            .AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == jobId && j.OwnerId == ownerId, ct);

        if (current is null)
        {
            return UseCaseResult<object>.NotFound("Processing job not found.");
        }

        if (current.Status is JobStatus.Queued or JobStatus.Processing
            || current.ActiveClaimId is not null)
        {
            return UseCaseResult<object>.Conflict(new
            {
                error = $"Job is currently {current.Status} and cannot be retried.",
                status = current.Status.ToString()
            });
        }

        if (current.RequestCount >= current.MaxRequests || current.TotalTokens >= current.MaxTotalTokens)
        {
            return UseCaseResult<object>.BadRequest(
                $"Job budget is exhausted ({current.TotalTokens:N0}/{current.MaxTotalTokens:N0} tokens, {current.RequestCount}/{current.MaxRequests} requests).",
                errorCode: "BudgetExceeded");
        }

        return UseCaseResult<object>.BadRequestPayload(new
        {
            error = $"Cannot retry job in '{current.Status}' status.",
            status = current.Status.ToString()
        });
    }

    public static UseCaseResult<object> EvaluateBudgetRejectionReason(
        ProcessingJob? current,
        long expectedRevision,
        int targetTokens,
        int targetRequests)
    {
        if (current is null) return UseCaseResult<object>.NotFound("Processing job not found.");

        if (current.Status != JobStatus.Failed || current.ActiveClaimId is not null)
        {
            return UseCaseResult<object>.Conflict(new
            {
                error = $"Budget can only be increased when job is Failed with no active worker (current status: {current.Status}). Please refresh.",
                errorCode = "InvalidStateForBudgetUpdate",
                status = current.Status.ToString(),
                budgetRevision = current.BudgetRevision
            });
        }

        if (current.BudgetRevision != expectedRevision)
        {
            return UseCaseResult<object>.Conflict(new
            {
                error = $"Budget revision mismatch (expected {expectedRevision}, current {current.BudgetRevision}). Please refresh to avoid overwriting recent changes.",
                errorCode = "BudgetRevisionConflict",
                budgetRevision = current.BudgetRevision,
                maxTotalTokens = current.MaxTotalTokens,
                maxRequests = current.MaxRequests
            });
        }

        if (targetTokens < current.MaxTotalTokens || targetRequests < current.MaxRequests)
        {
            return UseCaseResult<object>.BadRequest("Budget limits cannot be lowered below existing job limits.");
        }

        if (targetTokens < current.TotalTokens || targetRequests < current.RequestCount)
        {
            return UseCaseResult<object>.BadRequest(
                $"New limits must be at least current cumulative usage ({current.TotalTokens:N0} tokens, {current.RequestCount} requests).");
        }

        if (targetTokens == current.MaxTotalTokens && targetRequests == current.MaxRequests)
        {
            return UseCaseResult<object>.BadRequest(
                "At least one limit (maxTotalTokens or maxRequests) must strictly increase.");
        }

        return UseCaseResult<object>.Conflict("Concurrent state update occurred. Please refresh.");
    }

    public static object ToRetrySuccessPayload(ProcessingJob entity) => new
    {
        id = entity.Id,
        jobType = entity.JobType.ToString(),
        status = entity.Status.ToString(),
        maxTotalTokens = entity.MaxTotalTokens,
        maxRequests = entity.MaxRequests,
        remainingTotalTokens = JobBudgetHelpers.ComputeRemaining(entity.MaxTotalTokens, entity.TotalTokens),
        remainingRequests = JobBudgetHelpers.ComputeRemaining(entity.MaxRequests, entity.RequestCount),
        budgetRevision = entity.BudgetRevision,
        errorCode = entity.ErrorCode
    };

    public static object ToJobBudgetUpdatePayload(ProcessingJob entity) => new
    {
        id = entity.Id,
        documentCollectionId = entity.DocumentCollectionId,
        jobType = entity.JobType.ToString(),
        status = entity.Status.ToString(),
        maxTotalTokens = entity.MaxTotalTokens,
        maxRequests = entity.MaxRequests,
        remainingTotalTokens = JobBudgetHelpers.ComputeRemaining(entity.MaxTotalTokens, entity.TotalTokens),
        remainingRequests = JobBudgetHelpers.ComputeRemaining(entity.MaxRequests, entity.RequestCount),
        promptTokens = entity.PromptTokens,
        completionTokens = entity.CompletionTokens,
        totalTokens = entity.TotalTokens,
        requestCount = entity.RequestCount,
        budgetRevision = entity.BudgetRevision,
        transientRetryCount = entity.TransientRetryCount,
        repairCount = entity.RepairCount,
        errorCode = entity.ErrorCode,
        errorMessage = entity.ErrorMessage,
        updatedAt = entity.UpdatedAt
    };
}
