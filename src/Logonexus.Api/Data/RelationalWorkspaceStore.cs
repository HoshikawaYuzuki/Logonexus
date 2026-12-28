using Logonexus.Core.Models;
using Logonexus.Module.Workspace.Services;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Data;

internal sealed class RelationalWorkspaceStore(LogonexusDbContext db) : IWorkspaceStore
{
    public async Task<Workspace> GetOrProvisionPersonalWorkspaceAsync(
        Guid ownerId,
        string? displayName,
        CancellationToken ct = default)
    {
        var existing = await db.Workspaces
            .FirstOrDefaultAsync(w => w.OwnerId == ownerId && w.IsPersonal, ct);
        if (existing is not null)
        {
            return existing;
        }

        var now = DateTime.UtcNow;
        var label = string.IsNullOrWhiteSpace(displayName)
            ? "Personal Workspace"
            : $"{displayName.Trim()}'s Workspace";
        if (label.Length > 200)
        {
            label = label[..200];
        }

        var workspace = new Workspace
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            Name = label,
            IsPersonal = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        var member = new WorkspaceMember
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspace.Id,
            UserId = ownerId,
            Role = WorkspaceRole.Owner,
            JoinedAt = now
        };

        db.Workspaces.Add(workspace);
        db.WorkspaceMembers.Add(member);

        try
        {
            await db.SaveChangesAsync(ct);
            return workspace;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var raced = await db.Workspaces
                .FirstOrDefaultAsync(w => w.OwnerId == ownerId && w.IsPersonal, ct);
            if (raced is not null)
            {
                return raced;
            }
            throw;
        }
    }

    public async Task<Workspace?> FindOwnedWorkspaceAsync(Guid workspaceId, Guid userId, CancellationToken ct = default)
        => await db.Workspaces
            .AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == workspaceId && w.OwnerId == userId, ct);

    public async Task<WorkspaceRole?> GetMemberRoleAsync(Guid workspaceId, Guid userId, CancellationToken ct = default)
    {
        var row = await db.Workspaces
            .AsNoTracking()
            .Where(w => w.Id == workspaceId)
            .Select(w => new
            {
                IsPrimaryOwner = w.OwnerId == userId,
                MemberRole = w.Members
                    .Where(m => m.UserId == userId)
                    .Select(m => (WorkspaceRole?)m.Role)
                    .FirstOrDefault()
            })
            .FirstOrDefaultAsync(ct);

        if (row is null)
        {
            return null;
        }

        if (row.IsPrimaryOwner)
        {
            return WorkspaceRole.Owner;
        }

        return row.MemberRole;
    }
}
