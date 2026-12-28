using System.Collections.Concurrent;
using System.Data;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Module.Ai.Services;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Data;

internal sealed class QuotaGate
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    public async Task<T> RunAsync<T>(Guid userId, CancellationToken ct, Func<Task<T>> action)
    {
        var gate = _gates.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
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

    public async Task<T> RunOrderedAsync<T>(Guid userId, Guid? workspaceId, CancellationToken ct, Func<Task<T>> action)
    {
        if (!workspaceId.HasValue || workspaceId.Value == userId)
        {
            return await RunAsync(userId, ct, action);
        }

        // Acquire locks in deterministic GUID order to prevent ABBA deadlocks across concurrent user/workspace operations.
        var (firstId, secondId) = userId.CompareTo(workspaceId.Value) <= 0
            ? (userId, workspaceId.Value)
            : (workspaceId.Value, userId);

        var firstGate = _gates.GetOrAdd(firstId, _ => new SemaphoreSlim(1, 1));
        var secondGate = _gates.GetOrAdd(secondId, _ => new SemaphoreSlim(1, 1));

        await firstGate.WaitAsync(ct);
        try
        {
            await secondGate.WaitAsync(ct);
            try
            {
                return await action();
            }
            finally
            {
                secondGate.Release();
            }
        }
        finally
        {
            firstGate.Release();
        }
    }

    public Task RunOrderedAsync(Guid userId, Guid? workspaceId, CancellationToken ct, Func<Task> action)
        => RunOrderedAsync(userId, workspaceId, ct, async () =>
        {
            await action();
            return true;
        });
}

internal static class QuotaStoreHelpers
{
    public static UserAiQuotaSnapshot BuildSnapshot(
        UserAiQuota quota,
        DateOnly todayUtc,
        int activeJobsCount,
        bool aiServiceEnabled,
        bool isAiAccessEnabled)
    {
        var sameDay = quota.UsageDateUtc == todayUtc;
        return new UserAiQuotaSnapshot(
            UsageDateUtc: todayUtc,
            DailyRequestsUsed: sameDay ? quota.DailyRequestsUsed : 0,
            DailyRequestsLimit: quota.DailyRequestsLimit,
            DailyTokensUsed: sameDay ? quota.DailyTokensUsed : 0,
            DailyTokensLimit: quota.DailyTokensLimit,
            MaxActiveJobsPerUser: quota.MaxActiveJobsPerUser,
            ActiveJobsCount: activeJobsCount,
            AiServiceEnabled: aiServiceEnabled,
            IsAiAccessEnabled: isAiAccessEnabled);
    }

    public static WorkspaceAiQuotaSnapshot BuildWorkspaceSnapshot(
        WorkspaceAiQuota quota,
        DateOnly todayUtc,
        bool aiServiceEnabled)
    {
        var sameDay = quota.UsageDateUtc == todayUtc;
        return new WorkspaceAiQuotaSnapshot(
            WorkspaceId: quota.WorkspaceId,
            UsageDateUtc: todayUtc,
            DailyRequestsUsed: sameDay ? quota.DailyRequestsUsed : 0,
            DailyRequestsLimit: quota.DailyRequestsLimit,
            DailyTokensUsed: sameDay ? quota.DailyTokensUsed : 0,
            DailyTokensLimit: quota.DailyTokensLimit,
            AiServiceEnabled: aiServiceEnabled);
    }

    public static async Task<int> CountActiveJobsAsync(LogonexusDbContext db, Guid userId, CancellationToken ct)
        => await db.ProcessingJobs
            .AsNoTracking()
            .CountAsync(j =>
                j.OwnerId == userId
                && (j.Status == JobStatus.Created || j.Status == JobStatus.Queued || j.Status == JobStatus.Processing), ct);

    public static AiQuotaReservationResult EvaluateAvailabilityFromSnapshot(
        UserAiQuotaSnapshot snap,
        bool checkActiveJobCap,
        int estimatedTokens)
    {
        if (checkActiveJobCap && snap.ActiveJobsCount >= snap.MaxActiveJobsPerUser)
        {
            return new AiQuotaReservationResult(
                Allowed: false,
                HttpStatusCode: 429,
                ErrorCode: "TooManyActiveJobs",
                ErrorMessage: $"Active background job limit reached ({snap.MaxActiveJobsPerUser}). Wait for running jobs to complete.",
                Snapshot: snap);
        }

        var estTokens = Math.Max(0, estimatedTokens);
        if (snap.DailyRequestsUsed + 1 > snap.DailyRequestsLimit
            || snap.DailyTokensUsed >= snap.DailyTokensLimit
            || (long)snap.DailyTokensUsed + estTokens > snap.DailyTokensLimit)
        {
            return new AiQuotaReservationResult(
                Allowed: false,
                HttpStatusCode: 429,
                ErrorCode: "DailyQuotaExceeded",
                ErrorMessage: "Daily AI usage quota exceeded. Please try again tomorrow.",
                Snapshot: snap);
        }

        return new AiQuotaReservationResult(
            Allowed: true,
            HttpStatusCode: 200,
            Snapshot: snap);
    }

    public static AiQuotaReservationResult EvaluateWorkspaceAvailabilityFromSnapshot(
        WorkspaceAiQuotaSnapshot wsSnap,
        int estimatedTokens,
        UserAiQuotaSnapshot? userSnap)
    {
        var estTokens = Math.Max(0, estimatedTokens);
        if (wsSnap.DailyRequestsUsed + 1 > wsSnap.DailyRequestsLimit
            || wsSnap.DailyTokensUsed >= wsSnap.DailyTokensLimit
            || (long)wsSnap.DailyTokensUsed + estTokens > wsSnap.DailyTokensLimit)
        {
            return new AiQuotaReservationResult(
                Allowed: false,
                HttpStatusCode: 429,
                ErrorCode: "WorkspaceQuotaExceeded",
                ErrorMessage: "Workspace daily AI usage quota exceeded. Please try again tomorrow.",
                Snapshot: userSnap);
        }

        return new AiQuotaReservationResult(
            Allowed: true,
            HttpStatusCode: 200,
            Snapshot: userSnap);
    }

    public static AiQuotaReservationResult? CheckServiceAndUserPreconditions(
        bool aiServiceEnabled,
        bool? isUserAiAccessEnabled)
    {
        if (!aiServiceEnabled)
        {
            return new AiQuotaReservationResult(
                Allowed: false,
                HttpStatusCode: 503,
                ErrorCode: "AiServiceDisabled",
                ErrorMessage: "AI service is currently disabled by the system administrator.");
        }

        if (isUserAiAccessEnabled is not true)
        {
            return new AiQuotaReservationResult(
                Allowed: false,
                HttpStatusCode: 403,
                ErrorCode: "AiAccessDisabled",
                ErrorMessage: "AI access is disabled for this account.");
        }

        return null;
    }
}

internal sealed class RelationalAiUsageQuotaStore(
    IServiceScopeFactory scopeFactory,
    TimeProvider? timeProvider = null) : IAiUsageQuotaStore
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<UserAiQuotaSnapshot> GetOrCreateSnapshotAsync(
        Guid userId,
        DateOnly todayUtc,
        int defaultDailyRequestsLimit,
        int defaultDailyTokensLimit,
        int defaultMaxActiveJobsPerUser,
        bool aiServiceEnabled,
        CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
        var quota = await EnsureQuotaRowAsync(db, userId, todayUtc, defaultDailyRequestsLimit, defaultDailyTokensLimit, defaultMaxActiveJobsPerUser, ct);
        var activeJobs = await QuotaStoreHelpers.CountActiveJobsAsync(db, userId, ct);
        var isAiAccessEnabled = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.IsAiAccessEnabled)
            .FirstOrDefaultAsync(ct);

        return QuotaStoreHelpers.BuildSnapshot(quota, todayUtc, activeJobs, aiServiceEnabled, isAiAccessEnabled);
    }

    public async Task<WorkspaceAiQuotaSnapshot> GetOrCreateWorkspaceSnapshotAsync(
        Guid workspaceId,
        DateOnly todayUtc,
        int defaultWorkspaceDailyRequestsLimit,
        int defaultWorkspaceDailyTokensLimit,
        bool aiServiceEnabled,
        CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
        var wsQuota = await EnsureWorkspaceQuotaRowAsync(db, workspaceId, todayUtc, defaultWorkspaceDailyRequestsLimit, defaultWorkspaceDailyTokensLimit, ct);
        return QuotaStoreHelpers.BuildWorkspaceSnapshot(wsQuota, todayUtc, aiServiceEnabled);
    }

    public async Task<WorkspaceAiQuotaSnapshot> UpdateWorkspaceQuotaLimitsAsync(
        Guid workspaceId,
        DateOnly todayUtc,
        int defaultWorkspaceDailyRequestsLimit,
        int defaultWorkspaceDailyTokensLimit,
        int newDailyRequestsLimit,
        int newDailyTokensLimit,
        bool aiServiceEnabled,
        CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
        await EnsureWorkspaceQuotaRowAsync(db, workspaceId, todayUtc, defaultWorkspaceDailyRequestsLimit, defaultWorkspaceDailyTokensLimit, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        await db.WorkspaceAiQuotas
            .Where(q => q.WorkspaceId == workspaceId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(q => q.DailyRequestsLimit, newDailyRequestsLimit)
                .SetProperty(q => q.DailyTokensLimit, newDailyTokensLimit)
                .SetProperty(q => q.UpdatedAt, now), ct);

        var updated = await db.WorkspaceAiQuotas.AsNoTracking().FirstAsync(q => q.WorkspaceId == workspaceId, ct);
        return QuotaStoreHelpers.BuildWorkspaceSnapshot(updated, todayUtc, aiServiceEnabled);
    }

    public async Task<AiQuotaReservationResult> CheckAvailabilityAsync(QuotaReserveCommand cmd, CancellationToken ct)
    {
        if (!cmd.AiServiceEnabled)
        {
            return QuotaStoreHelpers.CheckServiceAndUserPreconditions(false, null)!;
        }

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();

        var userRow = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == cmd.UserId)
            .Select(u => new { u.Id, u.IsAiAccessEnabled })
            .FirstOrDefaultAsync(ct);

        if (QuotaStoreHelpers.CheckServiceAndUserPreconditions(cmd.AiServiceEnabled, userRow?.IsAiAccessEnabled) is { } err)
        {
            return err;
        }

        var quota = await EnsureQuotaRowAsync(
            db,
            cmd.UserId,
            cmd.TodayUtc,
            cmd.DefaultDailyRequestsLimit,
            cmd.DefaultDailyTokensLimit,
            cmd.DefaultMaxActiveJobsPerUser,
            ct);

        var activeJobs = await QuotaStoreHelpers.CountActiveJobsAsync(db, cmd.UserId, ct);
        var snap = QuotaStoreHelpers.BuildSnapshot(quota, cmd.TodayUtc, activeJobs, cmd.AiServiceEnabled, isAiAccessEnabled: true);
        var userCheck = QuotaStoreHelpers.EvaluateAvailabilityFromSnapshot(snap, cmd.CheckActiveJobCap, cmd.EstimatedTokens);
        if (!userCheck.Allowed)
        {
            return userCheck;
        }

        if (cmd.WorkspaceId.HasValue)
        {
            var wsQuota = await EnsureWorkspaceQuotaRowAsync(
                db,
                cmd.WorkspaceId.Value,
                cmd.TodayUtc,
                cmd.DefaultWorkspaceDailyRequestsLimit,
                cmd.DefaultWorkspaceDailyTokensLimit,
                ct);
            var wsSnap = QuotaStoreHelpers.BuildWorkspaceSnapshot(wsQuota, cmd.TodayUtc, cmd.AiServiceEnabled);
            return QuotaStoreHelpers.EvaluateWorkspaceAvailabilityFromSnapshot(wsSnap, cmd.EstimatedTokens, snap);
        }

        return userCheck;
    }

    public async Task<AiQuotaReservationResult> TryReserveAtomicAsync(QuotaReserveCommand cmd, CancellationToken ct)
    {
        if (!cmd.AiServiceEnabled)
        {
            return QuotaStoreHelpers.CheckServiceAndUserPreconditions(false, null)!;
        }

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();

        var userRow = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == cmd.UserId)
            .Select(u => new { u.Id, u.IsAiAccessEnabled })
            .FirstOrDefaultAsync(ct);

        if (QuotaStoreHelpers.CheckServiceAndUserPreconditions(cmd.AiServiceEnabled, userRow?.IsAiAccessEnabled) is { } err)
        {
            return err;
        }

        var quota = await EnsureQuotaRowAsync(
            db,
            cmd.UserId,
            cmd.TodayUtc,
            cmd.DefaultDailyRequestsLimit,
            cmd.DefaultDailyTokensLimit,
            cmd.DefaultMaxActiveJobsPerUser,
            ct);

        if (cmd.WorkspaceId.HasValue)
        {
            await EnsureWorkspaceQuotaRowAsync(
                db,
                cmd.WorkspaceId.Value,
                cmd.TodayUtc,
                cmd.DefaultWorkspaceDailyRequestsLimit,
                cmd.DefaultWorkspaceDailyTokensLimit,
                ct);
        }

        if (cmd.CheckActiveJobCap)
        {
            var activeJobs = await QuotaStoreHelpers.CountActiveJobsAsync(db, cmd.UserId, ct);
            if (activeJobs >= quota.MaxActiveJobsPerUser)
            {
                var snap = QuotaStoreHelpers.BuildSnapshot(quota, cmd.TodayUtc, activeJobs, cmd.AiServiceEnabled, isAiAccessEnabled: true);
                return new AiQuotaReservationResult(
                    Allowed: false,
                    HttpStatusCode: 429,
                    ErrorCode: "TooManyActiveJobs",
                    ErrorMessage: $"Active background job limit reached ({quota.MaxActiveJobsPerUser}). Wait for running jobs to complete.",
                    Snapshot: snap);
            }
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        await db.UserAiQuotas
            .Where(q => q.UserId == cmd.UserId && q.UsageDateUtc < cmd.TodayUtc)
            .ExecuteUpdateAsync(s => s
                .SetProperty(q => q.UsageDateUtc, cmd.TodayUtc)
                .SetProperty(q => q.DailyRequestsUsed, 0)
                .SetProperty(q => q.DailyTokensUsed, 0)
                .SetProperty(q => q.UpdatedAt, now), ct);

        var estTokens = Math.Max(0, cmd.EstimatedTokens);
        var reservedRows = await db.UserAiQuotas
            .Where(q => q.UserId == cmd.UserId
                        && q.UsageDateUtc == cmd.TodayUtc
                        && q.DailyRequestsUsed + 1 <= q.DailyRequestsLimit
                        && q.DailyTokensUsed < q.DailyTokensLimit
                        && (long)q.DailyTokensUsed + estTokens <= q.DailyTokensLimit)
            .ExecuteUpdateAsync(s => s
                .SetProperty(q => q.DailyRequestsUsed, q => q.DailyRequestsUsed + 1)
                .SetProperty(q => q.UpdatedAt, now), ct);

        if (reservedRows == 0)
        {
            await tx.RollbackAsync(CancellationToken.None);
            var latest = await db.UserAiQuotas.AsNoTracking().FirstAsync(q => q.UserId == cmd.UserId, ct);
            var activeJobs = await QuotaStoreHelpers.CountActiveJobsAsync(db, cmd.UserId, ct);
            var snap = QuotaStoreHelpers.BuildSnapshot(latest, cmd.TodayUtc, activeJobs, cmd.AiServiceEnabled, isAiAccessEnabled: true);
            return new AiQuotaReservationResult(
                Allowed: false,
                HttpStatusCode: 429,
                ErrorCode: "DailyQuotaExceeded",
                ErrorMessage: "Daily AI usage quota exceeded. Please try again tomorrow.",
                Snapshot: snap);
        }

        if (cmd.WorkspaceId.HasValue)
        {
            await db.WorkspaceAiQuotas
                .Where(q => q.WorkspaceId == cmd.WorkspaceId.Value && q.UsageDateUtc < cmd.TodayUtc)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(q => q.UsageDateUtc, cmd.TodayUtc)
                    .SetProperty(q => q.DailyRequestsUsed, 0)
                    .SetProperty(q => q.DailyTokensUsed, 0)
                    .SetProperty(q => q.UpdatedAt, now), ct);

            var wsReserved = await db.WorkspaceAiQuotas
                .Where(q => q.WorkspaceId == cmd.WorkspaceId.Value
                            && q.UsageDateUtc == cmd.TodayUtc
                            && q.DailyRequestsUsed + 1 <= q.DailyRequestsLimit
                            && q.DailyTokensUsed < q.DailyTokensLimit
                            && (long)q.DailyTokensUsed + estTokens <= q.DailyTokensLimit)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(q => q.DailyRequestsUsed, q => q.DailyRequestsUsed + 1)
                    .SetProperty(q => q.UpdatedAt, now), ct);

            if (wsReserved == 0)
            {
                await tx.RollbackAsync(CancellationToken.None);
                var latestUser = await db.UserAiQuotas.AsNoTracking().FirstAsync(q => q.UserId == cmd.UserId, ct);
                var activeJobs = await QuotaStoreHelpers.CountActiveJobsAsync(db, cmd.UserId, ct);
                var snap = QuotaStoreHelpers.BuildSnapshot(latestUser, cmd.TodayUtc, activeJobs, cmd.AiServiceEnabled, isAiAccessEnabled: true);
                return new AiQuotaReservationResult(
                    Allowed: false,
                    HttpStatusCode: 429,
                    ErrorCode: "WorkspaceQuotaExceeded",
                    ErrorMessage: "Workspace daily AI usage quota exceeded. Please try again tomorrow.",
                    Snapshot: snap);
            }
        }

        await tx.CommitAsync(ct);
        var updated = await db.UserAiQuotas.AsNoTracking().FirstAsync(q => q.UserId == cmd.UserId, ct);
        var currentActive = await QuotaStoreHelpers.CountActiveJobsAsync(db, cmd.UserId, ct);
        return new AiQuotaReservationResult(
            Allowed: true,
            HttpStatusCode: 200,
            Snapshot: QuotaStoreHelpers.BuildSnapshot(updated, cmd.TodayUtc, currentActive, cmd.AiServiceEnabled, isAiAccessEnabled: true));
    }

    public async Task RecordUsageAtomicAsync(
        AiUsageAuditLog auditEntry,
        DateOnly todayUtc,
        int defaultDailyRequestsLimit,
        int defaultDailyTokensLimit,
        int defaultMaxActiveJobsPerUser,
        bool requestAlreadyReserved,
        CancellationToken ct,
        int defaultWorkspaceDailyRequestsLimit = 500,
        int defaultWorkspaceDailyTokensLimit = 500_000)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
        await EnsureQuotaRowAsync(db, auditEntry.UserId, todayUtc, defaultDailyRequestsLimit, defaultDailyTokensLimit, defaultMaxActiveJobsPerUser, ct);
        if (auditEntry.WorkspaceId.HasValue)
        {
            await EnsureWorkspaceQuotaRowAsync(
                db,
                auditEntry.WorkspaceId.Value,
                todayUtc,
                defaultWorkspaceDailyRequestsLimit,
                defaultWorkspaceDailyTokensLimit,
                ct);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var reqDelta = requestAlreadyReserved ? 0 : 1;
        var tokDelta = Math.Max(0, auditEntry.TotalTokens);

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        await db.UserAiQuotas
            .Where(q => q.UserId == auditEntry.UserId && q.UsageDateUtc < todayUtc)
            .ExecuteUpdateAsync(s => s
                .SetProperty(q => q.UsageDateUtc, todayUtc)
                .SetProperty(q => q.DailyRequestsUsed, 0)
                .SetProperty(q => q.DailyTokensUsed, 0)
                .SetProperty(q => q.UpdatedAt, now), ct);

        await db.UserAiQuotas
            .Where(q => q.UserId == auditEntry.UserId && q.UsageDateUtc == todayUtc)
            .ExecuteUpdateAsync(s => s
                .SetProperty(q => q.DailyRequestsUsed, q => q.DailyRequestsUsed + reqDelta)
                .SetProperty(q => q.DailyTokensUsed, q => q.DailyTokensUsed + tokDelta)
                .SetProperty(q => q.UpdatedAt, now), ct);

        if (auditEntry.WorkspaceId.HasValue)
        {
            await db.WorkspaceAiQuotas
                .Where(q => q.WorkspaceId == auditEntry.WorkspaceId.Value && q.UsageDateUtc < todayUtc)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(q => q.UsageDateUtc, todayUtc)
                    .SetProperty(q => q.DailyRequestsUsed, 0)
                    .SetProperty(q => q.DailyTokensUsed, 0)
                    .SetProperty(q => q.UpdatedAt, now), ct);

            await db.WorkspaceAiQuotas
                .Where(q => q.WorkspaceId == auditEntry.WorkspaceId.Value && q.UsageDateUtc == todayUtc)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(q => q.DailyRequestsUsed, q => q.DailyRequestsUsed + reqDelta)
                    .SetProperty(q => q.DailyTokensUsed, q => q.DailyTokensUsed + tokDelta)
                    .SetProperty(q => q.UpdatedAt, now), ct);
        }

        db.AiUsageAuditLogs.Add(auditEntry);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task<UserAiQuota> EnsureQuotaRowAsync(
        LogonexusDbContext db,
        Guid userId,
        DateOnly todayUtc,
        int defaultDailyRequestsLimit,
        int defaultDailyTokensLimit,
        int defaultMaxActiveJobsPerUser,
        CancellationToken ct)
    {
        var existing = await db.UserAiQuotas.AsNoTracking().FirstOrDefaultAsync(q => q.UserId == userId, ct);
        if (existing is not null)
        {
            return existing;
        }

        var row = new UserAiQuota
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            UsageDateUtc = todayUtc,
            DailyRequestsUsed = 0,
            DailyTokensUsed = 0,
            DailyRequestsLimit = defaultDailyRequestsLimit,
            DailyTokensLimit = defaultDailyTokensLimit,
            MaxActiveJobsPerUser = defaultMaxActiveJobsPerUser,
            UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime
        };

        db.UserAiQuotas.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            return row;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return await db.UserAiQuotas.AsNoTracking().FirstAsync(q => q.UserId == userId, ct);
        }
    }

    private async Task<WorkspaceAiQuota> EnsureWorkspaceQuotaRowAsync(
        LogonexusDbContext db,
        Guid workspaceId,
        DateOnly todayUtc,
        int defaultWorkspaceDailyRequestsLimit,
        int defaultWorkspaceDailyTokensLimit,
        CancellationToken ct)
    {
        var existing = await db.WorkspaceAiQuotas.AsNoTracking().FirstOrDefaultAsync(q => q.WorkspaceId == workspaceId, ct);
        if (existing is not null)
        {
            return existing;
        }

        var row = new WorkspaceAiQuota
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            UsageDateUtc = todayUtc,
            DailyRequestsUsed = 0,
            DailyTokensUsed = 0,
            DailyRequestsLimit = defaultWorkspaceDailyRequestsLimit,
            DailyTokensLimit = defaultWorkspaceDailyTokensLimit,
            UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime
        };

        db.WorkspaceAiQuotas.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            return row;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return await db.WorkspaceAiQuotas.AsNoTracking().FirstAsync(q => q.WorkspaceId == workspaceId, ct);
        }
    }
}

internal sealed class InMemoryAiUsageQuotaStore(
    IServiceScopeFactory scopeFactory,
    QuotaGate gate,
    TimeProvider? timeProvider = null) : IAiUsageQuotaStore
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<UserAiQuotaSnapshot> GetOrCreateSnapshotAsync(
        Guid userId,
        DateOnly todayUtc,
        int defaultDailyRequestsLimit,
        int defaultDailyTokensLimit,
        int defaultMaxActiveJobsPerUser,
        bool aiServiceEnabled,
        CancellationToken ct)
    {
        return await gate.RunAsync(userId, ct, async () =>
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
            var quota = await EnsureInMemoryQuotaRowAsync(db, userId, todayUtc, defaultDailyRequestsLimit, defaultDailyTokensLimit, defaultMaxActiveJobsPerUser, ct);
            var activeJobs = await QuotaStoreHelpers.CountActiveJobsAsync(db, userId, ct);
            var isAiAccessEnabled = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => u.IsAiAccessEnabled)
                .FirstOrDefaultAsync(ct);

            return QuotaStoreHelpers.BuildSnapshot(quota, todayUtc, activeJobs, aiServiceEnabled, isAiAccessEnabled);
        });
    }

    public async Task<WorkspaceAiQuotaSnapshot> GetOrCreateWorkspaceSnapshotAsync(
        Guid workspaceId,
        DateOnly todayUtc,
        int defaultWorkspaceDailyRequestsLimit,
        int defaultWorkspaceDailyTokensLimit,
        bool aiServiceEnabled,
        CancellationToken ct)
    {
        return await gate.RunAsync(workspaceId, ct, async () =>
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
            var wsQuota = await EnsureInMemoryWorkspaceQuotaRowAsync(db, workspaceId, todayUtc, defaultWorkspaceDailyRequestsLimit, defaultWorkspaceDailyTokensLimit, ct);
            return QuotaStoreHelpers.BuildWorkspaceSnapshot(wsQuota, todayUtc, aiServiceEnabled);
        });
    }

    public async Task<WorkspaceAiQuotaSnapshot> UpdateWorkspaceQuotaLimitsAsync(
        Guid workspaceId,
        DateOnly todayUtc,
        int defaultWorkspaceDailyRequestsLimit,
        int defaultWorkspaceDailyTokensLimit,
        int newDailyRequestsLimit,
        int newDailyTokensLimit,
        bool aiServiceEnabled,
        CancellationToken ct)
    {
        return await gate.RunAsync(workspaceId, ct, async () =>
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
            var wsQuota = await EnsureInMemoryWorkspaceQuotaRowAsync(db, workspaceId, todayUtc, defaultWorkspaceDailyRequestsLimit, defaultWorkspaceDailyTokensLimit, ct);
            wsQuota.DailyRequestsLimit = newDailyRequestsLimit;
            wsQuota.DailyTokensLimit = newDailyTokensLimit;
            wsQuota.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            return QuotaStoreHelpers.BuildWorkspaceSnapshot(wsQuota, todayUtc, aiServiceEnabled);
        });
    }

    public async Task<AiQuotaReservationResult> CheckAvailabilityAsync(QuotaReserveCommand cmd, CancellationToken ct)
    {
        if (!cmd.AiServiceEnabled)
        {
            return QuotaStoreHelpers.CheckServiceAndUserPreconditions(false, null)!;
        }

        return await gate.RunOrderedAsync(cmd.UserId, cmd.WorkspaceId, ct, async () =>
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();

            var userRow = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == cmd.UserId)
                .Select(u => new { u.Id, u.IsAiAccessEnabled })
                .FirstOrDefaultAsync(ct);

            if (QuotaStoreHelpers.CheckServiceAndUserPreconditions(cmd.AiServiceEnabled, userRow?.IsAiAccessEnabled) is { } err)
            {
                return err;
            }

            var quota = await EnsureInMemoryQuotaRowAsync(
                db,
                cmd.UserId,
                cmd.TodayUtc,
                cmd.DefaultDailyRequestsLimit,
                cmd.DefaultDailyTokensLimit,
                cmd.DefaultMaxActiveJobsPerUser,
                ct);

            var activeJobs = await QuotaStoreHelpers.CountActiveJobsAsync(db, cmd.UserId, ct);
            var snap = QuotaStoreHelpers.BuildSnapshot(quota, cmd.TodayUtc, activeJobs, cmd.AiServiceEnabled, userRow!.IsAiAccessEnabled);
            var userCheck = QuotaStoreHelpers.EvaluateAvailabilityFromSnapshot(snap, cmd.CheckActiveJobCap, cmd.EstimatedTokens);
            if (!userCheck.Allowed)
            {
                return userCheck;
            }

            if (cmd.WorkspaceId.HasValue)
            {
                var wsQuota = await EnsureInMemoryWorkspaceQuotaRowAsync(
                    db,
                    cmd.WorkspaceId.Value,
                    cmd.TodayUtc,
                    cmd.DefaultWorkspaceDailyRequestsLimit,
                    cmd.DefaultWorkspaceDailyTokensLimit,
                    ct);
                var wsSnap = QuotaStoreHelpers.BuildWorkspaceSnapshot(wsQuota, cmd.TodayUtc, cmd.AiServiceEnabled);
                return QuotaStoreHelpers.EvaluateWorkspaceAvailabilityFromSnapshot(wsSnap, cmd.EstimatedTokens, snap);
            }

            return userCheck;
        });
    }

    public async Task<AiQuotaReservationResult> TryReserveAtomicAsync(QuotaReserveCommand cmd, CancellationToken ct)
    {
        if (!cmd.AiServiceEnabled)
        {
            return QuotaStoreHelpers.CheckServiceAndUserPreconditions(false, null)!;
        }

        return await gate.RunOrderedAsync(cmd.UserId, cmd.WorkspaceId, ct, async () =>
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();

            var userRow = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == cmd.UserId)
                .Select(u => new { u.Id, u.IsAiAccessEnabled })
                .FirstOrDefaultAsync(ct);

            if (QuotaStoreHelpers.CheckServiceAndUserPreconditions(cmd.AiServiceEnabled, userRow?.IsAiAccessEnabled) is { } err)
            {
                return err;
            }

            var quota = await EnsureInMemoryQuotaRowAsync(
                db,
                cmd.UserId,
                cmd.TodayUtc,
                cmd.DefaultDailyRequestsLimit,
                cmd.DefaultDailyTokensLimit,
                cmd.DefaultMaxActiveJobsPerUser,
                ct);

            var activeJobs = await QuotaStoreHelpers.CountActiveJobsAsync(db, cmd.UserId, ct);
            var snap = QuotaStoreHelpers.BuildSnapshot(quota, cmd.TodayUtc, activeJobs, cmd.AiServiceEnabled, userRow!.IsAiAccessEnabled);
            var check = QuotaStoreHelpers.EvaluateAvailabilityFromSnapshot(snap, cmd.CheckActiveJobCap, cmd.EstimatedTokens);
            if (!check.Allowed)
            {
                return check;
            }

            WorkspaceAiQuota? wsQuota = null;
            if (cmd.WorkspaceId.HasValue)
            {
                wsQuota = await EnsureInMemoryWorkspaceQuotaRowAsync(
                    db,
                    cmd.WorkspaceId.Value,
                    cmd.TodayUtc,
                    cmd.DefaultWorkspaceDailyRequestsLimit,
                    cmd.DefaultWorkspaceDailyTokensLimit,
                    ct);
                var wsSnap = QuotaStoreHelpers.BuildWorkspaceSnapshot(wsQuota, cmd.TodayUtc, cmd.AiServiceEnabled);
                var wsCheck = QuotaStoreHelpers.EvaluateWorkspaceAvailabilityFromSnapshot(wsSnap, cmd.EstimatedTokens, snap);
                if (!wsCheck.Allowed)
                {
                    return wsCheck;
                }
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            quota.DailyRequestsUsed += 1;
            quota.UpdatedAt = now;
            if (wsQuota is not null)
            {
                wsQuota.DailyRequestsUsed += 1;
                wsQuota.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);

            return new AiQuotaReservationResult(
                Allowed: true,
                HttpStatusCode: 200,
                Snapshot: QuotaStoreHelpers.BuildSnapshot(quota, cmd.TodayUtc, activeJobs, cmd.AiServiceEnabled, userRow.IsAiAccessEnabled));
        });
    }

    public async Task RecordUsageAtomicAsync(
        AiUsageAuditLog auditEntry,
        DateOnly todayUtc,
        int defaultDailyRequestsLimit,
        int defaultDailyTokensLimit,
        int defaultMaxActiveJobsPerUser,
        bool requestAlreadyReserved,
        CancellationToken ct,
        int defaultWorkspaceDailyRequestsLimit = 500,
        int defaultWorkspaceDailyTokensLimit = 500_000)
    {
        await gate.RunOrderedAsync(auditEntry.UserId, auditEntry.WorkspaceId, ct, async () =>
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
            var quota = await EnsureInMemoryQuotaRowAsync(
                db,
                auditEntry.UserId,
                todayUtc,
                defaultDailyRequestsLimit,
                defaultDailyTokensLimit,
                defaultMaxActiveJobsPerUser,
                ct);

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            if (!requestAlreadyReserved)
            {
                quota.DailyRequestsUsed += 1;
            }
            quota.DailyTokensUsed += Math.Max(0, auditEntry.TotalTokens);
            quota.UpdatedAt = now;

            if (auditEntry.WorkspaceId.HasValue)
            {
                var wsQuota = await EnsureInMemoryWorkspaceQuotaRowAsync(
                    db,
                    auditEntry.WorkspaceId.Value,
                    todayUtc,
                    defaultWorkspaceDailyRequestsLimit,
                    defaultWorkspaceDailyTokensLimit,
                    ct);
                if (!requestAlreadyReserved)
                {
                    wsQuota.DailyRequestsUsed += 1;
                }
                wsQuota.DailyTokensUsed += Math.Max(0, auditEntry.TotalTokens);
                wsQuota.UpdatedAt = now;
            }

            db.AiUsageAuditLogs.Add(auditEntry);
            await db.SaveChangesAsync(ct);
        });
    }

    private async Task<UserAiQuota> EnsureInMemoryQuotaRowAsync(
        LogonexusDbContext db,
        Guid userId,
        DateOnly todayUtc,
        int defaultDailyRequestsLimit,
        int defaultDailyTokensLimit,
        int defaultMaxActiveJobsPerUser,
        CancellationToken ct)
    {
        var quota = await db.UserAiQuotas.FirstOrDefaultAsync(q => q.UserId == userId, ct);
        if (quota is null)
        {
            quota = new UserAiQuota
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                UsageDateUtc = todayUtc,
                DailyRequestsUsed = 0,
                DailyTokensUsed = 0,
                DailyRequestsLimit = defaultDailyRequestsLimit,
                DailyTokensLimit = defaultDailyTokensLimit,
                MaxActiveJobsPerUser = defaultMaxActiveJobsPerUser,
                UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime
            };
            db.UserAiQuotas.Add(quota);
            await db.SaveChangesAsync(ct);
        }
        else if (quota.UsageDateUtc < todayUtc)
        {
            quota.UsageDateUtc = todayUtc;
            quota.DailyRequestsUsed = 0;
            quota.DailyTokensUsed = 0;
            quota.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
        }

        return quota;
    }

    private async Task<WorkspaceAiQuota> EnsureInMemoryWorkspaceQuotaRowAsync(
        LogonexusDbContext db,
        Guid workspaceId,
        DateOnly todayUtc,
        int defaultWorkspaceDailyRequestsLimit,
        int defaultWorkspaceDailyTokensLimit,
        CancellationToken ct)
    {
        var wsQuota = await db.WorkspaceAiQuotas.FirstOrDefaultAsync(q => q.WorkspaceId == workspaceId, ct);
        if (wsQuota is null)
        {
            wsQuota = new WorkspaceAiQuota
            {
                Id = Guid.NewGuid(),
                WorkspaceId = workspaceId,
                UsageDateUtc = todayUtc,
                DailyRequestsUsed = 0,
                DailyTokensUsed = 0,
                DailyRequestsLimit = defaultWorkspaceDailyRequestsLimit,
                DailyTokensLimit = defaultWorkspaceDailyTokensLimit,
                UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime
            };
            db.WorkspaceAiQuotas.Add(wsQuota);
            await db.SaveChangesAsync(ct);
        }
        else if (wsQuota.UsageDateUtc < todayUtc)
        {
            wsQuota.UsageDateUtc = todayUtc;
            wsQuota.DailyRequestsUsed = 0;
            wsQuota.DailyTokensUsed = 0;
            wsQuota.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
        }

        return wsQuota;
    }
}

internal sealed class QuotaStoreRouter(
    IServiceScopeFactory scopeFactory,
    RelationalAiUsageQuotaStore relationalStore,
    InMemoryAiUsageQuotaStore inMemoryStore) : IAiUsageQuotaStore
{
    private IAiUsageQuotaStore Resolve()
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();
        return db.Database.IsRelational() ? relationalStore : inMemoryStore;
    }

    public Task<UserAiQuotaSnapshot> GetOrCreateSnapshotAsync(
        Guid userId,
        DateOnly todayUtc,
        int defaultDailyRequestsLimit,
        int defaultDailyTokensLimit,
        int defaultMaxActiveJobsPerUser,
        bool aiServiceEnabled,
        CancellationToken ct)
        => Resolve().GetOrCreateSnapshotAsync(userId, todayUtc, defaultDailyRequestsLimit, defaultDailyTokensLimit, defaultMaxActiveJobsPerUser, aiServiceEnabled, ct);

    public Task<WorkspaceAiQuotaSnapshot> GetOrCreateWorkspaceSnapshotAsync(
        Guid workspaceId,
        DateOnly todayUtc,
        int defaultWorkspaceDailyRequestsLimit,
        int defaultWorkspaceDailyTokensLimit,
        bool aiServiceEnabled,
        CancellationToken ct)
        => Resolve().GetOrCreateWorkspaceSnapshotAsync(workspaceId, todayUtc, defaultWorkspaceDailyRequestsLimit, defaultWorkspaceDailyTokensLimit, aiServiceEnabled, ct);

    public Task<WorkspaceAiQuotaSnapshot> UpdateWorkspaceQuotaLimitsAsync(
        Guid workspaceId,
        DateOnly todayUtc,
        int defaultWorkspaceDailyRequestsLimit,
        int defaultWorkspaceDailyTokensLimit,
        int newDailyRequestsLimit,
        int newDailyTokensLimit,
        bool aiServiceEnabled,
        CancellationToken ct)
        => Resolve().UpdateWorkspaceQuotaLimitsAsync(workspaceId, todayUtc, defaultWorkspaceDailyRequestsLimit, defaultWorkspaceDailyTokensLimit, newDailyRequestsLimit, newDailyTokensLimit, aiServiceEnabled, ct);

    public Task<AiQuotaReservationResult> CheckAvailabilityAsync(QuotaReserveCommand cmd, CancellationToken ct)
        => Resolve().CheckAvailabilityAsync(cmd, ct);

    public Task<AiQuotaReservationResult> TryReserveAtomicAsync(QuotaReserveCommand cmd, CancellationToken ct)
        => Resolve().TryReserveAtomicAsync(cmd, ct);

    public Task RecordUsageAtomicAsync(
        AiUsageAuditLog auditEntry,
        DateOnly todayUtc,
        int defaultDailyRequestsLimit,
        int defaultDailyTokensLimit,
        int defaultMaxActiveJobsPerUser,
        bool requestAlreadyReserved,
        CancellationToken ct,
        int defaultWorkspaceDailyRequestsLimit = 500,
        int defaultWorkspaceDailyTokensLimit = 500_000)
        => Resolve().RecordUsageAtomicAsync(auditEntry, todayUtc, defaultDailyRequestsLimit, defaultDailyTokensLimit, defaultMaxActiveJobsPerUser, requestAlreadyReserved, ct, defaultWorkspaceDailyRequestsLimit, defaultWorkspaceDailyTokensLimit);
}
