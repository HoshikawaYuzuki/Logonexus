using System.Collections.Concurrent;

namespace Logonexus.Api.Application.Workspace;

// Process-local heartbeat state. Membership is always validated by the application service.
internal sealed class WorkspacePresenceTracker(TimeProvider clock)
{
    private readonly ConcurrentDictionary<(Guid Workspace, Guid User), DateTime> entries = new();
    private long nextPruneTicks;

    internal DateTime UtcNow => clock.GetUtcNow().UtcDateTime;
    internal int Count => entries.Count;

    internal void Touch(Guid workspaceId, Guid userId) => entries[(workspaceId, userId)] = UtcNow;

    internal DateTime? LastSeen(Guid workspaceId, Guid userId)
        => entries.TryGetValue((workspaceId, userId), out var seen) && seen >= UtcNow.AddSeconds(-90) ? seen : null;

    internal void Prune()
    {
        var now = UtcNow;
        var scheduled = Volatile.Read(ref nextPruneTicks);
        if (now.Ticks < scheduled || Interlocked.CompareExchange(ref nextPruneTicks, now.AddSeconds(60).Ticks, scheduled) != scheduled)
            return;
        foreach (var entry in entries)
            if (entry.Value < now.AddSeconds(-90))
                ((ICollection<KeyValuePair<(Guid Workspace, Guid User), DateTime>>)entries).Remove(entry);
    }
}
