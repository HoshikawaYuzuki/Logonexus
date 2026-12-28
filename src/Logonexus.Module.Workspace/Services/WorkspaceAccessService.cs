using Logonexus.Core.Models;

namespace Logonexus.Module.Workspace.Services;

/// <summary>
/// Workspace RBAC verification service (OwnerId fallback + WorkspaceMember role matrix in LOGONEXUS-06).
/// </summary>
public sealed class WorkspaceAccessService(IWorkspaceStore store)
{
    public Task<WorkspaceRole?> GetMemberRoleAsync(Guid workspaceId, Guid userId, CancellationToken ct = default)
        => store.GetMemberRoleAsync(workspaceId, userId, ct);

    public async Task<bool> CanAccessWorkspaceAsync(Guid workspaceId, Guid userId, CancellationToken ct = default)
        => await store.GetMemberRoleAsync(workspaceId, userId, ct) is not null;

    public async Task<bool> CanWriteWorkspaceAsync(Guid workspaceId, Guid userId, CancellationToken ct = default)
        => await store.GetMemberRoleAsync(workspaceId, userId, ct) is WorkspaceRole.Owner or WorkspaceRole.Editor;

    public async Task<bool> IsWorkspaceOwnerAsync(Guid workspaceId, Guid userId, CancellationToken ct = default)
        => await store.GetMemberRoleAsync(workspaceId, userId, ct) == WorkspaceRole.Owner;
}
