using Logonexus.Core.Models;

namespace Logonexus.Module.Workspace.Services;

/// <summary>
/// Persistence boundary for Workspace provisioning, RBAC role lookup, and access checks (implemented in Logonexus.Api.Data).
/// </summary>
public interface IWorkspaceStore
{
    Task<Core.Models.Workspace> GetOrProvisionPersonalWorkspaceAsync(
        Guid ownerId,
        string? displayName,
        CancellationToken ct = default);

    Task<Core.Models.Workspace?> FindOwnedWorkspaceAsync(
        Guid workspaceId,
        Guid userId,
        CancellationToken ct = default);

    Task<WorkspaceRole?> GetMemberRoleAsync(
        Guid workspaceId,
        Guid userId,
        CancellationToken ct = default);
}
