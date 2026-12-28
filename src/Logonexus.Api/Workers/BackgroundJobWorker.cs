using Logonexus.Api.Application.Common;
using Logonexus.Api.Application.Jobs;
using Logonexus.Api.Data;
using Logonexus.Api.Services;
using Logonexus.Core.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;

namespace Logonexus.Api.Workers;

/// <summary>
/// Thin BackgroundService host managing bounded concurrent ProcessingJob polling, fairness scheduling, and graceful drain on shutdown (ADR-005).
/// </summary>
public sealed class BackgroundJobWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<BackgroundJobWorker> _logger;
    private readonly string _workerInstanceId;
    private readonly ProcessingJobExecutor _executor;
    private readonly BackgroundWorkerRuntimeOptions _runtimeOptions;
    private readonly ConcurrencySlotScheduler _scheduler;
    private readonly TimeProvider _timeProvider;

    internal ConcurrencySlotScheduler Scheduler => _scheduler;
    internal Func<TimeSpan, CancellationToken, Task>? DelayAsync { get; set; }
    internal Func<int, TimeSpan>? JitterProvider { get; set; }

    public BackgroundJobWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<BackgroundJobWorker> logger,
        IJobCancellationRegistry cancellationRegistry)
        : this(scopeFactory, logger, cancellationRegistry, "default")
    {
    }

    internal BackgroundJobWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<BackgroundJobWorker> logger,
        IJobCancellationRegistry cancellationRegistry,
        string workerInstanceId)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentNullException.ThrowIfNull(cancellationRegistry);
        _workerInstanceId = string.IsNullOrWhiteSpace(workerInstanceId) ? "default" : workerInstanceId;

        using var tmpScope = _scopeFactory.CreateScope();
        var sp = tmpScope.ServiceProvider;
        var loggerFactory = sp.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
        _timeProvider = sp.GetService<TimeProvider>() ?? TimeProvider.System;
        _runtimeOptions = sp.GetService<BackgroundWorkerRuntimeOptions>() ?? new BackgroundWorkerRuntimeOptions();
        _scheduler = sp.GetService<ConcurrencySlotScheduler>()
            ?? new ConcurrencySlotScheduler(
                new BackgroundWorkerConcurrencyOptions(),
                sp.GetService<ICandidateJobQuerySource>());

        var persistenceStore = sp.GetService<JobPersistenceStore>();
        if (persistenceStore is null)
        {
            var faultHook = sp.GetService<IJobTransitionFaultHook>() ?? new NoOpJobTransitionFaultHook();
            var relBackend = new RelationalJobFenceBackend(cancellationRegistry, faultHook);
            var inMemBackend = new InMemoryJobFenceBackend(_scopeFactory, new InMemoryJobFenceGate(), cancellationRegistry, faultHook);
            persistenceStore = new JobPersistenceStore(
                new JobFenceBackendResolver(relBackend, inMemBackend),
                _timeProvider);
        }

        _executor = sp.GetService<ProcessingJobExecutor>()
            ?? new ProcessingJobExecutor(
                _scopeFactory,
                cancellationRegistry,
                persistenceStore,
                sp.GetService<IActiveJobClaimRegistry>() ?? new ActiveJobClaimRegistry(),
                sp.GetService<IJobExecutionObserver>() ?? new NoOpJobExecutionObserver(),
                _runtimeOptions,
                _timeProvider,
                loggerFactory.CreateLogger<ProcessingJobExecutor>());
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "BackgroundJobWorker started (maxJobs={MaxJobs}, perOwner={PerOwner}, perProvider={PerProvider}).",
            _scheduler.Options.MaxConcurrentJobs,
            _scheduler.Options.MaxConcurrentJobsPerOwner,
            _scheduler.Options.MaxConcurrentJobsPerProvider);

        try
        {
            await RunJobProcessingLoopAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal graceful host shutdown
        }

        _logger.LogInformation("BackgroundJobWorker stopped.");
    }

    private async Task RunJobProcessingLoopAsync(CancellationToken stoppingToken)
    {
        var activeTasks = new Dictionary<Guid, Task<bool>>();
        var consecutiveUnclaimedSpins = 0;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var (reapedCount, claimedFalseCount) = await ReapCompletedTasksAsync(activeTasks);
                    if (reapedCount > 0 && claimedFalseCount == reapedCount)
                    {
                        consecutiveUnclaimedSpins++;
                    }
                    else if (reapedCount > 0)
                    {
                        consecutiveUnclaimedSpins = 0;
                    }

                    var reservations = await _scheduler.ReserveEligibleCandidatesAsync(
                        _scopeFactory,
                        _timeProvider,
                        stoppingToken);

                    LaunchReservedTasks(reservations, stoppingToken, (jobId, task) => activeTasks[jobId] = task);

                    if (activeTasks.Count == 0)
                    {
                        await Task.Delay(_runtimeOptions.IdlePollDelay, stoppingToken);
                        continue;
                    }

                    if (activeTasks.Values.Any(t => t.IsCompleted))
                    {
                        if (consecutiveUnclaimedSpins >= 3)
                        {
                            await Task.Delay(TimeSpan.FromMilliseconds(25), stoppingToken);
                        }
                        continue;
                    }

                    using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    var delayTask = Task.Delay(_runtimeOptions.IdlePollDelay, delayCts.Token);
                    await Task.WhenAny(activeTasks.Values.Append(delayTask));
                    await delayCts.CancelAsync();
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    var exInfo = SafeExceptionLogInfo.Inspect(ex);
                    _logger.LogError(
                        "Unexpected error in BackgroundJobWorker loop (exceptionType={ExceptionType}, innerType={InnerExceptionType}, sqlState={SqlState}).",
                        exInfo.ExceptionType, exInfo.InnerExceptionType, exInfo.SqlState);
                    try
                    {
                        await Task.Delay(_runtimeOptions.ErrorBackoffDelay, stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                }
            }
        }
        finally
        {
            await DrainActiveTasksAsync(activeTasks, stoppingToken);
        }
    }

    private static async Task<(int ReapedCount, int ClaimedFalseCount)> ReapCompletedTasksAsync(
        Dictionary<Guid, Task<bool>> activeTasks)
    {
        List<Guid>? completedIds = null;
        foreach (var kv in activeTasks)
        {
            if (kv.Value.IsCompleted)
            {
                (completedIds ??= new List<Guid>()).Add(kv.Key);
            }
        }

        if (completedIds is null)
        {
            return (0, 0);
        }

        var claimedFalse = 0;
        foreach (var jobId in completedIds)
        {
            var task = activeTasks[jobId];
            activeTasks.Remove(jobId);
            try
            {
                if (!await task)
                {
                    claimedFalse++;
                }
            }
            catch
            {
                // Observed inside RunSingleReservedJobAsync
            }
        }

        return (completedIds.Count, claimedFalse);
    }

    private void LaunchReservedTasks(
        IReadOnlyList<SlotReservation> reservations,
        CancellationToken stoppingToken,
        Action<Guid, Task<bool>> onLaunched)
    {
        for (var i = 0; i < reservations.Count; i++)
        {
            var reservation = reservations[i];
            try
            {
                var task = RunSingleReservedJobAsync(reservation, stoppingToken);
                onLaunched(reservation.JobId, task);
            }
            catch
            {
                for (var j = i; j < reservations.Count; j++)
                {
                    _scheduler.ReleaseSlot(reservations[j].JobId);
                }
                throw;
            }
        }
    }

    private async Task<bool> RunSingleReservedJobAsync(SlotReservation reservation, CancellationToken stoppingToken)
    {
        try
        {
            return await _executor.TryClaimAndExecuteCandidateAsync(
                reservation.JobId,
                reservation.StaleThreshold,
                _workerInstanceId,
                BuildExecOptions(),
                stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return true;
        }
        catch (Exception ex)
        {
            var exInfo = SafeExceptionLogInfo.Inspect(ex);
            _logger.LogError(
                "Reserved background job execution failed (jobId={JobId}, exceptionType={ExceptionType}, innerType={InnerExceptionType}, sqlState={SqlState}).",
                reservation.JobId, exInfo.ExceptionType, exInfo.InnerExceptionType, exInfo.SqlState);
            return true;
        }
        finally
        {
            _scheduler.ReleaseSlot(reservation.JobId);
        }
    }

    private async Task DrainActiveTasksAsync(Dictionary<Guid, Task<bool>> activeTasks, CancellationToken stoppingToken)
    {
        if (activeTasks.Count == 0)
        {
            return;
        }

        try
        {
            await Task.WhenAll(activeTasks.Values);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            var exInfo = SafeExceptionLogInfo.Inspect(ex);
            _logger.LogWarning(
                "BackgroundJobWorker shutdown drain observed task fault (exceptionType={ExceptionType}, innerType={InnerExceptionType}, sqlState={SqlState}).",
                exInfo.ExceptionType, exInfo.InnerExceptionType, exInfo.SqlState);
        }
        finally
        {
            activeTasks.Clear();
        }
    }

    internal Task<bool> ProcessNextJobAsync(
        CancellationToken ct,
        TimeSpan? runDurationOverride = null,
        Func<Guid, Task>? onBeforeFinallyStatusQueryAsync = null)
        => _executor.TryExecuteNextJobAsync(
            _workerInstanceId,
            BuildExecOptions(runDurationOverride, onBeforeFinallyStatusQueryAsync),
            ct);

    private JobExecutionOptions? BuildExecOptions(
        TimeSpan? runDurationOverride = null,
        Func<Guid, Task>? onBeforeFinallyStatusQueryAsync = null)
    {
        if (DelayAsync is null
            && JitterProvider is null
            && !runDurationOverride.HasValue
            && onBeforeFinallyStatusQueryAsync is null)
        {
            return null;
        }

        return new JobExecutionOptions(
            DelayAsync: DelayAsync,
            JitterProvider: JitterProvider,
            RunDurationOverride: runDurationOverride,
            OnBeforeFinallyStatusQueryAsync: onBeforeFinallyStatusQueryAsync);
    }
}
