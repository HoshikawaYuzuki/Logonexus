using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Logonexus.Api.Application.Common;
using Logonexus.Api.Application.Documents;
using Logonexus.Api.Application.Knowledge;
using Logonexus.Api.Data;
using Logonexus.Api.Services;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Core.Services;
using Logonexus.Module.Ai.Providers;
using Logonexus.Module.Ai.Services;
using Logonexus.Module.Documents.Services;
using Logonexus.Module.Knowledge.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Logonexus.Api.Application.Jobs;

internal sealed record JobExecutionOptions(
    Func<TimeSpan, CancellationToken, Task>? DelayAsync = null,
    Func<int, TimeSpan>? JitterProvider = null,
    TimeSpan? RunDurationOverride = null,
    Func<Guid, Task>? OnBeforeFinallyStatusQueryAsync = null);

/// <summary>
/// Orchestrates execution of a single ProcessingJob independently of BackgroundService loops,
/// enforcing lease fencing, operator credentials, per-user daily quota, job budget, and Layer-1 transient retry.
/// </summary>
internal sealed class ProcessingJobExecutor(
    IServiceScopeFactory scopeFactory,
    IJobCancellationRegistry cancellationRegistry,
    JobPersistenceStore persistenceStore,
    IActiveJobClaimRegistry claimRegistry,
    IJobExecutionObserver executionObserver,
    BackgroundWorkerRuntimeOptions runtimeOptions,
    TimeProvider timeProvider,
    ILogger<ProcessingJobExecutor> logger)
{
    public async Task<bool> TryExecuteNextJobAsync(
        string workerInstanceId,
        JobExecutionOptions? execOptions,
        CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
        var staleThreshold = timeProvider.GetUtcNow().UtcDateTime - JobBatchPolicy.LeaseTimeout;

        var candidate = await db.ProcessingJobs
            .AsNoTracking()
            .Where(j => j.Status == JobStatus.Queued || (j.Status == JobStatus.Processing && j.UpdatedAt < staleThreshold))
            .OrderBy(j => j.CreatedAt)
            .ThenBy(j => j.Id)
            .Select(j => new { j.Id })
            .FirstOrDefaultAsync(ct);

        if (candidate is null) return false;

        return await TryClaimAndExecuteCandidateAsync(candidate.Id, staleThreshold, workerInstanceId, execOptions, ct);
    }

    public async Task<bool> TryClaimAndExecuteCandidateAsync(
        Guid candidateJobId,
        DateTime staleThreshold,
        string workerInstanceId,
        JobExecutionOptions? execOptions,
        CancellationToken ct)
    {
        if (!claimRegistry.TryAcquire(workerInstanceId, candidateJobId))
        {
            return false;
        }

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
        var providerFactory = scope.ServiceProvider.GetRequiredService<IAiProviderFactory>();
        var credentialProvider = scope.ServiceProvider.GetRequiredService<ISystemAiCredentialProvider>();
        var quotaService = scope.ServiceProvider.GetRequiredService<IAiUsageQuotaService>();
        var knowledgePersistence = scope.ServiceProvider.GetRequiredService<KnowledgePersistenceService>();
        var fileStorage = scope.ServiceProvider.GetRequiredService<IFileStorageService>();
        var imageOcrProvider = scope.ServiceProvider.GetRequiredService<IImageOcrProvider>();
        var embeddingProviderFactory = scope.ServiceProvider.GetRequiredService<IEmbeddingProviderFactory>();
        var aiOptions = scope.ServiceProvider.GetService<IOptionsMonitor<AiServiceOptions>>()?.CurrentValue ?? new AiServiceOptions();

        try
        {
            var claimId = Guid.NewGuid();
            var currentLease = persistenceStore.NextLeaseTimestampFromProvider(timeProvider.GetUtcNow().UtcDateTime);
            if (!await persistenceStore.TryClaimJobAsync(db, candidateJobId, staleThreshold, currentLease, claimId, ct))
            {
                return false;
            }

            var job = await db.ProcessingJobs
                .AsNoTracking()
                .Include(j => j.DocumentCollection)
                .FirstOrDefaultAsync(j => j.Id == candidateJobId, ct);

            if (job is null) return false;

            await ExecuteClaimedJobInternalAsync(
                scope,
                db,
                providerFactory,
                credentialProvider,
                quotaService,
                knowledgePersistence,
                fileStorage,
                imageOcrProvider,
                embeddingProviderFactory,
                aiOptions,
                job,
                claimId,
                currentLease,
                execOptions,
                ct);

            return true;
        }
        finally
        {
            try
            {
                if (execOptions?.OnBeforeFinallyStatusQueryAsync is not null)
                {
                    await execOptions.OnBeforeFinallyStatusQueryAsync(candidateJobId);
                }
                else
                {
                    await executionObserver.OnBeforeFinallyStatusQueryAsync(candidateJobId);
                }

                _ = await db.ProcessingJobs
                    .AsNoTracking()
                    .Where(j => j.Id == candidateJobId)
                    .Select(j => j.Status)
                    .FirstOrDefaultAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                var exInfo = SafeExceptionLogInfo.Inspect(ex);
                logger.LogWarning(
                    "Failed to query final status for job {JobId} in finally block (exceptionType={ExceptionType}, innerType={InnerExceptionType}, sqlState={SqlState}).",
                    candidateJobId, exInfo.ExceptionType, exInfo.InnerExceptionType, exInfo.SqlState);
            }
            finally
            {
                claimRegistry.Release(workerInstanceId, candidateJobId);
            }
        }
    }

    private async Task ExecuteClaimedJobInternalAsync(
        IServiceScope scope,
        LogonexusDbContext db,
        IAiProviderFactory providerFactory,
        ISystemAiCredentialProvider credentialProvider,
        IAiUsageQuotaService quotaService,
        KnowledgePersistenceService knowledgePersistence,
        IFileStorageService fileStorage,
        IImageOcrProvider imageOcrProvider,
        IEmbeddingProviderFactory embeddingProviderFactory,
        AiServiceOptions aiOptions,
        ProcessingJob job,
        Guid claimId,
        DateTime currentLease,
        JobExecutionOptions? execOptions,
        CancellationToken stoppingToken)
    {
        var runDuration = execOptions?.RunDurationOverride ?? runtimeOptions.MaxRunDuration;
        var effectiveDeadline = runDuration > TimeSpan.Zero ? runDuration : TimeSpan.FromMilliseconds(1);
        using var deadlineCts = new CancellationTokenSource(effectiveDeadline);
        using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, deadlineCts.Token);
        using var reg = cancellationRegistry.RegisterJob(job.Id, jobCts);

        var runStopwatch = Stopwatch.StartNew();
        var committedDurationMs = 0L;
        var runStartUtc = timeProvider.GetUtcNow().UtcDateTime;
        var delayAsync = execOptions?.DelayAsync ?? runtimeOptions.DelayAsync ?? ((d, c) => Task.Delay(d, c));
        var jitterProvider = execOptions?.JitterProvider ?? runtimeOptions.JitterProvider;

        long FlushDurationDelta()
        {
            var elapsed = runStopwatch.ElapsedMilliseconds;
            var delta = Math.Max(0L, elapsed - committedDurationMs);
            committedDurationMs = elapsed;
            return delta;
        }

        try
        {
            var (sourceValid, sourceErr) = await JobSourceIntegrityService.VerifyJobSourceIntegrityAsync(job, jobCts.Token);
            if (!sourceValid)
            {
                await persistenceStore.TryFencedFailJobAsync(
                    db, job.Id, currentLease, claimId,
                    sourceErr ?? "Document source integrity verification failed.",
                    jobCts.Token,
                    durationDeltaMs: FlushDurationDelta(),
                    errorCode: "SourceIntegrityInvalid");
                return;
            }

            var cred = credentialProvider.ResolveActiveCredential();
            if (!cred.Succeeded)
            {
                await persistenceStore.TryFencedFailJobAsync(
                    db, job.Id, currentLease, claimId,
                    cred.ErrorMessage ?? "AI service is unavailable.",
                    jobCts.Token,
                    durationDeltaMs: FlushDurationDelta(),
                    errorCode: cred.ErrorCode ?? "AiProviderUnavailable");
                return;
            }

            if (job.JobType == ProcessingJobType.IndexEmbeddings)
            {
                await ExecuteIndexEmbeddingsLoopAsync(
                    db,
                    embeddingProviderFactory,
                    quotaService,
                    cred,
                    job,
                    claimId,
                    currentLease,
                    runStartUtc,
                    runDuration,
                    delayAsync,
                    jitterProvider,
                    FlushDurationDelta,
                    jobCts.Token);
                return;
            }

            IAiProvider aiProvider;
            try
            {
                aiProvider = providerFactory.GetActiveProvider();
            }
            catch (AiProviderError ex)
            {
                await persistenceStore.TryFencedFailJobAsync(
                    db, job.Id, currentLease, claimId,
                    JobBatchPolicy.SanitizeErrorMessage(ex.Message),
                    jobCts.Token,
                    durationDeltaMs: FlushDurationDelta(),
                    errorCode: ex.ErrorCode == AiErrorCode.InvalidApiKey ? "AiProviderUnavailable" : ex.ErrorCode.ToString());
                return;
            }

            var pendingOcrFiles = job.DocumentCollectionId.HasValue
                && job.JobType is ProcessingJobType.DocumentOcr or ProcessingJobType.DocumentIngest
                ? await db.SourceFiles
                    .AsNoTracking()
                    .Where(f => f.DocumentCollectionId == job.DocumentCollectionId.Value
                        && f.ExtractionStatus == SourceExtractionStatus.PendingOcr)
                    .OrderBy(f => f.SortOrder)
                    .ToListAsync(jobCts.Token)
                : new List<SourceFile>();

            if (pendingOcrFiles.Count > 0)
            {
                await ExecuteDocumentOcrLoopAsync(
                    db,
                    fileStorage,
                    imageOcrProvider,
                    quotaService,
                    aiOptions,
                    cred,
                    job,
                    pendingOcrFiles,
                    claimId,
                    currentLease,
                    runStartUtc,
                    runDuration,
                    delayAsync,
                    jitterProvider,
                    FlushDurationDelta,
                    jobCts.Token);
                return;
            }

            var chunks = job.DocumentCollectionId.HasValue
                ? await db.DocumentChunks
                    .AsNoTracking()
                    .Where(c => c.DocumentCollectionId == job.DocumentCollectionId.Value)
                    .OrderBy(c => c.Order)
                    .ToListAsync(jobCts.Token)
                : new List<DocumentChunk>();

            var totalItems = chunks.Count > 0 ? chunks.Count : Math.Max(1, job.TotalItems);
            var completedItems = Math.Clamp(job.CompletedItems, 0, totalItems);
            var totalTokens = job.TotalTokens;
            var requestCount = job.RequestCount;

            while (completedItems < totalItems)
            {
                jobCts.Token.ThrowIfCancellationRequested();

                var remainingRunTime = runDuration - (timeProvider.GetUtcNow().UtcDateTime - runStartUtc);
                var loopDecision = JobBatchPolicy.EvaluateLoopBoundary(
                    remainingRunTime,
                    runDuration,
                    requestCount,
                    job.MaxRequests,
                    totalTokens,
                    job.MaxTotalTokens);
                if (loopDecision.Kind != PreDispatchStopDecisionKind.Proceed)
                {
                    await persistenceStore.TryFencedFailJobAsync(
                        db, job.Id, currentLease, claimId,
                        loopDecision.ErrorMessage!,
                        jobCts.Token,
                        durationDeltaMs: FlushDurationDelta(),
                        errorCode: loopDecision.ErrorCode);
                    return;
                }

                var batchChunks = chunks.Count > 0
                    ? SelectNextChunkBatch(chunks, completedItems)
                    : new List<DocumentChunk>();

                var batchCount = batchChunks.Count > 0 ? batchChunks.Count : Math.Min(JobBatchPolicy.MaxBatchSize, totalItems - completedItems);
                var batchChars = batchChunks.Sum(c => c.Content.Length);
                var estimatedInputTokens = Math.Max(64, (batchChars / 3) + (batchCount * 16));
                var estimatedTotalTokens = estimatedInputTokens + Math.Max(150, batchChars / 2);

                var isKnowledgeExtract = job.JobType == ProcessingJobType.KnowledgeExtract && batchChunks.Count > 0;
                List<SourceChunkInput>? extractionInputs = null;
                string? baseSystemPrompt = null;
                string? baseUserPrompt = null;
                if (isKnowledgeExtract)
                {
                    extractionInputs = batchChunks
                        .Select(c => new SourceChunkInput(c.Id, c.StableId, c.Order, c.Content))
                        .ToList();
                    var existingEntities = job.DocumentCollectionId.HasValue
                        ? await db.KnowledgeEntities
                            .AsNoTracking()
                            .Where(e => e.DocumentCollectionId == job.DocumentCollectionId.Value)
                            .ToListAsync(jobCts.Token)
                        : [];
                    (baseSystemPrompt, baseUserPrompt) = KnowledgeExtractor.BuildPrompt(extractionInputs, existingEntities);
                }

                var maxRepairTurns = isKnowledgeExtract ? AiRetryPolicy.MaxRepairAttempts : 0;
                string? lastStructuralError = null;

                for (var repairTurn = 0; repairTurn <= maxRepairTurns; repairTurn++)
                {
                    var turnRemainingRunTime = runDuration - (timeProvider.GetUtcNow().UtcDateTime - runStartUtc);
                    var preDispatch = JobBatchPolicy.EvaluatePreDispatch(
                        turnRemainingRunTime,
                        runDuration,
                        requestCount,
                        job.MaxRequests,
                        totalTokens,
                        job.MaxTotalTokens,
                        estimatedTotalTokens);

                    if (preDispatch.Kind != PreDispatchStopDecisionKind.Proceed)
                    {
                        await persistenceStore.TryFencedFailJobAsync(
                            db, job.Id, currentLease, claimId,
                            preDispatch.ErrorMessage!,
                            jobCts.Token,
                            durationDeltaMs: FlushDurationDelta(),
                            errorCode: preDispatch.ErrorCode);
                        return;
                    }

                    var quotaReservation = await quotaService.TryReserveForRequestAsync(
                        job.OwnerId,
                        checkActiveJobCap: false,
                        estimatedTokens: estimatedTotalTokens,
                        workspaceId: job.WorkspaceId,
                        jobCts.Token);

                    if (!quotaReservation.Allowed)
                    {
                        await persistenceStore.TryFencedFailJobAsync(
                            db, job.Id, currentLease, claimId,
                            quotaReservation.ErrorMessage ?? "Daily AI usage quota exceeded.",
                            jobCts.Token,
                            durationDeltaMs: FlushDurationDelta(),
                            errorCode: quotaReservation.ErrorCode ?? "DailyQuotaExceeded");
                        return;
                    }

                    var remainingBudget = Math.Max(0L, (long)job.MaxTotalTokens - totalTokens);
                    var maxOutTokens = JobBatchPolicy.ComputeMaxOutputTokensForRequest(
                        remainingBudget,
                        estimatedInputTokens,
                        aiOptions.MaxOutputTokensCap);

                    AiRequest request;
                    if (isKnowledgeExtract)
                    {
                        var (sysPrompt, usrPrompt) = repairTurn == 0
                            ? (baseSystemPrompt!, baseUserPrompt!)
                            : KnowledgeExtractor.BuildRepairPrompt(
                                repairTurn,
                                lastStructuralError ?? "Validation failed.",
                                baseSystemPrompt!,
                                baseUserPrompt!);
                        request = new AiRequest(
                            cred.Model,
                            sysPrompt,
                            usrPrompt,
                            maxOutTokens,
                            aiOptions.DefaultTemperature);
                    }
                    else
                    {
                        request = BuildAiRequest(
                            job,
                            cred.Model,
                            batchChunks,
                            maxOutTokens,
                            aiOptions.DefaultTemperature);
                    }

                    AiResponse? aiResponse = null;
                    var transientAttempts = 0;
                    var firstReservationUsed = true;

                    while (true)
                    {
                        jobCts.Token.ThrowIfCancellationRequested();

                        var dispatchLease = persistenceStore.NextLeaseTimestampFromProvider(currentLease);
                        var marked = await persistenceStore.TryMarkDispatchAndIncrementCountersAsync(
                            db,
                            job.Id,
                            currentLease,
                            dispatchLease,
                            claimId,
                            incrementRepairCounter: repairTurn > 0 && transientAttempts == 0,
                            incrementTransientCounter: transientAttempts > 0,
                            jobCts.Token);

                        if (!marked)
                        {
                            logger.LogWarning("Job {JobId} lost worker lease during dispatch mark (claimId={ClaimId}).", job.Id, claimId);
                            return;
                        }

                        currentLease = dispatchLease;
                        requestCount++;

                        try
                        {
                            aiResponse = await aiProvider.CompleteAsync(request, jobCts.Token);
                            await quotaService.RecordUsageAsync(
                                new AiUsageRecordRequest(
                                    UserId: job.OwnerId,
                                    JobId: job.Id,
                                    OperationType: job.JobType.ToString(),
                                    Provider: cred.Provider,
                                    Model: aiResponse.ModelUsed,
                                    PromptTokens: aiResponse.PromptTokens,
                                    CompletionTokens: aiResponse.CompletionTokens,
                                    TotalTokens: aiResponse.TotalTokens,
                                    Success: true,
                                    RequestAlreadyReserved: firstReservationUsed,
                                    WorkspaceId: job.WorkspaceId),
                                jobCts.Token);
                            firstReservationUsed = false;
                            break;
                        }
                        catch (AiProviderError ex)
                        {
                            var auditErrCode = ex.ErrorCode == AiErrorCode.InvalidApiKey ? "AiProviderUnavailable" : ex.ErrorCode.ToString();
                            await quotaService.RecordUsageAsync(
                                new AiUsageRecordRequest(
                                    UserId: job.OwnerId,
                                    JobId: job.Id,
                                    OperationType: job.JobType.ToString(),
                                    Provider: cred.Provider,
                                    Model: ex.ModelUsed ?? cred.Model,
                                    PromptTokens: ex.PromptTokens,
                                    CompletionTokens: ex.CompletionTokens,
                                    TotalTokens: ex.TotalTokens,
                                    Success: false,
                                    ErrorCode: auditErrCode,
                                    RequestAlreadyReserved: firstReservationUsed,
                                    WorkspaceId: job.WorkspaceId),
                                jobCts.Token);
                            firstReservationUsed = false;

                            if (ex.TotalTokens > 0 || ex.PromptTokens > 0 || ex.CompletionTokens > 0)
                            {
                                var usageLease = persistenceStore.NextLeaseTimestampFromProvider(currentLease);
                                var usageCommitted = await persistenceStore.TryCommitTransientUsageOnlyAsync(
                                    db,
                                    job.Id,
                                    currentLease,
                                    usageLease,
                                    claimId,
                                    ex.PromptTokens,
                                    ex.CompletionTokens,
                                    ex.TotalTokens,
                                    ex.ModelUsed,
                                    jobCts.Token,
                                    durationDeltaMs: FlushDurationDelta());
                                if (!usageCommitted) return;
                                currentLease = usageLease;
                                totalTokens = JobBatchPolicy.CheckedAddClamped(totalTokens, ex.TotalTokens);
                            }

                            var remAfterErr = runDuration - (timeProvider.GetUtcNow().UtcDateTime - runStartUtc);
                            var retryDecision = requestCount < job.MaxRequests
                                ? AiRetryPolicy.EvaluateTransientRetry(ex.ErrorCode, ex.RetryAfter, transientAttempts, remAfterErr, jitterProvider)
                                : new TransientRetryDecision(false, TimeSpan.Zero, "Job request budget exhausted.");

                            if (!retryDecision.ShouldRetry)
                            {
                                var safeMsg = JobBatchPolicy.SanitizeErrorMessage(ex.Message);
                                await persistenceStore.TryFencedFailJobAsync(
                                    db, job.Id, currentLease, claimId,
                                    safeMsg,
                                    jobCts.Token,
                                    durationDeltaMs: FlushDurationDelta(),
                                    errorCode: auditErrCode);
                                return;
                            }

                            await delayAsync(retryDecision.Delay, jobCts.Token);
                            transientAttempts++;
                        }
                    }

                    if (aiResponse is null)
                    {
                        break;
                    }

                    if (!isKnowledgeExtract)
                    {
                        var commitLease = persistenceStore.NextLeaseTimestampFromProvider(currentLease);
                        var committed = await persistenceStore.TryCommitBatchProgressAndUsageAsync(
                            db,
                            job.Id,
                            currentLease,
                            commitLease,
                            claimId,
                            completedDelta: batchCount,
                            promptDelta: aiResponse.PromptTokens,
                            completionDelta: aiResponse.CompletionTokens,
                            totalDelta: aiResponse.TotalTokens,
                            actualModel: aiResponse.ModelUsed,
                            jobCts.Token,
                            durationDeltaMs: FlushDurationDelta());

                        if (!committed)
                        {
                            logger.LogWarning("Job {JobId} lost worker lease during progress commit (claimId={ClaimId}).", job.Id, claimId);
                            return;
                        }

                        currentLease = commitLease;
                        completedItems += batchCount;
                        totalTokens = JobBatchPolicy.CheckedAddClamped(totalTokens, aiResponse.TotalTokens);
                        break;
                    }

                    if (aiResponse.FinishReason == FinishReason.ContentFiltered)
                    {
                        if (aiResponse.TotalTokens > 0 || aiResponse.PromptTokens > 0 || aiResponse.CompletionTokens > 0)
                        {
                            var usageLease = persistenceStore.NextLeaseTimestampFromProvider(currentLease);
                            var usageCommitted = await persistenceStore.TryCommitTransientUsageOnlyAsync(
                                db, job.Id, currentLease, usageLease, claimId,
                                aiResponse.PromptTokens, aiResponse.CompletionTokens, aiResponse.TotalTokens, aiResponse.ModelUsed,
                                jobCts.Token, durationDeltaMs: FlushDurationDelta());
                            if (!usageCommitted) return;
                            currentLease = usageLease;
                        }

                        await persistenceStore.TryFencedFailJobAsync(
                            db, job.Id, currentLease, claimId,
                            "Knowledge extraction response was blocked by content filter.",
                            jobCts.Token,
                            durationDeltaMs: FlushDurationDelta(),
                            errorCode: "ContentFiltered");
                        return;
                    }

                    IReadOnlyList<ExtractedKnowledgeEntityCandidate>? parsedEntities = null;
                    IReadOnlyList<ExtractedKnowledgeFactCandidate>? parsedFacts = null;
                    lastStructuralError = null;

                    if (aiResponse.FinishReason == FinishReason.MaxTokens)
                    {
                        lastStructuralError = "Knowledge extraction output was truncated because MaxTokens limit was reached.";
                    }
                    else if (aiResponse.FinishReason != FinishReason.Stop)
                    {
                        lastStructuralError = $"Knowledge extraction did not complete successfully (FinishReason: {aiResponse.FinishReason}).";
                    }
                    else
                    {
                        try
                        {
                            (parsedEntities, parsedFacts) = KnowledgeExtractor.ParseAndValidateResponse(aiResponse.Content, extractionInputs!);
                        }
                        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
                        {
                            lastStructuralError = $"Invalid knowledge schema or ungrounded evidence: {ex.Message}";
                        }
                    }

                    if (lastStructuralError is not null)
                    {
                        if (aiResponse.TotalTokens > 0 || aiResponse.PromptTokens > 0 || aiResponse.CompletionTokens > 0)
                        {
                            var usageLease = persistenceStore.NextLeaseTimestampFromProvider(currentLease);
                            var usageCommitted = await persistenceStore.TryCommitTransientUsageOnlyAsync(
                                db,
                                job.Id,
                                currentLease,
                                usageLease,
                                claimId,
                                aiResponse.PromptTokens,
                                aiResponse.CompletionTokens,
                                aiResponse.TotalTokens,
                                aiResponse.ModelUsed,
                                jobCts.Token,
                                durationDeltaMs: FlushDurationDelta());
                            if (!usageCommitted) return;
                            currentLease = usageLease;
                            totalTokens = JobBatchPolicy.CheckedAddClamped(totalTokens, aiResponse.TotalTokens);
                        }

                        if (repairTurn < maxRepairTurns)
                        {
                            continue;
                        }

                        await persistenceStore.TryFencedFailJobAsync(
                            db, job.Id, currentLease, claimId,
                            JobBatchPolicy.SanitizeErrorMessage(lastStructuralError) ?? "Knowledge extraction failed after repair attempts.",
                            jobCts.Token,
                            durationDeltaMs: FlushDurationDelta(),
                            errorCode: "KnowledgeExtractionFailed");
                        return;
                    }

                    var kgCommitLease = persistenceStore.NextLeaseTimestampFromProvider(currentLease);
                    var kgCommitted = await persistenceStore.TryCommitBatchProgressAndUsageAsync(
                        db,
                        job.Id,
                        currentLease,
                        kgCommitLease,
                        claimId,
                        completedDelta: batchCount,
                        promptDelta: aiResponse.PromptTokens,
                        completionDelta: aiResponse.CompletionTokens,
                        totalDelta: aiResponse.TotalTokens,
                        actualModel: aiResponse.ModelUsed,
                        jobCts.Token,
                        durationDeltaMs: FlushDurationDelta());

                    if (!kgCommitted)
                    {
                        logger.LogWarning("Job {JobId} lost worker lease during knowledge extraction commit (claimId={ClaimId}).", job.Id, claimId);
                        return;
                    }

                    currentLease = kgCommitLease;
                    completedItems += batchCount;
                    totalTokens = JobBatchPolicy.CheckedAddClamped(totalTokens, aiResponse.TotalTokens);

                    if (job.DocumentCollectionId.HasValue)
                    {
                        await knowledgePersistence.MergeAndSaveAsync(
                            db,
                            job.OwnerId,
                            job.WorkspaceId,
                            job.DocumentCollectionId.Value,
                            parsedEntities!,
                            parsedFacts!,
                            timeProvider.GetUtcNow().UtcDateTime,
                            jobCts.Token);
                    }

                    break;
                }
            }

            await persistenceStore.TryFinalizeJobAsync(
                db,
                job.Id,
                currentLease,
                claimId,
                totalItems,
                completedItems,
                errorMessage: null,
                jobCts.Token,
                durationDeltaMs: FlushDurationDelta(),
                errorCode: null);
        }
        catch (OperationCanceledException) when (deadlineCts.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
        {
            await persistenceStore.TryFencedFailJobAsync(
                db,
                job.Id,
                currentLease,
                claimId,
                $"Job exceeded maximum processing time budget of {runDuration.TotalMinutes:0.##} minutes.",
                CancellationToken.None,
                durationDeltaMs: FlushDurationDelta(),
                errorCode: "RunDeadlineExceeded");
        }
        catch (OperationCanceledException) when (jobCts.IsCancellationRequested || stoppingToken.IsCancellationRequested)
        {
            await persistenceStore.HandleCancellationCleanupAsync(
                db,
                job.Id,
                currentLease,
                claimId,
                durationDeltaMs: FlushDurationDelta());
        }
        catch (Exception ex)
        {
            var exInfo = SafeExceptionLogInfo.Inspect(ex);
            logger.LogError(
                "Unhandled exception in ProcessingJobExecutor for job {JobId} (exceptionType={ExceptionType}, innerType={InnerExceptionType}, sqlState={SqlState}).",
                job.Id, exInfo.ExceptionType, exInfo.InnerExceptionType, exInfo.SqlState);

            try
            {
                await persistenceStore.TryFencedFailJobAsync(
                    db,
                    job.Id,
                    currentLease,
                    claimId,
                    "An unexpected server error occurred while processing this job.",
                    CancellationToken.None,
                    durationDeltaMs: FlushDurationDelta(),
                    errorCode: "InternalError");
            }
            catch
            {
                // Best effort fence fail
            }
        }
    }

    private async Task ExecuteDocumentOcrLoopAsync(
        LogonexusDbContext db,
        IFileStorageService fileStorage,
        IImageOcrProvider imageOcrProvider,
        IAiUsageQuotaService quotaService,
        AiServiceOptions aiOptions,
        SystemAiCredentialResolution cred,
        ProcessingJob job,
        List<SourceFile> pendingFiles,
        Guid claimId,
        DateTime currentLease,
        DateTime runStartUtc,
        TimeSpan runDuration,
        Func<TimeSpan, CancellationToken, Task> delayAsync,
        Func<int, TimeSpan>? jitterProvider,
        Func<long> flushDurationDelta,
        CancellationToken ct)
    {
        var totalItems = pendingFiles.Count;
        var completedItems = 0;
        var totalTokens = job.TotalTokens;
        var requestCount = job.RequestCount;
        var docLanguageHint = (string?)null;

        foreach (var pendingFile in pendingFiles)
        {
            ct.ThrowIfCancellationRequested();

            var remainingRunTime = runDuration - (timeProvider.GetUtcNow().UtcDateTime - runStartUtc);
            var loopDecision = JobBatchPolicy.EvaluateLoopBoundary(
                remainingRunTime,
                runDuration,
                requestCount,
                job.MaxRequests,
                totalTokens,
                job.MaxTotalTokens);
            if (loopDecision.Kind != PreDispatchStopDecisionKind.Proceed)
            {
                await persistenceStore.TryFencedFailJobAsync(
                    db, job.Id, currentLease, claimId,
                    loopDecision.ErrorMessage!,
                    ct,
                    durationDeltaMs: flushDurationDelta(),
                    errorCode: loopDecision.ErrorCode);
                return;
            }

            if (string.IsNullOrWhiteSpace(pendingFile.StorageKey))
            {
                await MarkSourceFileOcrFailedAsync(db, pendingFile.Id, job.DocumentCollectionId, ct);
                await persistenceStore.TryFencedFailJobAsync(
                    db, job.Id, currentLease, claimId,
                    $"Source file '{pendingFile.DisplayName}' has no stored binary key for OCR.",
                    ct,
                    durationDeltaMs: flushDurationDelta(),
                    errorCode: "SourceFileMissing");
                return;
            }

            byte[] fileBytes;
            await using (var storedStream = await fileStorage.OpenReadAsync(pendingFile.StorageKey, ct))
            {
                if (storedStream is null)
                {
                    await MarkSourceFileOcrFailedAsync(db, pendingFile.Id, job.DocumentCollectionId, ct);
                    await persistenceStore.TryFencedFailJobAsync(
                        db, job.Id, currentLease, claimId,
                        $"Stored binary file for '{pendingFile.DisplayName}' is missing from storage.",
                        ct,
                        durationDeltaMs: flushDurationDelta(),
                        errorCode: "SourceFileMissing");
                    return;
                }

                using var ms = new MemoryStream();
                await storedStream.CopyToAsync(ms, ct);
                fileBytes = ms.ToArray();
            }

            var estimatedTokens = Math.Clamp((int)(fileBytes.LongLength / 64) + 256, 256, 4096);
            var transientAttempts = 0;
            var firstReservationUsed = true;
            ImageOcrResult? ocrResult = null;

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                var turnRemaining = runDuration - (timeProvider.GetUtcNow().UtcDateTime - runStartUtc);
                var preDispatch = JobBatchPolicy.EvaluatePreDispatch(
                    turnRemaining,
                    runDuration,
                    requestCount,
                    job.MaxRequests,
                    totalTokens,
                    job.MaxTotalTokens,
                    estimatedTokens);

                if (preDispatch.Kind != PreDispatchStopDecisionKind.Proceed)
                {
                    await persistenceStore.TryFencedFailJobAsync(
                        db, job.Id, currentLease, claimId,
                        preDispatch.ErrorMessage!,
                        ct,
                        durationDeltaMs: flushDurationDelta(),
                        errorCode: preDispatch.ErrorCode);
                    return;
                }

                var quotaReservation = await quotaService.TryReserveForRequestAsync(
                    job.OwnerId,
                    checkActiveJobCap: false,
                    estimatedTokens: estimatedTokens,
                    workspaceId: job.WorkspaceId,
                    ct);
                if (!quotaReservation.Allowed)
                {
                    await persistenceStore.TryFencedFailJobAsync(
                        db, job.Id, currentLease, claimId,
                        quotaReservation.ErrorMessage ?? "Daily AI usage quota exceeded.",
                        ct,
                        durationDeltaMs: flushDurationDelta(),
                        errorCode: quotaReservation.ErrorCode ?? "DailyQuotaExceeded");
                    return;
                }

                var dispatchLease = persistenceStore.NextLeaseTimestampFromProvider(currentLease);
                var marked = await persistenceStore.TryMarkDispatchAndIncrementCountersAsync(
                    db,
                    job.Id,
                    currentLease,
                    dispatchLease,
                    claimId,
                    incrementRepairCounter: false,
                    incrementTransientCounter: transientAttempts > 0,
                    ct);

                if (!marked)
                {
                    logger.LogWarning("Job {JobId} lost worker lease during OCR dispatch mark (claimId={ClaimId}).", job.Id, claimId);
                    return;
                }

                currentLease = dispatchLease;
                requestCount++;

                try
                {
                    var ocrRequest = new ImageOcrRequest(
                        fileBytes,
                        pendingFile.MimeType,
                        pendingFile.OriginalFileName,
                        docLanguageHint,
                        cred.Model);
                    ocrResult = await imageOcrProvider.ExtractTextAsync(ocrRequest, ct);

                    await quotaService.RecordUsageAsync(
                        new AiUsageRecordRequest(
                            UserId: job.OwnerId,
                            JobId: job.Id,
                            OperationType: job.JobType.ToString(),
                            Provider: cred.Provider,
                            Model: ocrResult.ModelUsed,
                            PromptTokens: ocrResult.PromptTokens,
                            CompletionTokens: ocrResult.CompletionTokens,
                            TotalTokens: ocrResult.TotalTokens,
                            Success: true,
                            RequestAlreadyReserved: firstReservationUsed,
                            WorkspaceId: job.WorkspaceId),
                        ct);
                    firstReservationUsed = false;
                    break;
                }
                catch (AiProviderError ex)
                {
                    var auditErrCode = ex.ErrorCode == AiErrorCode.InvalidApiKey ? "AiProviderUnavailable" : ex.ErrorCode.ToString();
                    await quotaService.RecordUsageAsync(
                        new AiUsageRecordRequest(
                            UserId: job.OwnerId,
                            JobId: job.Id,
                            OperationType: job.JobType.ToString(),
                            Provider: cred.Provider,
                            Model: ex.ModelUsed ?? cred.Model,
                            PromptTokens: ex.PromptTokens,
                            CompletionTokens: ex.CompletionTokens,
                            TotalTokens: ex.TotalTokens,
                            Success: false,
                            ErrorCode: auditErrCode,
                            RequestAlreadyReserved: firstReservationUsed,
                            WorkspaceId: job.WorkspaceId),
                        ct);
                    firstReservationUsed = false;

                    if (ex.TotalTokens > 0 || ex.PromptTokens > 0 || ex.CompletionTokens > 0)
                    {
                        var usageLease = persistenceStore.NextLeaseTimestampFromProvider(currentLease);
                        var usageCommitted = await persistenceStore.TryCommitTransientUsageOnlyAsync(
                            db, job.Id, currentLease, usageLease, claimId,
                            ex.PromptTokens, ex.CompletionTokens, ex.TotalTokens, ex.ModelUsed,
                            ct, durationDeltaMs: flushDurationDelta());
                        if (!usageCommitted) return;
                        currentLease = usageLease;
                        totalTokens = JobBatchPolicy.CheckedAddClamped(totalTokens, ex.TotalTokens);
                    }

                    var remAfterErr = runDuration - (timeProvider.GetUtcNow().UtcDateTime - runStartUtc);
                    var retryDecision = requestCount < job.MaxRequests
                        ? AiRetryPolicy.EvaluateTransientRetry(ex.ErrorCode, ex.RetryAfter, transientAttempts, remAfterErr, jitterProvider)
                        : new TransientRetryDecision(false, TimeSpan.Zero, "Job request budget exhausted.");

                    if (!retryDecision.ShouldRetry)
                    {
                        await MarkSourceFileOcrFailedAsync(db, pendingFile.Id, job.DocumentCollectionId, ct);
                        var safeMsg = JobBatchPolicy.SanitizeErrorMessage(ex.Message);
                        await persistenceStore.TryFencedFailJobAsync(
                            db, job.Id, currentLease, claimId,
                            safeMsg,
                            ct,
                            durationDeltaMs: flushDurationDelta(),
                            errorCode: auditErrCode);
                        return;
                    }

                    await delayAsync(retryDecision.Delay, ct);
                    transientAttempts++;
                }
            }

            if (ocrResult is null)
            {
                return;
            }

            var (normalizedText, paragraphs) = DocumentFileFormats.NormalizeExtractedBlocks([ocrResult.ExtractedText]);
            if (paragraphs.Count == 0)
            {
                if (ocrResult.TotalTokens > 0 || ocrResult.PromptTokens > 0 || ocrResult.CompletionTokens > 0)
                {
                    var usageLease = persistenceStore.NextLeaseTimestampFromProvider(currentLease);
                    var usageCommitted = await persistenceStore.TryCommitTransientUsageOnlyAsync(
                        db, job.Id, currentLease, usageLease, claimId,
                        ocrResult.PromptTokens, ocrResult.CompletionTokens, ocrResult.TotalTokens, ocrResult.ModelUsed,
                        ct, durationDeltaMs: flushDurationDelta());
                    if (!usageCommitted) return;
                    currentLease = usageLease;
                }

                await MarkSourceFileOcrFailedAsync(db, pendingFile.Id, job.DocumentCollectionId, ct);
                await persistenceStore.TryFencedFailJobAsync(
                    db, job.Id, currentLease, claimId,
                    $"OCR returned empty text for source file '{pendingFile.DisplayName}'.",
                    ct,
                    durationDeltaMs: flushDurationDelta(),
                    errorCode: "OcrEmptyOutput");
                return;
            }

            var commitLease = persistenceStore.NextLeaseTimestampFromProvider(currentLease);
            var committed = await persistenceStore.TryCommitBatchProgressAndUsageAsync(
                db,
                job.Id,
                currentLease,
                commitLease,
                claimId,
                completedDelta: 1,
                promptDelta: ocrResult.PromptTokens,
                completionDelta: ocrResult.CompletionTokens,
                totalDelta: ocrResult.TotalTokens,
                actualModel: ocrResult.ModelUsed,
                ct,
                durationDeltaMs: flushDurationDelta());

            if (!committed)
            {
                logger.LogWarning("Job {JobId} lost worker lease during OCR progress commit (claimId={ClaimId}).", job.Id, claimId);
                return;
            }

            currentLease = commitLease;
            completedItems++;
            totalTokens = JobBatchPolicy.CheckedAddClamped(totalTokens, ocrResult.TotalTokens);

            if (job.DocumentCollectionId.HasValue)
            {
                await CommitOcrResultAndRebuildCollectionAsync(
                    db,
                    job.Id,
                    claimId,
                    job.DocumentCollectionId.Value,
                    pendingFile.Id,
                    normalizedText,
                    timeProvider.GetUtcNow().UtcDateTime,
                    ct);
            }
        }

        await persistenceStore.TryFinalizeJobAsync(
            db,
            job.Id,
            currentLease,
            claimId,
            totalItems,
            completedItems,
            errorMessage: null,
            ct,
            durationDeltaMs: flushDurationDelta(),
            errorCode: null);
    }

    private static async Task MarkSourceFileOcrFailedAsync(
        LogonexusDbContext db,
        Guid sourceFileId,
        Guid? collectionId,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var file = await db.SourceFiles.FirstOrDefaultAsync(f => f.Id == sourceFileId, ct);
        if (file is not null)
        {
            file.ExtractionStatus = SourceExtractionStatus.Failed;
            file.UpdatedAt = now;
        }

        if (collectionId.HasValue)
        {
            var doc = await db.DocumentCollections.FirstOrDefaultAsync(d => d.Id == collectionId.Value, ct);
            if (doc is not null)
            {
                var hasExtracted = await db.SourceFiles
                    .AsNoTracking()
                    .AnyAsync(f => f.DocumentCollectionId == collectionId.Value && f.Id != sourceFileId && f.ExtractionStatus == SourceExtractionStatus.Extracted, ct);
                doc.ProcessingStatus = hasExtracted
                    ? DocumentProcessingStatus.PartiallyFailed
                    : DocumentProcessingStatus.Failed;
                doc.UpdatedAt = now;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private static async Task CommitOcrResultAndRebuildCollectionAsync(
        LogonexusDbContext db,
        Guid jobId,
        Guid claimId,
        Guid collectionId,
        Guid sourceFileId,
        string normalizedText,
        DateTime utcNow,
        CancellationToken ct)
    {
        await using var tx = await DatabaseTransactionHelper.BeginTransactionIfRelationalAsync(db, ct);

        var doc = await db.DocumentCollections
            .FirstOrDefaultAsync(d => d.Id == collectionId, ct);
        if (doc is null) return;

        var files = await db.SourceFiles
            .Where(f => f.DocumentCollectionId == collectionId)
            .OrderBy(f => f.SortOrder)
            .ToListAsync(ct);

        var target = files.FirstOrDefault(f => f.Id == sourceFileId);
        if (target is not null)
        {
            target.NormalizedContent = normalizedText;
            target.CharLength = normalizedText.Length;
            target.ContentHash = SourceManifestHasher.ComputeContentHash(normalizedText);
            target.ExtractionStatus = SourceExtractionStatus.Extracted;
            target.UpdatedAt = utcNow;
        }

        var rebuilt = MultiFileDocumentAssembler.RebuildCollectionChunksAndSpans(collectionId, files);

        var existingSpans = await db.SegmentSourceSpans
            .Where(s => s.DocumentCollectionId == collectionId)
            .ToListAsync(ct);
        if (existingSpans.Count > 0)
        {
            db.SegmentSourceSpans.RemoveRange(existingSpans);
        }

        var existingChunks = await db.DocumentChunks
            .Where(c => c.DocumentCollectionId == collectionId)
            .ToListAsync(ct);
        if (existingChunks.Count > 0)
        {
            db.DocumentChunks.RemoveRange(existingChunks);
        }

        await db.SaveChangesAsync(ct);

        db.DocumentChunks.AddRange(rebuilt.Chunks);
        db.SegmentSourceSpans.AddRange(rebuilt.SourceSpans);

        doc.CombinedRawContent = rebuilt.CombinedRawContent;
        doc.SourceManifestHash = rebuilt.SourceManifestHash;
        doc.IsSourceLocked = true;
        doc.IsSourceMappingComplete = true;
        doc.ProcessingStatus = files.Any(f => f.ExtractionStatus == SourceExtractionStatus.PendingOcr)
            ? DocumentProcessingStatus.Processing
            : files.Any(f => f.ExtractionStatus == SourceExtractionStatus.Failed)
                ? DocumentProcessingStatus.PartiallyFailed
                : DocumentProcessingStatus.Ready;
        doc.UpdatedAt = utcNow;

        await db.SaveChangesAsync(ct);

        // Sync active ProcessingJob snapshot without disturbing UpdatedAt / ActiveClaimId lease token.
        var trackedJob = await db.ProcessingJobs.FirstOrDefaultAsync(j => j.Id == jobId && j.ActiveClaimId == claimId, ct);
        if (trackedJob is not null)
        {
            trackedJob.SourceManifestHash = doc.SourceManifestHash;
            await db.SaveChangesAsync(ct);
        }

        if (tx is not null)
        {
            await tx.CommitAsync(ct);
        }
    }

    private sealed record IndexTargetItem(bool IsNote, Guid Id, string Text);

    private async Task ExecuteIndexEmbeddingsLoopAsync(
        LogonexusDbContext db,
        IEmbeddingProviderFactory embeddingProviderFactory,
        IAiUsageQuotaService quotaService,
        SystemAiCredentialResolution cred,
        ProcessingJob job,
        Guid claimId,
        DateTime currentLease,
        DateTime runStartUtc,
        TimeSpan runDuration,
        Func<TimeSpan, CancellationToken, Task> delayAsync,
        Func<int, TimeSpan>? jitterProvider,
        Func<long> flushDurationDelta,
        CancellationToken ct)
    {
        IEmbeddingProvider embeddingProvider;
        try
        {
            embeddingProvider = embeddingProviderFactory.GetActiveEmbeddingProvider();
        }
        catch (AiProviderError ex)
        {
            await persistenceStore.TryFencedFailJobAsync(
                db, job.Id, currentLease, claimId,
                JobBatchPolicy.SanitizeErrorMessage(ex.Message),
                ct,
                durationDeltaMs: flushDurationDelta(),
                errorCode: ex.ErrorCode == AiErrorCode.InvalidApiKey ? "AiProviderUnavailable" : ex.ErrorCode.ToString());
            return;
        }

        var targets = await LoadIndexTargetsAsync(db, job, ct);
        var totalItems = targets.Count;
        var completedItems = Math.Clamp(job.CompletedItems, 0, totalItems);
        var totalTokens = job.TotalTokens;
        var requestCount = job.RequestCount;
        var embModel = !string.IsNullOrWhiteSpace(job.Model)
            ? job.Model
            : embeddingProviderFactory.ResolveActiveEmbeddingModel(cred.Provider);

        while (completedItems < totalItems)
        {
            ct.ThrowIfCancellationRequested();

            var remainingRunTime = runDuration - (timeProvider.GetUtcNow().UtcDateTime - runStartUtc);
            var loopDecision = JobBatchPolicy.EvaluateLoopBoundary(
                remainingRunTime,
                runDuration,
                requestCount,
                job.MaxRequests,
                totalTokens,
                job.MaxTotalTokens);
            if (loopDecision.Kind != PreDispatchStopDecisionKind.Proceed)
            {
                await persistenceStore.TryFencedFailJobAsync(
                    db, job.Id, currentLease, claimId,
                    loopDecision.ErrorMessage!,
                    ct,
                    durationDeltaMs: flushDurationDelta(),
                    errorCode: loopDecision.ErrorCode);
                return;
            }

            var batch = SelectNextEmbeddingBatch(targets, completedItems);
            var batchCount = batch.Count;
            var batchChars = batch.Sum(b => b.Text.Length);
            var estimatedTokens = Math.Max(32, batchChars / 3);

            var transientAttempts = 0;
            var firstReservationUsed = true;
            EmbeddingResponse? embResponse = null;

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                var turnRemaining = runDuration - (timeProvider.GetUtcNow().UtcDateTime - runStartUtc);
                var preDispatch = JobBatchPolicy.EvaluatePreDispatch(
                    turnRemaining,
                    runDuration,
                    requestCount,
                    job.MaxRequests,
                    totalTokens,
                    job.MaxTotalTokens,
                    estimatedTokens);
                if (preDispatch.Kind != PreDispatchStopDecisionKind.Proceed)
                {
                    await persistenceStore.TryFencedFailJobAsync(
                        db, job.Id, currentLease, claimId,
                        preDispatch.ErrorMessage!,
                        ct,
                        durationDeltaMs: flushDurationDelta(),
                        errorCode: preDispatch.ErrorCode);
                    return;
                }

                var quotaReservation = await quotaService.TryReserveForRequestAsync(
                    job.OwnerId,
                    checkActiveJobCap: false,
                    estimatedTokens: estimatedTokens,
                    workspaceId: job.WorkspaceId,
                    ct);
                if (!quotaReservation.Allowed)
                {
                    await persistenceStore.TryFencedFailJobAsync(
                        db, job.Id, currentLease, claimId,
                        quotaReservation.ErrorMessage ?? "Daily AI usage quota exceeded.",
                        ct,
                        durationDeltaMs: flushDurationDelta(),
                        errorCode: quotaReservation.ErrorCode ?? "DailyQuotaExceeded");
                    return;
                }

                var dispatchLease = persistenceStore.NextLeaseTimestampFromProvider(currentLease);
                var marked = await persistenceStore.TryMarkDispatchAndIncrementCountersAsync(
                    db, job.Id, currentLease, dispatchLease, claimId,
                    incrementRepairCounter: false,
                    incrementTransientCounter: transientAttempts > 0,
                    ct);

                if (!marked)
                {
                    logger.LogWarning("Job {JobId} lost worker lease during embedding dispatch mark (claimId={ClaimId}).", job.Id, claimId);
                    return;
                }

                currentLease = dispatchLease;
                requestCount++;

                try
                {
                    var inputs = batch.Select(b => b.Text).ToList();
                    embResponse = await embeddingProvider.EmbedAsync(new EmbeddingRequest(embModel, inputs), ct);
                    if (embResponse.Embeddings.Count != batchCount)
                    {
                        throw new AiProviderError(AiErrorCode.Unknown, "Embedding provider returned mismatched vector count.");
                    }

                    await quotaService.RecordUsageAsync(
                        new AiUsageRecordRequest(
                            UserId: job.OwnerId,
                            JobId: job.Id,
                            OperationType: job.JobType.ToString(),
                            Provider: cred.Provider,
                            Model: embResponse.ModelUsed,
                            PromptTokens: embResponse.TotalTokens,
                            CompletionTokens: 0,
                            TotalTokens: embResponse.TotalTokens,
                            Success: true,
                            RequestAlreadyReserved: firstReservationUsed,
                            WorkspaceId: job.WorkspaceId),
                        ct);
                    firstReservationUsed = false;
                    break;
                }
                catch (AiProviderError ex)
                {
                    var auditErrCode = ex.ErrorCode == AiErrorCode.InvalidApiKey ? "AiProviderUnavailable" : ex.ErrorCode.ToString();
                    await quotaService.RecordUsageAsync(
                        new AiUsageRecordRequest(
                            UserId: job.OwnerId,
                            JobId: job.Id,
                            OperationType: job.JobType.ToString(),
                            Provider: cred.Provider,
                            Model: ex.ModelUsed ?? embModel,
                            PromptTokens: ex.PromptTokens,
                            CompletionTokens: 0,
                            TotalTokens: ex.TotalTokens,
                            Success: false,
                            ErrorCode: auditErrCode,
                            RequestAlreadyReserved: firstReservationUsed,
                            WorkspaceId: job.WorkspaceId),
                        ct);
                    firstReservationUsed = false;

                    var remAfterErr = runDuration - (timeProvider.GetUtcNow().UtcDateTime - runStartUtc);
                    var retryDecision = requestCount < job.MaxRequests
                        ? AiRetryPolicy.EvaluateTransientRetry(ex.ErrorCode, ex.RetryAfter, transientAttempts, remAfterErr, jitterProvider)
                        : new TransientRetryDecision(false, TimeSpan.Zero, "Job request budget exhausted.");

                    if (!retryDecision.ShouldRetry)
                    {
                        var safeMsg = JobBatchPolicy.SanitizeErrorMessage(ex.Message);
                        await persistenceStore.TryFencedFailJobAsync(
                            db, job.Id, currentLease, claimId,
                            safeMsg,
                            ct,
                            durationDeltaMs: flushDurationDelta(),
                            errorCode: auditErrCode);
                        return;
                    }

                    await delayAsync(retryDecision.Delay, ct);
                    transientAttempts++;
                }
            }

            if (embResponse is null)
            {
                return;
            }

            var commitLease = persistenceStore.NextLeaseTimestampFromProvider(currentLease);
            var committed = await persistenceStore.TryCommitBatchProgressAndUsageAsync(
                db,
                job.Id,
                currentLease,
                commitLease,
                claimId,
                completedDelta: batchCount,
                promptDelta: embResponse.TotalTokens,
                completionDelta: 0,
                totalDelta: embResponse.TotalTokens,
                actualModel: embResponse.ModelUsed,
                ct,
                durationDeltaMs: flushDurationDelta());

            if (!committed)
            {
                logger.LogWarning("Job {JobId} lost worker lease during embedding commit (claimId={ClaimId}).", job.Id, claimId);
                return;
            }

            currentLease = commitLease;
            completedItems += batchCount;
            totalTokens = JobBatchPolicy.CheckedAddClamped(totalTokens, embResponse.TotalTokens);

            await SaveEmbeddingVectorsAsync(
                db,
                batch,
                embResponse.Embeddings,
                embResponse.ModelUsed,
                timeProvider.GetUtcNow().UtcDateTime,
                ct);
        }

        await persistenceStore.TryFinalizeJobAsync(
            db,
            job.Id,
            currentLease,
            claimId,
            totalItems,
            completedItems,
            errorMessage: null,
            ct,
            durationDeltaMs: flushDurationDelta(),
            errorCode: null);
    }

    private static async Task<List<IndexTargetItem>> LoadIndexTargetsAsync(
        LogonexusDbContext db,
        ProcessingJob job,
        CancellationToken ct)
    {
        if (job.DocumentCollectionId.HasValue)
        {
            return await db.DocumentChunks
                .AsNoTracking()
                .Where(c => c.DocumentCollectionId == job.DocumentCollectionId.Value)
                .OrderBy(c => c.Order)
                .Select(c => new IndexTargetItem(false, c.Id, c.Content))
                .ToListAsync(ct);
        }

        var unindexedChunks = await db.DocumentChunks
            .AsNoTracking()
            .Where(c => c.DocumentCollection!.WorkspaceId == job.WorkspaceId
                && c.Embedding == null)
            .OrderBy(c => c.DocumentCollectionId)
            .ThenBy(c => c.Order)
            .Select(c => new IndexTargetItem(false, c.Id, c.Content))
            .ToListAsync(ct);

        var unindexedNotes = await db.Notes
            .AsNoTracking()
            .Where(n => n.WorkspaceId == job.WorkspaceId
                && n.Embedding == null)
            .OrderBy(n => n.Id)
            .Select(n => new IndexTargetItem(true, n.Id, n.Title + "\n\n" + n.Content))
            .ToListAsync(ct);

        if (unindexedChunks.Count + unindexedNotes.Count > 0)
        {
            unindexedChunks.AddRange(unindexedNotes);
            return unindexedChunks;
        }

        var allChunks = await db.DocumentChunks
            .AsNoTracking()
            .Where(c => c.DocumentCollection!.WorkspaceId == job.WorkspaceId)
            .OrderBy(c => c.DocumentCollectionId)
            .ThenBy(c => c.Order)
            .Select(c => new IndexTargetItem(false, c.Id, c.Content))
            .ToListAsync(ct);

        var allNotes = await db.Notes
            .AsNoTracking()
            .Where(n => n.WorkspaceId == job.WorkspaceId)
            .OrderBy(n => n.Id)
            .Select(n => new IndexTargetItem(true, n.Id, n.Title + "\n\n" + n.Content))
            .ToListAsync(ct);

        allChunks.AddRange(allNotes);
        return allChunks;
    }

    private static List<IndexTargetItem> SelectNextEmbeddingBatch(List<IndexTargetItem> targets, int startIndex)
    {
        var batch = new List<IndexTargetItem>(JobBatchPolicy.MaxBatchSize);
        var chars = 0;
        for (var i = startIndex; i < targets.Count && batch.Count < JobBatchPolicy.MaxBatchSize; i++)
        {
            var item = targets[i];
            if (batch.Count > 0 && chars + item.Text.Length > JobBatchPolicy.MaxBatchChars)
            {
                break;
            }
            batch.Add(item);
            chars += item.Text.Length;
        }
        return batch;
    }

    private static async Task SaveEmbeddingVectorsAsync(
        LogonexusDbContext db,
        IReadOnlyList<IndexTargetItem> batch,
        IReadOnlyList<float[]> vectors,
        string modelUsed,
        DateTime utcNow,
        CancellationToken ct)
    {
        var chunkIds = batch.Where(b => !b.IsNote).Select(b => b.Id).ToList();
        var noteIds = batch.Where(b => b.IsNote).Select(b => b.Id).ToList();

        var chunksById = chunkIds.Count > 0
            ? await db.DocumentChunks.Where(c => chunkIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct)
            : new Dictionary<Guid, DocumentChunk>();

        var notesById = noteIds.Count > 0
            ? await db.Notes.Where(n => noteIds.Contains(n.Id)).ToDictionaryAsync(n => n.Id, ct)
            : new Dictionary<Guid, Note>();

        for (var i = 0; i < batch.Count; i++)
        {
            var item = batch[i];
            var vec = (float[])vectors[i].Clone();
            if (item.IsNote && notesById.TryGetValue(item.Id, out var note))
            {
                note.Embedding = vec;
                note.EmbeddingModel = modelUsed;
                note.EmbeddingUpdatedAt = utcNow;
            }
            else if (!item.IsNote && chunksById.TryGetValue(item.Id, out var chunk))
            {
                chunk.Embedding = vec;
                chunk.EmbeddingModel = modelUsed;
                chunk.EmbeddingUpdatedAt = utcNow;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private static List<DocumentChunk> SelectNextChunkBatch(List<DocumentChunk> allChunks, int startIndex)
    {
        var batch = new List<DocumentChunk>(JobBatchPolicy.MaxBatchSize);
        var chars = 0;
        for (var i = startIndex; i < allChunks.Count && batch.Count < JobBatchPolicy.MaxBatchSize; i++)
        {
            var chunk = allChunks[i];
            if (batch.Count > 0 && chars + chunk.Content.Length > JobBatchPolicy.MaxBatchChars)
            {
                break;
            }
            batch.Add(chunk);
            chars += chunk.Content.Length;
        }
        return batch;
    }

    private static AiRequest BuildAiRequest(
        ProcessingJob job,
        string model,
        IReadOnlyList<DocumentChunk> batchChunks,
        int maxOutputTokens,
        double temperature)
    {
        if (job.JobType == ProcessingJobType.KnowledgeExtract && batchChunks.Count > 0)
        {
            var inputs = batchChunks
                .Select(c => new SourceChunkInput(c.Id, c.StableId, c.Order, c.Content))
                .ToList();
            var (sysPrompt, usrPrompt) = KnowledgeExtractor.BuildPrompt(inputs);
            return new AiRequest(model, sysPrompt, usrPrompt, maxOutputTokens, temperature);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"JobType: {job.JobType}");
        foreach (var chunk in batchChunks)
        {
            sb.AppendLine($"[CHUNK:{chunk.Order} | ID:{chunk.StableId}] {chunk.Content}");
        }

        return new AiRequest(
            Model: model,
            SystemPrompt: "Process the provided workspace document chunks concisely and accurately.",
            UserPrompt: sb.ToString().TrimEnd(),
            MaxTokens: maxOutputTokens,
            Temperature: temperature);
    }
}
