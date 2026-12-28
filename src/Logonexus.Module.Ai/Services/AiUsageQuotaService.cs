using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Microsoft.Extensions.Options;

namespace Logonexus.Module.Ai.Services;

public sealed class AiUsageQuotaService(
    IAiUsageQuotaStore store,
    ISystemAiCredentialProvider credentialProvider,
    IOptionsMonitor<AiServiceOptions> serviceOptions,
    TimeProvider? timeProvider = null) : IAiUsageQuotaService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public Task<UserAiQuotaSnapshot> GetQuotaSnapshotAsync(Guid userId, CancellationToken ct = default)
    {
        var opts = serviceOptions.CurrentValue;
        var todayUtc = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);

        return store.GetOrCreateSnapshotAsync(
            userId,
            todayUtc,
            Math.Max(1, opts.DailyRequestsLimit),
            Math.Max(1, opts.DailyTokensLimit),
            Math.Max(1, opts.MaxActiveJobsPerUser),
            credentialProvider.IsAiServiceEnabled,
            ct);
    }

    public Task<WorkspaceAiQuotaSnapshot> GetWorkspaceQuotaSnapshotAsync(Guid workspaceId, CancellationToken ct = default)
    {
        var opts = serviceOptions.CurrentValue;
        var todayUtc = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);

        return store.GetOrCreateWorkspaceSnapshotAsync(
            workspaceId,
            todayUtc,
            Math.Max(1, opts.WorkspaceDailyRequestsLimit),
            Math.Max(1, opts.WorkspaceDailyTokensLimit),
            credentialProvider.IsAiServiceEnabled,
            ct);
    }

    public Task<WorkspaceAiQuotaSnapshot> UpdateWorkspaceQuotaLimitsAsync(
        Guid workspaceId,
        int dailyRequestsLimit,
        int dailyTokensLimit,
        CancellationToken ct = default)
    {
        var opts = serviceOptions.CurrentValue;
        var todayUtc = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);
        var sysReqs = Math.Max(1, opts.WorkspaceDailyRequestsLimit);
        var sysToks = Math.Max(1, opts.WorkspaceDailyTokensLimit);

        // Enforce ADR-004 / ADR-010 server ceiling: owners can cap workspace budget at or below operator limits, never above.
        var clampedReqs = Math.Clamp(dailyRequestsLimit, 1, sysReqs);
        var clampedToks = Math.Clamp(dailyTokensLimit, 1, sysToks);

        return store.UpdateWorkspaceQuotaLimitsAsync(
            workspaceId,
            todayUtc,
            sysReqs,
            sysToks,
            clampedReqs,
            clampedToks,
            credentialProvider.IsAiServiceEnabled,
            ct);
    }

    public Task<AiQuotaReservationResult> CheckAvailabilityAsync(
        Guid userId,
        bool checkActiveJobCap,
        int estimatedTokens = 0,
        CancellationToken ct = default)
        => CheckAvailabilityAsync(userId, checkActiveJobCap, estimatedTokens, workspaceId: null, ct);

    public Task<AiQuotaReservationResult> CheckAvailabilityAsync(
        Guid userId,
        bool checkActiveJobCap,
        int estimatedTokens,
        Guid? workspaceId,
        CancellationToken ct = default)
        => EvaluateCommandAsync(
            userId,
            checkActiveJobCap,
            estimatedTokens,
            workspaceId,
            store.CheckAvailabilityAsync,
            ct);

    public Task<AiQuotaReservationResult> TryReserveForRequestAsync(
        Guid userId,
        bool checkActiveJobCap,
        int estimatedTokens,
        CancellationToken ct = default)
        => TryReserveForRequestAsync(userId, checkActiveJobCap, estimatedTokens, workspaceId: null, ct);

    public Task<AiQuotaReservationResult> TryReserveForRequestAsync(
        Guid userId,
        bool checkActiveJobCap,
        int estimatedTokens,
        Guid? workspaceId,
        CancellationToken ct = default)
        => EvaluateCommandAsync(
            userId,
            checkActiveJobCap,
            estimatedTokens,
            workspaceId,
            store.TryReserveAtomicAsync,
            ct);

    private Task<AiQuotaReservationResult> EvaluateCommandAsync(
        Guid userId,
        bool checkActiveJobCap,
        int estimatedTokens,
        Guid? workspaceId,
        Func<QuotaReserveCommand, CancellationToken, Task<AiQuotaReservationResult>> storeAction,
        CancellationToken ct)
    {
        var credResolution = credentialProvider.ResolveActiveCredential();
        if (!credResolution.Succeeded)
        {
            return Task.FromResult(new AiQuotaReservationResult(
                Allowed: false,
                HttpStatusCode: 503,
                ErrorCode: credResolution.ErrorCode,
                ErrorMessage: credResolution.ErrorMessage));
        }

        var opts = serviceOptions.CurrentValue;
        var todayUtc = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);

        var cmd = new QuotaReserveCommand(
            UserId: userId,
            TodayUtc: todayUtc,
            DefaultDailyRequestsLimit: Math.Max(1, opts.DailyRequestsLimit),
            DefaultDailyTokensLimit: Math.Max(1, opts.DailyTokensLimit),
            DefaultMaxActiveJobsPerUser: Math.Max(1, opts.MaxActiveJobsPerUser),
            CheckActiveJobCap: checkActiveJobCap,
            EstimatedTokens: Math.Max(0, estimatedTokens),
            AiServiceEnabled: credentialProvider.IsAiServiceEnabled,
            WorkspaceId: workspaceId,
            DefaultWorkspaceDailyRequestsLimit: Math.Max(1, opts.WorkspaceDailyRequestsLimit),
            DefaultWorkspaceDailyTokensLimit: Math.Max(1, opts.WorkspaceDailyTokensLimit));

        return storeAction(cmd, ct);
    }

    public Task RecordUsageAsync(AiUsageRecordRequest entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var opts = serviceOptions.CurrentValue;
        var todayUtc = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);

        var audit = new AiUsageAuditLog
        {
            Id = Guid.NewGuid(),
            UserId = entry.UserId,
            WorkspaceId = entry.WorkspaceId,
            JobId = entry.JobId,
            OperationType = entry.OperationType,
            Provider = entry.Provider,
            Model = entry.Model,
            PromptTokens = Math.Max(0, entry.PromptTokens),
            CompletionTokens = Math.Max(0, entry.CompletionTokens),
            TotalTokens = Math.Max(0, entry.TotalTokens),
            Success = entry.Success,
            ErrorCode = entry.ErrorCode,
            ClientIp = entry.ClientIp,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
        };

        return store.RecordUsageAtomicAsync(
            audit,
            todayUtc,
            Math.Max(1, opts.DailyRequestsLimit),
            Math.Max(1, opts.DailyTokensLimit),
            Math.Max(1, opts.MaxActiveJobsPerUser),
            entry.RequestAlreadyReserved,
            ct,
            Math.Max(1, opts.WorkspaceDailyRequestsLimit),
            Math.Max(1, opts.WorkspaceDailyTokensLimit));
    }
}
