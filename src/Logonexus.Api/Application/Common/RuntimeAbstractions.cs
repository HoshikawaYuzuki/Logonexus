using System.Collections.Concurrent;
using Logonexus.Api.Application.Jobs;
using Logonexus.Api.Data;
using Microsoft.EntityFrameworkCore.Storage;

namespace Logonexus.Api.Application.Common;

internal interface IUploadTransactionHook
{
    Task OnBeforeCommitAsync(Guid documentCollectionId, CancellationToken ct) => Task.CompletedTask;

    Task CustomCommitAsync(
        Func<Task> defaultCommitAsync,
        IDbContextTransaction? tx,
        LogonexusDbContext db,
        Guid documentCollectionId,
        CancellationToken ct)
        => defaultCommitAsync();

    Task OnAfterCommitBeforeResponseAsync(Guid documentCollectionId, CancellationToken ct) => Task.CompletedTask;
}

internal sealed class NoOpUploadTransactionHook : IUploadTransactionHook;

internal sealed class DelegatingUploadTransactionHook : IUploadTransactionHook
{
    public Func<Guid, CancellationToken, Task>? OnBeforeCommitHandler { get; set; }
    public Func<IDbContextTransaction?, LogonexusDbContext, Guid, CancellationToken, Task>? CustomCommitHandler { get; set; }
    public Func<Guid, CancellationToken, Task>? OnAfterCommitBeforeResponseHandler { get; set; }

    public Task OnBeforeCommitAsync(Guid documentCollectionId, CancellationToken ct)
        => OnBeforeCommitHandler?.Invoke(documentCollectionId, ct) ?? Task.CompletedTask;

    public Task CustomCommitAsync(
        Func<Task> defaultCommitAsync,
        IDbContextTransaction? tx,
        LogonexusDbContext db,
        Guid documentCollectionId,
        CancellationToken ct)
        => CustomCommitHandler is not null
            ? CustomCommitHandler(tx, db, documentCollectionId, ct)
            : defaultCommitAsync();

    public Task OnAfterCommitBeforeResponseAsync(Guid documentCollectionId, CancellationToken ct)
        => OnAfterCommitBeforeResponseHandler?.Invoke(documentCollectionId, ct) ?? Task.CompletedTask;

    public void Reset()
    {
        OnBeforeCommitHandler = null;
        CustomCommitHandler = null;
        OnAfterCommitBeforeResponseHandler = null;
    }
}

internal interface IJobTransitionFaultHook
{
    Task CustomCommitAsync(
        Func<Task> defaultCommitAsync,
        IDbContextTransaction? tx,
        LogonexusDbContext db,
        Guid jobId,
        CancellationToken ct)
        => defaultCommitAsync();
}

internal sealed class NoOpJobTransitionFaultHook : IJobTransitionFaultHook;

internal sealed class DelegatingJobTransitionFaultHook : IJobTransitionFaultHook
{
    public Func<IDbContextTransaction?, LogonexusDbContext, Guid, CancellationToken, Task>? CustomCommitHandler { get; set; }

    public Task CustomCommitAsync(
        Func<Task> defaultCommitAsync,
        IDbContextTransaction? tx,
        LogonexusDbContext db,
        Guid jobId,
        CancellationToken ct)
        => CustomCommitHandler is not null
            ? CustomCommitHandler(tx, db, jobId, ct)
            : defaultCommitAsync();

    public void Reset()
    {
        CustomCommitHandler = null;
    }
}

internal interface IJobExecutionObserver
{
    Task OnBeforeFinallyStatusQueryAsync(Guid jobId) => Task.CompletedTask;
}

internal sealed class NoOpJobExecutionObserver : IJobExecutionObserver;

internal sealed class DelegatingJobExecutionObserver : IJobExecutionObserver
{
    public Func<Guid, Task>? OnBeforeFinallyStatusQueryHandler { get; set; }

    public Task OnBeforeFinallyStatusQueryAsync(Guid jobId)
        => OnBeforeFinallyStatusQueryHandler?.Invoke(jobId) ?? Task.CompletedTask;

    public void Reset() => OnBeforeFinallyStatusQueryHandler = null;
}

internal interface IActiveJobClaimRegistry
{
    bool TryAcquire(string workerId, Guid jobId);
    void Release(string workerId, Guid jobId);
    bool HasActiveClaim(Guid jobId);
    void Clear();
    int Count { get; }
}

internal sealed class ActiveJobClaimRegistry : IActiveJobClaimRegistry
{
    private readonly ConcurrentDictionary<(string WorkerId, Guid JobId), byte> _claims = new();

    public bool TryAcquire(string workerId, Guid jobId) => _claims.TryAdd((workerId, jobId), 0);

    public void Release(string workerId, Guid jobId) => _claims.TryRemove((workerId, jobId), out _);

    public bool HasActiveClaim(Guid jobId) => _claims.Keys.Any(k => k.JobId == jobId);

    public void Clear() => _claims.Clear();

    public int Count => _claims.Count;
}

internal sealed class BackgroundWorkerRuntimeOptions
{
    public TimeSpan MaxRunDuration { get; set; } = JobBatchPolicy.MaxJobRunDuration;
    public TimeSpan IdlePollDelay { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan ErrorBackoffDelay { get; set; } = TimeSpan.FromSeconds(3);
    public Func<TimeSpan, CancellationToken, Task>? DelayAsync { get; set; }
    public Func<int, TimeSpan>? JitterProvider { get; set; }
}
