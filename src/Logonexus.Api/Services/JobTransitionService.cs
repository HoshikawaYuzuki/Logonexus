using Logonexus.Api.Application.Common;
using Logonexus.Api.Application.Documents;
using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Data;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Services;

/// <summary>
/// Application service orchestrating atomic ProcessingJob state transitions (retry, budget increase, cancel).
/// Enforces workspace RBAC and server-managed User + Workspace AI quota & kill-switch checks (ADR-004, ADR-010).
/// </summary>
internal sealed class JobTransitionService(
    LogonexusDbContext db,
    IJobFenceBackendResolver backendResolver,
    IAiUsageQuotaService quotaService,
    WorkspaceResourceResolver resolver,
    TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<UseCaseResult<object>> RetryJobAsync(
        Guid jobId,
        Guid actorUserId,
        CancellationToken ct)
    {
        var jobSnapshot = await db.ProcessingJobs
            .AsNoTracking()
            .Include(j => j.DocumentCollection)
            .FirstOrDefaultAsync(j => j.Id == jobId, ct);

        if (jobSnapshot is null)
        {
            return UseCaseResult<object>.NotFound("Processing job not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            jobSnapshot.WorkspaceId, actorUserId, requireWrite: true, "Processing job not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<object>.PropagateError(perm);
        }

        if (jobSnapshot.Status is JobStatus.Queued or JobStatus.Processing
            || jobSnapshot.ActiveClaimId is not null)
        {
            return UseCaseResult<object>.Conflict(new
            {
                error = $"Job is currently {jobSnapshot.Status} and cannot be retried.",
                status = jobSnapshot.Status.ToString()
            });
        }

        if (jobSnapshot.Status != JobStatus.Failed)
        {
            return UseCaseResult<object>.BadRequestPayload(new
            {
                error = $"Only Failed jobs can be retried (current status: {jobSnapshot.Status}).",
                status = jobSnapshot.Status.ToString()
            });
        }

        if (jobSnapshot.RequestCount >= jobSnapshot.MaxRequests || jobSnapshot.TotalTokens >= jobSnapshot.MaxTotalTokens)
        {
            return UseCaseResult<object>.BadRequest(
                $"Job budget is exhausted ({jobSnapshot.TotalTokens:N0}/{jobSnapshot.MaxTotalTokens:N0} tokens, {jobSnapshot.RequestCount}/{jobSnapshot.MaxRequests} requests). Increase the budget before retrying.",
                errorCode: "BudgetExceeded");
        }

        var (sourceValid, sourceErr) = await JobSourceIntegrityService.VerifyJobSourceIntegrityAsync(jobSnapshot, ct);
        if (!sourceValid)
        {
            return UseCaseResult<object>.BadRequest(
                sourceErr ?? "Job source integrity check failed.",
                errorCode: "SourceIntegrityInvalid");
        }

        var quotaCheck = await quotaService.CheckAvailabilityAsync(
            actorUserId, checkActiveJobCap: true, estimatedTokens: 0, workspaceId: jobSnapshot.WorkspaceId, ct);
        if (!quotaCheck.Allowed)
        {
            return Logonexus.Api.Application.Common.QuotaResultMapper.ToFailureResult(quotaCheck);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        return await backendResolver.Resolve(db).ExecuteRetryTransitionAsync(db, jobId, jobSnapshot.OwnerId, now, ct);
    }

    public async Task<UseCaseResult<object>> UpdateJobBudgetAsync(
        Guid jobId,
        Guid actorUserId,
        int newMaxTotalTokens,
        int newMaxRequests,
        long expectedBudgetRevision,
        CancellationToken ct)
    {
        var jobInfo = await db.ProcessingJobs
            .AsNoTracking()
            .Where(j => j.Id == jobId)
            .Select(j => new { j.Id, j.WorkspaceId, j.OwnerId })
            .FirstOrDefaultAsync(ct);
        if (jobInfo is null)
        {
            return UseCaseResult<object>.NotFound("Processing job not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            jobInfo.WorkspaceId, actorUserId, requireWrite: true, "Processing job not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<object>.PropagateError(perm);
        }

        var quota = await quotaService.GetQuotaSnapshotAsync(actorUserId, ct);
        if (newMaxTotalTokens > quota.DailyTokensLimit || newMaxRequests > quota.DailyRequestsLimit)
        {
            return UseCaseResult<object>.BadRequestPayload(new
            {
                error = $"Requested job budget (maxTotalTokens={newMaxTotalTokens}, maxRequests={newMaxRequests}) exceeds your daily AI quota limits (dailyTokensLimit={quota.DailyTokensLimit}, dailyRequestsLimit={quota.DailyRequestsLimit}).",
                errorCode = "BudgetExceedsUserQuota",
                dailyTokensLimit = quota.DailyTokensLimit,
                dailyRequestsLimit = quota.DailyRequestsLimit
            });
        }

        var wsQuota = await quotaService.GetWorkspaceQuotaSnapshotAsync(jobInfo.WorkspaceId, ct);
        if (newMaxTotalTokens > wsQuota.DailyTokensLimit || newMaxRequests > wsQuota.DailyRequestsLimit)
        {
            return UseCaseResult<object>.BadRequestPayload(new
            {
                error = $"Requested job budget (maxTotalTokens={newMaxTotalTokens}, maxRequests={newMaxRequests}) exceeds the workspace daily AI quota limits (dailyTokensLimit={wsQuota.DailyTokensLimit}, dailyRequestsLimit={wsQuota.DailyRequestsLimit}).",
                errorCode = "BudgetExceedsWorkspaceQuota",
                dailyTokensLimit = wsQuota.DailyTokensLimit,
                dailyRequestsLimit = wsQuota.DailyRequestsLimit
            });
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        return await backendResolver.Resolve(db).ExecuteUpdateBudgetTransitionAsync(
            db, jobId, jobInfo.OwnerId, newMaxTotalTokens, newMaxRequests, expectedBudgetRevision, now, ct);
    }

    public async Task<UseCaseResult<object>> CancelJobAsync(
        Guid jobId,
        Guid actorUserId,
        CancellationToken ct)
    {
        var jobInfo = await db.ProcessingJobs
            .AsNoTracking()
            .Where(j => j.Id == jobId)
            .Select(j => new { j.Id, j.WorkspaceId, j.OwnerId })
            .FirstOrDefaultAsync(ct);
        if (jobInfo is null)
        {
            return UseCaseResult<object>.NotFound("Processing job not found.");
        }

        var perm = await resolver.EnsureWorkspacePermissionAsync(
            jobInfo.WorkspaceId, actorUserId, requireWrite: true, "Processing job not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<object>.PropagateError(perm);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        return await backendResolver.Resolve(db).ExecuteCancelTransitionAsync(db, jobId, jobInfo.OwnerId, now, ct);
    }
}
