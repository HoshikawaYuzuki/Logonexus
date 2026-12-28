using Logonexus.Api.Application.Common;
using Logonexus.Api.Application.Workspace;
using Logonexus.Api.Data;
using Logonexus.Api.Services;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Application.Jobs;

internal sealed record CreateProcessingJobCommand(
    Guid? DocumentCollectionId,
    string? JobType,
    int MaxTotalTokens,
    int MaxRequests,
    bool HasCustomMaxTotalTokens = false,
    bool HasCustomMaxRequests = false,
    Guid? WorkspaceId = null);

internal sealed record JobStatusSnapshotResult(object Payload, string ETag);

/// <summary>
/// Query and creation service for ProcessingJobs using server-managed AI credentials and quota limits (ADR-004).
/// </summary>
internal sealed class JobQueryService(
    LogonexusDbContext db,
    ISystemAiCredentialProvider credentialProvider,
    IEmbeddingProviderFactory embeddingProviderFactory,
    WorkspaceResourceResolver workspaceResolver,
    IAiUsageQuotaService quotaService)
{
    public async Task<UseCaseResult<object>> GetJobsForDocumentAsync(
        Guid ownerId,
        Guid documentCollectionId,
        CancellationToken ct)
    {
        var doc = await db.DocumentCollections
            .AsNoTracking()
            .Where(d => d.Id == documentCollectionId)
            .Select(d => new { d.Id, d.WorkspaceId })
            .FirstOrDefaultAsync(ct);
        if (doc is null)
        {
            return UseCaseResult<object>.NotFound("Document collection not found.");
        }

        var perm = await workspaceResolver.EnsureWorkspacePermissionAsync(
            doc.WorkspaceId, ownerId, requireWrite: false, "Document collection not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<object>.PropagateError(perm);
        }

        var jobs = await db.ProcessingJobs
            .AsNoTracking()
            .Where(j => j.DocumentCollectionId == documentCollectionId)
            .OrderByDescending(j => j.CreatedAt)
            .Select(j => new
            {
                id = j.Id,
                workspaceId = j.WorkspaceId,
                documentCollectionId = j.DocumentCollectionId,
                jobType = j.JobType.ToString(),
                actualModel = j.ActualModel,
                status = j.Status.ToString(),
                totalItems = j.TotalItems,
                completedItems = j.CompletedItems,
                promptTokens = j.PromptTokens,
                completionTokens = j.CompletionTokens,
                totalTokens = j.TotalTokens,
                requestCount = j.RequestCount,
                maxTotalTokens = j.MaxTotalTokens,
                maxRequests = j.MaxRequests,
                remainingTotalTokens = JobBudgetHelpers.ComputeRemaining(j.MaxTotalTokens, j.TotalTokens),
                remainingRequests = JobBudgetHelpers.ComputeRemaining(j.MaxRequests, j.RequestCount),
                budgetRevision = j.BudgetRevision,
                transientRetryCount = j.TransientRetryCount,
                repairCount = j.RepairCount,
                processingDurationMs = j.ProcessingDurationMs,
                errorCode = j.ErrorCode,
                errorMessage = j.ErrorMessage,
                createdAt = j.CreatedAt,
                updatedAt = j.UpdatedAt
            })
            .ToListAsync(ct);

        return UseCaseResult<object>.Ok(jobs);
    }

    public async Task<UseCaseResult<IReadOnlyList<object>>> GetJobsForOwnerAsync(
        Guid ownerId,
        CancellationToken ct,
        Guid? workspaceId = null)
    {
        IQueryable<ProcessingJob> query = db.ProcessingJobs.AsNoTracking();

        if (workspaceId.HasValue)
        {
            var perm = await workspaceResolver.EnsureWorkspacePermissionAsync(
                workspaceId.Value, ownerId, requireWrite: false, "Workspace not found.", ct);
            if (!perm.IsSuccess)
            {
                return UseCaseResult<IReadOnlyList<object>>.PropagateError(perm);
            }

            query = query.Where(j => j.WorkspaceId == workspaceId.Value);
        }
        else
        {
            var accessibleWorkspaceIds = db.AccessibleWorkspaceIds(ownerId);
            query = query.Where(j => accessibleWorkspaceIds.Contains(j.WorkspaceId));
        }

        var jobs = await query
            .OrderByDescending(j => j.CreatedAt)
            .Select(j => (object)new
            {
                id = j.Id,
                workspaceId = j.WorkspaceId,
                documentCollectionId = j.DocumentCollectionId,
                jobType = j.JobType.ToString(),
                actualModel = j.ActualModel,
                status = j.Status.ToString(),
                totalItems = j.TotalItems,
                completedItems = j.CompletedItems,
                promptTokens = j.PromptTokens,
                completionTokens = j.CompletionTokens,
                totalTokens = j.TotalTokens,
                requestCount = j.RequestCount,
                maxTotalTokens = j.MaxTotalTokens,
                maxRequests = j.MaxRequests,
                remainingTotalTokens = JobBudgetHelpers.ComputeRemaining(j.MaxTotalTokens, j.TotalTokens),
                remainingRequests = JobBudgetHelpers.ComputeRemaining(j.MaxRequests, j.RequestCount),
                budgetRevision = j.BudgetRevision,
                transientRetryCount = j.TransientRetryCount,
                repairCount = j.RepairCount,
                processingDurationMs = j.ProcessingDurationMs,
                errorCode = j.ErrorCode,
                errorMessage = j.ErrorMessage,
                createdAt = j.CreatedAt,
                updatedAt = j.UpdatedAt
            })
            .ToListAsync(ct);

        return UseCaseResult<IReadOnlyList<object>>.Ok(jobs);
    }

    public async Task<UseCaseResult<object>> CreateJobAsync(
        Guid ownerId,
        CreateProcessingJobCommand cmd,
        CancellationToken ct)
    {
        var jobType = ProcessingJobType.KnowledgeExtract;
        if (!string.IsNullOrWhiteSpace(cmd.JobType))
        {
            if (int.TryParse(cmd.JobType.Trim(), out _)
                || !Enum.TryParse<ProcessingJobType>(cmd.JobType.Trim(), ignoreCase: true, out jobType)
                || !Enum.IsDefined(jobType))
            {
                return UseCaseResult<object>.BadRequest($"Invalid jobType '{cmd.JobType}'.");
            }
        }

        Guid workspaceId;
        Guid? docCollectionId = null;
        string? sourceManifestHash = null;
        int totalItems;

        if (cmd.DocumentCollectionId.HasValue && cmd.DocumentCollectionId.Value != Guid.Empty)
        {
            var doc = await db.DocumentCollections
                .AsNoTracking()
                .Where(d => d.Id == cmd.DocumentCollectionId.Value)
                .Select(d => new
                {
                    d.Id,
                    d.WorkspaceId,
                    d.SourceManifestHash,
                    ChunkCount = d.Chunks.Count,
                    PendingOcrCount = d.SourceFiles.Count(f => f.ExtractionStatus == SourceExtractionStatus.PendingOcr)
                })
                .FirstOrDefaultAsync(ct);

            if (doc is null)
            {
                return UseCaseResult<object>.NotFound("Document collection not found.");
            }

            var docPerm = await workspaceResolver.EnsureWorkspacePermissionAsync(
                doc.WorkspaceId, ownerId, requireWrite: true, "Document collection not found.", ct);
            if (!docPerm.IsSuccess)
            {
                return UseCaseResult<object>.PropagateError(docPerm);
            }

            if (cmd.WorkspaceId.HasValue && cmd.WorkspaceId.Value != Guid.Empty && cmd.WorkspaceId.Value != doc.WorkspaceId)
            {
                var wsCheck = await workspaceResolver.ResolveWorkspaceAccessAsync(ownerId, cmd.WorkspaceId.Value, null, requireWrite: true, ct);
                if (!wsCheck.IsSuccess)
                {
                    return UseCaseResult<object>.PropagateError(wsCheck);
                }

                return UseCaseResult<object>.BadRequest(
                    "The provided workspaceId does not match the owning workspace of documentCollectionId.");
            }

            workspaceId = doc.WorkspaceId;
            docCollectionId = doc.Id;
            sourceManifestHash = doc.SourceManifestHash;

            if (jobType == ProcessingJobType.DocumentOcr)
            {
                if (doc.PendingOcrCount == 0)
                {
                    return UseCaseResult<object>.BadRequest("Document collection has no files pending OCR extraction.");
                }

                totalItems = doc.PendingOcrCount;
            }
            else if (jobType == ProcessingJobType.DocumentIngest)
            {
                if (doc.PendingOcrCount == 0 && doc.ChunkCount == 0)
                {
                    return UseCaseResult<object>.BadRequest("Document collection has no chunks or pending OCR files to process.");
                }

                totalItems = doc.PendingOcrCount > 0 ? doc.PendingOcrCount : doc.ChunkCount;
            }
            else
            {
                if (doc.ChunkCount == 0)
                {
                    return UseCaseResult<object>.BadRequest("Document collection has no chunks to process.");
                }

                totalItems = doc.ChunkCount;
            }
        }
        else if (jobType == ProcessingJobType.IndexEmbeddings)
        {
            var wsRes = await workspaceResolver.ResolveWorkspaceAccessAsync(ownerId, cmd.WorkspaceId, null, requireWrite: true, ct);
            if (!wsRes.IsSuccess)
            {
                return UseCaseResult<object>.PropagateError(wsRes);
            }

            workspaceId = wsRes.Value.WorkspaceId;
            var unindexedChunks = await db.DocumentChunks
                .AsNoTracking()
                .CountAsync(c => c.DocumentCollection!.WorkspaceId == workspaceId
                    && c.Embedding == null, ct);
            var unindexedNotes = await db.Notes
                .AsNoTracking()
                .CountAsync(n => n.WorkspaceId == workspaceId
                    && n.Embedding == null, ct);

            totalItems = unindexedChunks + unindexedNotes;
            if (totalItems == 0)
            {
                var allChunks = await db.DocumentChunks
                    .AsNoTracking()
                    .CountAsync(c => c.DocumentCollection!.WorkspaceId == workspaceId, ct);
                var allNotes = await db.Notes
                    .AsNoTracking()
                    .CountAsync(n => n.WorkspaceId == workspaceId, ct);
                totalItems = allChunks + allNotes;
            }

            if (totalItems == 0)
            {
                return UseCaseResult<object>.BadRequest("Workspace has no document chunks or notes to index embeddings.");
            }
        }
        else
        {
            return UseCaseResult<object>.BadRequest("documentCollectionId is required and must be a valid non-empty GUID.");
        }

        var credResolution = credentialProvider.ResolveActiveCredential();
        if (!credResolution.Succeeded)
        {
            return UseCaseResult<object>.ServiceUnavailable(
                credResolution.ErrorMessage ?? "AI service is unavailable.",
                credResolution.ErrorCode ?? "AiProviderUnavailable");
        }

        var effectiveModel = jobType == ProcessingJobType.IndexEmbeddings
            ? embeddingProviderFactory.ResolveActiveEmbeddingModel(credResolution.Provider)
            : credResolution.Model;

        var quotaCheck = await quotaService.CheckAvailabilityAsync(
            ownerId,
            checkActiveJobCap: true,
            estimatedTokens: 0,
            workspaceId: workspaceId,
            ct);
        if (!quotaCheck.Allowed)
        {
            return QuotaResultMapper.ToFailureResult(quotaCheck);
        }

        var quotaSnap = quotaCheck.Snapshot!;
        if ((cmd.HasCustomMaxTotalTokens && cmd.MaxTotalTokens > quotaSnap.DailyTokensLimit)
            || (cmd.HasCustomMaxRequests && cmd.MaxRequests > quotaSnap.DailyRequestsLimit))
        {
            return UseCaseResult<object>.BadRequestPayload(new
            {
                error = $"Requested job budget (maxTotalTokens={cmd.MaxTotalTokens}, maxRequests={cmd.MaxRequests}) exceeds your daily AI quota limits (dailyTokensLimit={quotaSnap.DailyTokensLimit}, dailyRequestsLimit={quotaSnap.DailyRequestsLimit}).",
                errorCode = "BudgetExceedsUserQuota",
                dailyTokensLimit = quotaSnap.DailyTokensLimit,
                dailyRequestsLimit = quotaSnap.DailyRequestsLimit
            });
        }

        var wsQuota = await quotaService.GetWorkspaceQuotaSnapshotAsync(workspaceId, ct);
        if ((cmd.HasCustomMaxTotalTokens && cmd.MaxTotalTokens > wsQuota.DailyTokensLimit)
            || (cmd.HasCustomMaxRequests && cmd.MaxRequests > wsQuota.DailyRequestsLimit))
        {
            return UseCaseResult<object>.BadRequestPayload(new
            {
                error = $"Requested job budget (maxTotalTokens={cmd.MaxTotalTokens}, maxRequests={cmd.MaxRequests}) exceeds the workspace daily AI quota limits (dailyTokensLimit={wsQuota.DailyTokensLimit}, dailyRequestsLimit={wsQuota.DailyRequestsLimit}).",
                errorCode = "BudgetExceedsWorkspaceQuota",
                dailyTokensLimit = wsQuota.DailyTokensLimit,
                dailyRequestsLimit = wsQuota.DailyRequestsLimit
            });
        }

        var effectiveTokenCeiling = Math.Min(quotaSnap.DailyTokensLimit, wsQuota.DailyTokensLimit);
        var effectiveRequestCeiling = Math.Min(quotaSnap.DailyRequestsLimit, wsQuota.DailyRequestsLimit);

        var effectiveMaxTotalTokens = cmd.HasCustomMaxTotalTokens
            ? cmd.MaxTotalTokens
            : Math.Min(cmd.MaxTotalTokens, effectiveTokenCeiling);
        var effectiveMaxRequests = cmd.HasCustomMaxRequests
            ? cmd.MaxRequests
            : Math.Min(cmd.MaxRequests, effectiveRequestCeiling);

        var now = DateTime.UtcNow;
        var job = new ProcessingJob
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            OwnerId = ownerId,
            DocumentCollectionId = docCollectionId,
            JobType = jobType,
            Provider = credResolution.Provider,
            Model = effectiveModel,
            SourceManifestHash = sourceManifestHash,
            Status = JobStatus.Queued,
            TotalItems = totalItems,
            CompletedItems = 0,
            MaxTotalTokens = effectiveMaxTotalTokens,
            MaxRequests = effectiveMaxRequests,
            BudgetRevision = 0,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.ProcessingJobs.Add(job);
        await db.SaveChangesAsync(ct);

        return UseCaseResult<object>.Created($"/api/jobs/{job.Id}", new
        {
            id = job.Id,
            workspaceId = job.WorkspaceId,
            documentCollectionId = job.DocumentCollectionId,
            jobType = job.JobType.ToString(),
            status = job.Status.ToString(),
            totalItems = job.TotalItems,
            completedItems = job.CompletedItems,
            maxTotalTokens = job.MaxTotalTokens,
            maxRequests = job.MaxRequests,
            remainingTotalTokens = JobBudgetHelpers.ComputeRemaining(job.MaxTotalTokens, job.TotalTokens),
            remainingRequests = JobBudgetHelpers.ComputeRemaining(job.MaxRequests, job.RequestCount),
            budgetRevision = job.BudgetRevision,
            createdAt = job.CreatedAt
        });
    }

    public async Task<UseCaseResult<JobStatusSnapshotResult>> GetJobStatusSnapshotAsync(
        Guid ownerId,
        Guid jobId,
        CancellationToken ct)
    {
        var job = await db.ProcessingJobs
            .AsNoTracking()
            .Where(j => j.Id == jobId)
            .Select(j => new
            {
                j.Id,
                j.WorkspaceId,
                j.DocumentCollectionId,
                j.JobType,
                j.ActualModel,
                j.Status,
                j.TotalItems,
                j.CompletedItems,
                j.PromptTokens,
                j.CompletionTokens,
                j.TotalTokens,
                j.RequestCount,
                j.MaxTotalTokens,
                j.MaxRequests,
                j.BudgetRevision,
                j.TransientRetryCount,
                j.RepairCount,
                j.ProcessingDurationMs,
                j.ErrorCode,
                j.ErrorMessage,
                j.UpdatedAt
            })
            .FirstOrDefaultAsync(ct);

        if (job is null)
        {
            return UseCaseResult<JobStatusSnapshotResult>.NotFound("Processing job not found.");
        }

        var perm = await workspaceResolver.EnsureWorkspacePermissionAsync(
            job.WorkspaceId, ownerId, requireWrite: false, "Processing job not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<JobStatusSnapshotResult>.PropagateError(perm);
        }

        var etag = JobBudgetHelpers.ComputeStrongStatusEtag(
            job.Id,
            job.JobType,
            job.ActualModel,
            job.Status,
            job.TotalItems,
            job.CompletedItems,
            job.PromptTokens,
            job.CompletionTokens,
            job.TotalTokens,
            job.RequestCount,
            job.MaxTotalTokens,
            job.MaxRequests,
            job.BudgetRevision,
            job.TransientRetryCount,
            job.RepairCount,
            job.ProcessingDurationMs,
            job.ErrorCode,
            job.ErrorMessage,
            job.UpdatedAt);

        var payload = JobBudgetHelpers.ToStatusPayload(
            job.Id,
            job.DocumentCollectionId,
            job.JobType,
            job.ActualModel,
            job.Status,
            job.TotalItems,
            job.CompletedItems,
            job.PromptTokens,
            job.CompletionTokens,
            job.TotalTokens,
            job.RequestCount,
            job.MaxTotalTokens,
            job.MaxRequests,
            job.BudgetRevision,
            job.TransientRetryCount,
            job.RepairCount,
            job.ProcessingDurationMs,
            job.ErrorCode,
            job.ErrorMessage,
            job.UpdatedAt);

        return UseCaseResult<JobStatusSnapshotResult>.Ok(new JobStatusSnapshotResult(payload, etag));
    }

    public async Task<UseCaseResult<object>> GetJobDetailAsync(
        Guid ownerId,
        Guid jobId,
        CancellationToken ct)
    {
        var job = await db.ProcessingJobs
            .AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == jobId, ct);

        if (job is null)
        {
            return UseCaseResult<object>.NotFound("Processing job not found.");
        }

        var perm = await workspaceResolver.EnsureWorkspacePermissionAsync(
            job.WorkspaceId, ownerId, requireWrite: false, "Processing job not found.", ct);
        if (!perm.IsSuccess)
        {
            return UseCaseResult<object>.PropagateError(perm);
        }

        return UseCaseResult<object>.Ok(new
        {
            id = job.Id,
            workspaceId = job.WorkspaceId,
            documentCollectionId = job.DocumentCollectionId,
            jobType = job.JobType.ToString(),
            actualModel = job.ActualModel,
            status = job.Status.ToString(),
            totalItems = job.TotalItems,
            completedItems = job.CompletedItems,
            promptTokens = job.PromptTokens,
            completionTokens = job.CompletionTokens,
            totalTokens = job.TotalTokens,
            requestCount = job.RequestCount,
            maxTotalTokens = job.MaxTotalTokens,
            maxRequests = job.MaxRequests,
            remainingTotalTokens = JobBudgetHelpers.ComputeRemaining(job.MaxTotalTokens, job.TotalTokens),
            remainingRequests = JobBudgetHelpers.ComputeRemaining(job.MaxRequests, job.RequestCount),
            budgetRevision = job.BudgetRevision,
            transientRetryCount = job.TransientRetryCount,
            repairCount = job.RepairCount,
            processingDurationMs = job.ProcessingDurationMs,
            errorCode = job.ErrorCode,
            errorMessage = job.ErrorMessage,
            createdAt = job.CreatedAt,
            updatedAt = job.UpdatedAt
        });
    }
}
