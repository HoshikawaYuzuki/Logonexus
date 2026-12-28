namespace Logonexus.Module.Workspace.Services;

/// <summary>
/// Ensures each user has a default Personal Workspace ready on first document/task/workspace interaction.
/// </summary>
public sealed class WorkspaceProvisioner(IWorkspaceStore store)
{
    public Task<Core.Models.Workspace> EnsurePersonalWorkspaceAsync(
        Guid ownerId,
        string? ownerDisplayName = null,
        CancellationToken ct = default)
        => store.GetOrProvisionPersonalWorkspaceAsync(ownerId, ownerDisplayName, ct);
}
