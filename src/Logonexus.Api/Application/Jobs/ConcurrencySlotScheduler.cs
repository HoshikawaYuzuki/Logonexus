using Logonexus.Api.Data;
using Logonexus.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Logonexus.Api.Application.Jobs;

/// <summary>
/// Bounded concurrency limits for BackgroundJobWorker inside a single API+worker process (ADR-005).
/// </summary>
public sealed class BackgroundWorkerConcurrencyOptions
{
    public const string SectionName = "BackgroundWorker";

    public int MaxConcurrentJobs { get; set; } = 1;
    public int MaxConcurrentJobsPerOwner { get; set; } = 1;
    public int MaxConcurrentJobsPerProvider { get; set; } = 1;

    public void Validate()
    {
        if (MaxConcurrentJobs <= 0)
        {
            throw new InvalidOperationException(
                $"{SectionName}:{nameof(MaxConcurrentJobs)} must be greater than 0 (actual: {MaxConcurrentJobs}).");
        }

        if (MaxConcurrentJobsPerOwner <= 0)
        {
            throw new InvalidOperationException(
                $"{SectionName}:{nameof(MaxConcurrentJobsPerOwner)} must be greater than 0 (actual: {MaxConcurrentJobsPerOwner}).");
        }

        if (MaxConcurrentJobsPerProvider <= 0)
        {
            throw new InvalidOperationException(
                $"{SectionName}:{nameof(MaxConcurrentJobsPerProvider)} must be greater than 0 (actual: {MaxConcurrentJobsPerProvider}).");
        }
    }
}

internal sealed class BackgroundWorkerConcurrencyOptionsValidator
    : IValidateOptions<BackgroundWorkerConcurrencyOptions>
{
    public ValidateOptionsResult Validate(string? name, BackgroundWorkerConcurrencyOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>(3);
        if (options.MaxConcurrentJobs <= 0)
        {
            failures.Add($"{BackgroundWorkerConcurrencyOptions.SectionName}:{nameof(options.MaxConcurrentJobs)} must be greater than 0 (actual: {options.MaxConcurrentJobs}).");
        }
        if (options.MaxConcurrentJobsPerOwner <= 0)
        {
            failures.Add($"{BackgroundWorkerConcurrencyOptions.SectionName}:{nameof(options.MaxConcurrentJobsPerOwner)} must be greater than 0 (actual: {options.MaxConcurrentJobsPerOwner}).");
        }
        if (options.MaxConcurrentJobsPerProvider <= 0)
        {
            failures.Add($"{BackgroundWorkerConcurrencyOptions.SectionName}:{nameof(options.MaxConcurrentJobsPerProvider)} must be greater than 0 (actual: {options.MaxConcurrentJobsPerProvider}).");
        }

        return failures.Count > 0
            ? ValidateOptionsResult.Fail(failures)
            : ValidateOptionsResult.Success;
    }
}

internal sealed record JobCandidateDescriptor(
    Guid JobId,
    Guid OwnerId,
    string Provider,
    DateTime CreatedAt);

internal sealed record SlotReservation(
    Guid JobId,
    Guid OwnerId,
    string NormalizedProvider,
    DateTime StaleThreshold);

internal interface ICandidateJobQuerySource
{
    Task<IReadOnlyList<JobCandidateDescriptor>> FetchEligibleBatchAsync(
        IServiceScopeFactory scopeFactory,
        DateTime staleThreshold,
        IReadOnlyCollection<Guid> excludedJobIds,
        IReadOnlyCollection<Guid> saturatedOwners,
        IReadOnlyCollection<string> saturatedProviders,
        int pageSize,
        int round,
        CancellationToken ct);
}

internal sealed class EfCandidateJobQuerySource : ICandidateJobQuerySource
{
    public static readonly EfCandidateJobQuerySource Instance = new();

    public async Task<IReadOnlyList<JobCandidateDescriptor>> FetchEligibleBatchAsync(
        IServiceScopeFactory scopeFactory,
        DateTime staleThreshold,
        IReadOnlyCollection<Guid> excludedJobIds,
        IReadOnlyCollection<Guid> saturatedOwners,
        IReadOnlyCollection<string> saturatedProviders,
        int pageSize,
        int round,
        CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LogonexusDbContext>();

        var query = db.ProcessingJobs
            .AsNoTracking()
            .Where(j =>
                j.Status == JobStatus.Queued
                || (j.Status == JobStatus.Processing && j.UpdatedAt < staleThreshold));

        if (excludedJobIds.Count > 0)
        {
            query = query.Where(j => !excludedJobIds.Contains(j.Id));
        }

        if (saturatedOwners.Count > 0)
        {
            query = query.Where(j => !saturatedOwners.Contains(j.OwnerId));
        }

        if (saturatedProviders.Count > 0)
        {
            query = query.Where(j => !saturatedProviders.Contains(j.Provider.ToLower()));
        }

        return await query
            .OrderBy(j => j.CreatedAt)
            .ThenBy(j => j.Id)
            .Select(j => new JobCandidateDescriptor(j.Id, j.OwnerId, j.Provider, j.CreatedAt))
            .Take(pageSize)
            .ToListAsync(ct);
    }
}

internal sealed class ConcurrencySlotScheduler
{
    private readonly BackgroundWorkerConcurrencyOptions _options;
    private readonly ICandidateJobQuerySource _querySource;
    private readonly object _sync = new();
    private readonly Dictionary<Guid, SlotReservation> _activeSlots = new();
    private readonly Dictionary<Guid, int> _ownerCounts = new();
    private readonly Dictionary<string, int> _providerCounts = new(StringComparer.Ordinal);

    [ActivatorUtilitiesConstructor]
    public ConcurrencySlotScheduler(
        IOptions<BackgroundWorkerConcurrencyOptions> options,
        ICandidateJobQuerySource? querySource = null)
        : this((options ?? throw new ArgumentNullException(nameof(options))).Value, querySource)
    {
    }

    public ConcurrencySlotScheduler(
        BackgroundWorkerConcurrencyOptions options,
        ICandidateJobQuerySource? querySource = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options;
        _querySource = querySource ?? EfCandidateJobQuerySource.Instance;
    }

    public BackgroundWorkerConcurrencyOptions Options => _options;

    public static string NormalizeProvider(string? provider)
        => (provider ?? string.Empty).Trim().ToLowerInvariant();

    public int ActiveCount
    {
        get { lock (_sync) return _activeSlots.Count; }
    }

    public int AvailableGlobalSlots
    {
        get { lock (_sync) return Math.Max(0, _options.MaxConcurrentJobs - _activeSlots.Count); }
    }

    public bool HasActiveSlot(Guid jobId)
    {
        lock (_sync) return _activeSlots.ContainsKey(jobId);
    }

    public int GetOwnerActiveCount(Guid ownerId)
    {
        lock (_sync) return _ownerCounts.GetValueOrDefault(ownerId);
    }

    public int GetProviderActiveCount(string? provider)
    {
        var norm = NormalizeProvider(provider);
        lock (_sync) return _providerCounts.GetValueOrDefault(norm);
    }

    public bool TryReserveSlot(
        Guid jobId,
        Guid ownerId,
        string? provider,
        DateTime staleThreshold,
        out SlotReservation? reservation)
    {
        lock (_sync)
        {
            return TryReserveSlotLocked(jobId, ownerId, provider, staleThreshold, out reservation);
        }
    }

    public void ReleaseSlot(Guid jobId)
    {
        lock (_sync)
        {
            ReleaseSlotLocked(jobId);
        }
    }

    public void ReleaseSlots(IEnumerable<SlotReservation> reservations)
    {
        if (reservations is null)
        {
            return;
        }

        lock (_sync)
        {
            foreach (var reservation in reservations)
            {
                ReleaseSlotLocked(reservation.JobId);
            }
        }
    }

    public IReadOnlyList<SlotReservation> SelectAndReserveFromCandidates(
        IEnumerable<JobCandidateDescriptor> orderedCandidates,
        DateTime staleThreshold,
        int? maxToReserve = null)
    {
        ArgumentNullException.ThrowIfNull(orderedCandidates);

        lock (_sync)
        {
            var available = Math.Max(0, _options.MaxConcurrentJobs - _activeSlots.Count);
            var limit = maxToReserve.HasValue ? Math.Min(available, Math.Max(0, maxToReserve.Value)) : available;
            if (limit <= 0)
            {
                return Array.Empty<SlotReservation>();
            }

            var reserved = new List<SlotReservation>(limit);
            foreach (var candidate in orderedCandidates)
            {
                if (reserved.Count >= limit || _activeSlots.Count >= _options.MaxConcurrentJobs)
                {
                    break;
                }

                if (TryReserveSlotLocked(
                        candidate.JobId,
                        candidate.OwnerId,
                        candidate.Provider,
                        staleThreshold,
                        out var reservation)
                    && reservation is not null)
                {
                    reserved.Add(reservation);
                }
            }

            return reserved;
        }
    }

    public async Task<IReadOnlyList<SlotReservation>> ReserveEligibleCandidatesAsync(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        CancellationToken ct,
        int? maxToReserve = null)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        int targetCount;
        lock (_sync)
        {
            var available = Math.Max(0, _options.MaxConcurrentJobs - _activeSlots.Count);
            targetCount = maxToReserve.HasValue ? Math.Min(available, Math.Max(0, maxToReserve.Value)) : available;
        }

        if (targetCount <= 0)
        {
            return Array.Empty<SlotReservation>();
        }

        var staleThreshold = timeProvider.GetUtcNow().UtcDateTime - JobBatchPolicy.LeaseTimeout;
        var reserved = new List<SlotReservation>(targetCount);
        var transferredToCaller = false;

        try
        {
            var excludedJobIds = new HashSet<Guid>();
            var maxRounds = Math.Max(4, targetCount * 4);

            for (var round = 0; round < maxRounds && reserved.Count < targetCount; round++)
            {
                ct.ThrowIfCancellationRequested();

                var (freeGlobal, activeJobIds, saturatedOwners, saturatedProviders) = SnapshotConstraints();
                if (freeGlobal <= 0)
                {
                    break;
                }

                foreach (var id in activeJobIds)
                {
                    excludedJobIds.Add(id);
                }

                var remainingTarget = Math.Min(freeGlobal, targetCount - reserved.Count);
                var pageSize = Math.Clamp(remainingTarget * 8, 16, 64);

                var batch = await _querySource.FetchEligibleBatchAsync(
                    scopeFactory,
                    staleThreshold,
                    excludedJobIds,
                    saturatedOwners,
                    saturatedProviders,
                    pageSize,
                    round,
                    ct);

                if (batch.Count == 0)
                {
                    break;
                }

                var newlyReserved = SelectAndReserveFromCandidates(batch, staleThreshold, remainingTarget);
                if (newlyReserved.Count > 0)
                {
                    reserved.AddRange(newlyReserved);
                }

                foreach (var row in batch)
                {
                    excludedJobIds.Add(row.JobId);
                }

                if (batch.Count < pageSize)
                {
                    break;
                }
            }

            transferredToCaller = true;
            return reserved;
        }
        finally
        {
            if (!transferredToCaller && reserved.Count > 0)
            {
                ReleaseSlots(reserved);
            }
        }
    }

    private (int FreeGlobal, List<Guid> ActiveJobIds, List<Guid> SaturatedOwners, List<string> SaturatedProviders)
        SnapshotConstraints()
    {
        lock (_sync)
        {
            var freeGlobal = Math.Max(0, _options.MaxConcurrentJobs - _activeSlots.Count);
            var activeJobIds = _activeSlots.Keys.ToList();
            var saturatedOwners = _ownerCounts
                .Where(kv => kv.Value >= _options.MaxConcurrentJobsPerOwner)
                .Select(kv => kv.Key)
                .ToList();
            var saturatedProviders = _providerCounts
                .Where(kv => kv.Value >= _options.MaxConcurrentJobsPerProvider)
                .Select(kv => kv.Key)
                .ToList();

            return (freeGlobal, activeJobIds, saturatedOwners, saturatedProviders);
        }
    }

    private bool TryReserveSlotLocked(
        Guid jobId,
        Guid ownerId,
        string? provider,
        DateTime staleThreshold,
        out SlotReservation? reservation)
    {
        reservation = null;

        if (_activeSlots.Count >= _options.MaxConcurrentJobs || _activeSlots.ContainsKey(jobId))
        {
            return false;
        }

        var ownerCount = _ownerCounts.GetValueOrDefault(ownerId);
        if (ownerCount >= _options.MaxConcurrentJobsPerOwner)
        {
            return false;
        }

        var normProvider = NormalizeProvider(provider);
        var providerCount = _providerCounts.GetValueOrDefault(normProvider);
        if (providerCount >= _options.MaxConcurrentJobsPerProvider)
        {
            return false;
        }

        reservation = new SlotReservation(jobId, ownerId, normProvider, staleThreshold);
        _activeSlots[jobId] = reservation;
        _ownerCounts[ownerId] = ownerCount + 1;
        _providerCounts[normProvider] = providerCount + 1;
        return true;
    }

    private void ReleaseSlotLocked(Guid jobId)
    {
        if (!_activeSlots.Remove(jobId, out var slot))
        {
            return;
        }

        if (_ownerCounts.TryGetValue(slot.OwnerId, out var ownerCount))
        {
            if (ownerCount <= 1)
            {
                _ownerCounts.Remove(slot.OwnerId);
            }
            else
            {
                _ownerCounts[slot.OwnerId] = ownerCount - 1;
            }
        }

        if (_providerCounts.TryGetValue(slot.NormalizedProvider, out var providerCount))
        {
            if (providerCount <= 1)
            {
                _providerCounts.Remove(slot.NormalizedProvider);
            }
            else
            {
                _providerCounts[slot.NormalizedProvider] = providerCount - 1;
            }
        }
    }
}
