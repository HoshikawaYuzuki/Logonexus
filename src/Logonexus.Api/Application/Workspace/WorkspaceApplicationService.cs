using Logonexus.Api.Application.Common;
using Logonexus.Api.Contracts;
using Logonexus.Api.Data;
using Logonexus.Core.Interfaces;
using Logonexus.Core.Models;
using Logonexus.Module.Workspace.Services;
using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Application.Workspace;

internal sealed class WorkspaceApplicationService(
    LogonexusDbContext db,
    WorkspaceProvisioner provisioner,
    WorkspaceAccessService accessService,
    IAiUsageQuotaService quotaService)
{
    // Heartbeats are process-local and expire quickly after a browser stops reporting activity.
    private static readonly WorkspacePresenceTracker Presence = new(TimeProvider.System);

    public async Task<UseCaseResult<IReadOnlyList<WorkspacePresenceDto>>> GetPresenceAsync(
        Guid userId, Guid workspaceId, bool heartbeat, CancellationToken ct)
    {
        var result = await ListMembersAsync(userId, workspaceId, ct);
        if (!result.IsSuccess)
            return UseCaseResult<IReadOnlyList<WorkspacePresenceDto>>.NotFound("Workspace not found.");
        if (heartbeat) Presence.Touch(workspaceId, userId);
        Presence.Prune();
        var online = result.Value!
            .Select(m => (Member: m, LastSeen: Presence.LastSeen(workspaceId, m.UserId)))
            .Where(x => x.LastSeen.HasValue)
            .OrderByDescending(x => x.LastSeen)
            .Select(x => new WorkspacePresenceDto(x.Member.UserId, x.Member.Email, x.Member.DisplayName, x.Member.Role, x.LastSeen!.Value))
            .ToList();
        return UseCaseResult<IReadOnlyList<WorkspacePresenceDto>>.Ok(online);
    }

    public async Task<UseCaseResult<IReadOnlyList<WorkspaceMemberCandidateDto>>> SearchMemberCandidatesAsync(
        Guid userId, Guid workspaceId, string? query, CancellationToken ct)
    {
        var role = await accessService.GetMemberRoleAsync(workspaceId, userId, ct);
        if (role is null)
            return UseCaseResult<IReadOnlyList<WorkspaceMemberCandidateDto>>.NotFound("Workspace not found.");
        if (role != WorkspaceRole.Owner)
            return UseCaseResult<IReadOnlyList<WorkspaceMemberCandidateDto>>.Forbidden("Only workspace owners can invite members.");
        if (await db.Workspaces.AnyAsync(w => w.Id == workspaceId && w.IsPersonal, ct))
            return UseCaseResult<IReadOnlyList<WorkspaceMemberCandidateDto>>.BadRequest("Personal workspaces cannot invite members.");
        var term = query?.Trim().ToUpperInvariant() ?? string.Empty;
        if (term.Length == 0 || term.Length > 256)
            return UseCaseResult<IReadOnlyList<WorkspaceMemberCandidateDto>>.Ok(Array.Empty<WorkspaceMemberCandidateDto>());
        var candidates = await db.Users.AsNoTracking()
            .Where(u => u.EmailConfirmed && !u.IsDisabled)
            .Where(u => u.Id != userId && !db.WorkspaceMembers.Any(m => m.WorkspaceId == workspaceId && m.UserId == u.Id))
            .Where(u => u.DisplayName.ToUpper().Contains(term) || (u.Email != null && u.Email.ToUpper().Contains(term)))
            .OrderByDescending(u => u.NormalizedEmail == term || (u.Email != null && u.Email.ToUpper() == term))
            .ThenBy(u => u.DisplayName).ThenBy(u => u.Email).Take(10)
            .Select(u => new WorkspaceMemberCandidateDto(u.Id, u.DisplayName, u.Email ?? string.Empty))
            .ToListAsync(ct);
        return UseCaseResult<IReadOnlyList<WorkspaceMemberCandidateDto>>.Ok(candidates);
    }

    public const int MaxOwnedWorkspacesPerUser = 25;

    public async Task<IReadOnlyList<WorkspaceDto>> ListWorkspacesAsync(
        Guid userId,
        string? displayName,
        CancellationToken ct)
    {
        await provisioner.EnsurePersonalWorkspaceAsync(userId, displayName, ct);

        var rows = await db.Workspaces
            .AsNoTracking()
            .Where(w => w.OwnerId == userId || w.Members.Any(m => m.UserId == userId))
            .Select(w => new
            {
                Workspace = w,
                MemberCount = w.Members.Count,
                MemberRole = w.Members
                    .Where(m => m.UserId == userId)
                    .Select(m => (WorkspaceRole?)m.Role)
                    .FirstOrDefault()
            })
            .OrderByDescending(x => x.Workspace.IsPersonal)
            .ThenBy(x => x.Workspace.CreatedAt)
            .ToListAsync(ct);

        return rows.Select(x => WorkspaceDtoMapper.ToDto(
            x.Workspace,
            x.Workspace.OwnerId == userId ? WorkspaceRole.Owner : (x.MemberRole ?? WorkspaceRole.Viewer),
            Math.Max(1, x.MemberCount))).ToList();
    }

    public async Task<UseCaseResult<WorkspaceDto>> CreateWorkspaceAsync(
        Guid ownerId,
        string? name,
        CancellationToken ct)
    {
        var titleCheck = WorkspaceValidation.ValidateRequiredTitle(
            name,
            "Workspace name",
            WorkspaceValidation.MaxWorkspaceNameLength);
        if (!titleCheck.Succeeded)
        {
            return UseCaseResult<WorkspaceDto>.BadRequest(titleCheck.ErrorMessage!);
        }

        var ownedCount = await db.Workspaces
            .AsNoTracking()
            .CountAsync(w => w.OwnerId == ownerId, ct);
        if (ownedCount >= MaxOwnedWorkspacesPerUser)
        {
            return UseCaseResult<WorkspaceDto>.BadRequest(
                $"Maximum workspace limit ({MaxOwnedWorkspacesPerUser}) reached.",
                errorCode: "WorkspaceLimitReached");
        }

        var now = DateTime.UtcNow;
        var ws = new Core.Models.Workspace
        {
            Id = Guid.NewGuid(),
            OwnerId = ownerId,
            Name = titleCheck.Value!,
            IsPersonal = false,
            CreatedAt = now,
            UpdatedAt = now
        };

        var ownerMember = new WorkspaceMember
        {
            Id = Guid.NewGuid(),
            WorkspaceId = ws.Id,
            UserId = ownerId,
            Role = WorkspaceRole.Owner,
            JoinedAt = now
        };

        db.Workspaces.Add(ws);
        db.WorkspaceMembers.Add(ownerMember);
        await db.SaveChangesAsync(ct);

        return UseCaseResult<WorkspaceDto>.Created(
            $"/api/workspaces/{ws.Id}",
            WorkspaceDtoMapper.ToDto(ws, WorkspaceRole.Owner, 1));
    }

    public async Task<UseCaseResult<WorkspaceDto>> UpdateWorkspaceAsync(
        Guid userId,
        Guid workspaceId,
        string? name,
        CancellationToken ct)
    {
        var role = await accessService.GetMemberRoleAsync(workspaceId, userId, ct);
        if (role is null)
        {
            return UseCaseResult<WorkspaceDto>.NotFound("Workspace not found.");
        }

        if (role != WorkspaceRole.Owner)
        {
            return UseCaseResult<WorkspaceDto>.Forbidden(
                "Only workspace owners can update workspace settings.",
                errorCode: "WorkspaceOwnerRequired");
        }

        var workspace = await db.Workspaces.FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (workspace is null)
        {
            return UseCaseResult<WorkspaceDto>.NotFound("Workspace not found.");
        }

        var titleCheck = WorkspaceValidation.ValidateRequiredTitle(
            name,
            "Workspace name",
            WorkspaceValidation.MaxWorkspaceNameLength);
        if (!titleCheck.Succeeded)
        {
            return UseCaseResult<WorkspaceDto>.BadRequest(titleCheck.ErrorMessage!);
        }

        workspace.Name = titleCheck.Value!;
        workspace.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        var memberCount = await db.WorkspaceMembers.CountAsync(m => m.WorkspaceId == workspaceId, ct);
        return UseCaseResult<WorkspaceDto>.Ok(WorkspaceDtoMapper.ToDto(workspace, WorkspaceRole.Owner, Math.Max(1, memberCount)));
    }

    public async Task<UseCaseResult<object>> DeleteWorkspaceAsync(
        Guid userId,
        Guid workspaceId,
        CancellationToken ct)
    {
        var role = await accessService.GetMemberRoleAsync(workspaceId, userId, ct);
        if (role is null)
        {
            return UseCaseResult<object>.NotFound("Workspace not found.");
        }

        if (role != WorkspaceRole.Owner)
        {
            return UseCaseResult<object>.Forbidden(
                "Only workspace owners can delete a workspace.",
                errorCode: "WorkspaceOwnerRequired");
        }

        var workspace = await db.Workspaces.FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (workspace is null)
        {
            return UseCaseResult<object>.NotFound("Workspace not found.");
        }

        if (workspace.IsPersonal)
        {
            return UseCaseResult<object>.BadRequest(
                "Personal workspaces cannot be deleted.",
                errorCode: "CannotDeletePersonalWorkspace");
        }

        db.Workspaces.Remove(workspace);
        await db.SaveChangesAsync(ct);

        return UseCaseResult<object>.Ok(new { id = workspaceId, deleted = true });
    }

    public async Task<UseCaseResult<IReadOnlyList<WorkspaceMemberDto>>> ListMembersAsync(
        Guid userId,
        Guid workspaceId,
        CancellationToken ct)
    {
        var role = await accessService.GetMemberRoleAsync(workspaceId, userId, ct);
        if (role is null)
        {
            return UseCaseResult<IReadOnlyList<WorkspaceMemberDto>>.NotFound("Workspace not found.");
        }

        var ws = await db.Workspaces
            .AsNoTracking()
            .Where(w => w.Id == workspaceId)
            .Select(w => new { w.Id, w.OwnerId, w.CreatedAt })
            .FirstOrDefaultAsync(ct);
        if (ws is null)
        {
            return UseCaseResult<IReadOnlyList<WorkspaceMemberDto>>.NotFound("Workspace not found.");
        }

        var members = await (
            from m in db.WorkspaceMembers.AsNoTracking()
            join u in db.Users.AsNoTracking() on m.UserId equals u.Id
            where m.WorkspaceId == workspaceId
            orderby m.Role, m.JoinedAt
            select new WorkspaceMemberDto(
                m.Id,
                m.WorkspaceId,
                m.UserId,
                u.Email ?? string.Empty,
                u.DisplayName,
                m.Role.ToString(),
                m.JoinedAt))
            .ToListAsync(ct);

        // Defensive fallback for legacy workspaces created directly in tests without a primary owner WorkspaceMember row
        if (members.All(m => m.UserId != ws.OwnerId))
        {
            var ownerUser = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == ws.OwnerId)
                .Select(u => new { Email = u.Email ?? string.Empty, u.DisplayName })
                .FirstOrDefaultAsync(ct);

            if (ownerUser is not null)
            {
                members.Insert(0, new WorkspaceMemberDto(
                    Guid.Empty,
                    ws.Id,
                    ws.OwnerId,
                    ownerUser.Email,
                    ownerUser.DisplayName,
                    WorkspaceRole.Owner.ToString(),
                    ws.CreatedAt));
            }
        }

        return UseCaseResult<IReadOnlyList<WorkspaceMemberDto>>.Ok(members);
    }

    public async Task<UseCaseResult<WorkspaceMemberDto>> InviteMemberAsync(
        Guid actorUserId,
        Guid workspaceId,
        string? email,
        string? rawRole,
        CancellationToken ct)
    {
        var actorRole = await accessService.GetMemberRoleAsync(workspaceId, actorUserId, ct);
        if (actorRole is null)
        {
            return UseCaseResult<WorkspaceMemberDto>.NotFound("Workspace not found.");
        }

        if (actorRole != WorkspaceRole.Owner)
        {
            return UseCaseResult<WorkspaceMemberDto>.Forbidden(
                "Only workspace owners can invite or manage members.",
                errorCode: "WorkspaceOwnerRequired");
        }

        if (string.IsNullOrWhiteSpace(email) || email.Trim().Length > 256)
        {
            return UseCaseResult<WorkspaceMemberDto>.BadRequest("Valid member email is required.");
        }

        var trimmedEmail = email.Trim();
        var normalizedUpper = trimmedEmail.ToUpperInvariant();

        if (!TryParseAssignableRole(rawRole, out var targetRole, out var roleErr))
        {
            return UseCaseResult<WorkspaceMemberDto>.BadRequest(roleErr!);
        }

        var targetUser = await db.Users
            .AsNoTracking()
            .Where(u => u.EmailConfirmed && !u.IsDisabled)
            .Where(u => u.NormalizedEmail == normalizedUpper
                || (u.Email != null && u.Email.ToUpper() == normalizedUpper))
            .Select(u => new { u.Id, Email = u.Email ?? trimmedEmail, u.DisplayName })
            .FirstOrDefaultAsync(ct);

        if (targetUser is null)
        {
            return UseCaseResult<WorkspaceMemberDto>.NotFound(
                "No verified account found. Ask your teammate to verify their email from Account settings or sign in with Google first.");
        }

        var wsOwnerId = await db.Workspaces
            .AsNoTracking()
            .Where(w => w.Id == workspaceId)
            .Select(w => w.OwnerId)
            .FirstOrDefaultAsync(ct);

        var alreadyMember = targetUser.Id == wsOwnerId
            || await db.WorkspaceMembers
                .AsNoTracking()
                .AnyAsync(m => m.WorkspaceId == workspaceId && m.UserId == targetUser.Id, ct);

        if (alreadyMember)
        {
            return UseCaseResult<WorkspaceMemberDto>.Conflict(
                "User is already a member of this workspace.",
                errorCode: "AlreadyWorkspaceMember");
        }

        var member = new WorkspaceMember
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            UserId = targetUser.Id,
            Role = targetRole,
            JoinedAt = DateTime.UtcNow
        };

        db.WorkspaceMembers.Add(member);
        await db.SaveChangesAsync(ct);

        var dto = new WorkspaceMemberDto(
            member.Id,
            member.WorkspaceId,
            member.UserId,
            targetUser.Email,
            targetUser.DisplayName,
            member.Role.ToString(),
            member.JoinedAt);

        return UseCaseResult<WorkspaceMemberDto>.Created($"/api/workspaces/{workspaceId}/members/{member.UserId}", dto);
    }

    public async Task<UseCaseResult<WorkspaceMemberDto>> UpdateMemberRoleAsync(
        Guid actorUserId,
        Guid workspaceId,
        Guid memberUserId,
        string? rawRole,
        CancellationToken ct)
    {
        var actorRole = await accessService.GetMemberRoleAsync(workspaceId, actorUserId, ct);
        if (actorRole is null)
        {
            return UseCaseResult<WorkspaceMemberDto>.NotFound("Workspace not found.");
        }

        if (actorRole != WorkspaceRole.Owner)
        {
            return UseCaseResult<WorkspaceMemberDto>.Forbidden(
                "Only workspace owners can change member roles.",
                errorCode: "WorkspaceOwnerRequired");
        }

        if (!TryParseAssignableRole(rawRole, out var targetRole, out var roleErr))
        {
            return UseCaseResult<WorkspaceMemberDto>.BadRequest(roleErr!);
        }

        var wsOwnerId = await db.Workspaces
            .AsNoTracking()
            .Where(w => w.Id == workspaceId)
            .Select(w => w.OwnerId)
            .FirstOrDefaultAsync(ct);

        if (memberUserId == wsOwnerId)
        {
            return UseCaseResult<WorkspaceMemberDto>.BadRequest(
                "The primary workspace owner's role cannot be changed.",
                errorCode: "CannotModifyPrimaryOwner");
        }

        var member = await db.WorkspaceMembers
            .FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.UserId == memberUserId, ct);
        if (member is null)
        {
            return UseCaseResult<WorkspaceMemberDto>.NotFound("Workspace member not found.");
        }

        member.Role = targetRole;
        await db.SaveChangesAsync(ct);

        var user = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == member.UserId)
            .Select(u => new { Email = u.Email ?? string.Empty, u.DisplayName })
            .FirstAsync(ct);

        return UseCaseResult<WorkspaceMemberDto>.Ok(new WorkspaceMemberDto(
            member.Id,
            member.WorkspaceId,
            member.UserId,
            user.Email,
            user.DisplayName,
            member.Role.ToString(),
            member.JoinedAt));
    }

    public async Task<UseCaseResult<object>> RemoveMemberAsync(
        Guid actorUserId,
        Guid workspaceId,
        Guid memberUserId,
        CancellationToken ct)
    {
        var actorRole = await accessService.GetMemberRoleAsync(workspaceId, actorUserId, ct);
        if (actorRole is null)
        {
            return UseCaseResult<object>.NotFound("Workspace not found.");
        }

        if (actorRole != WorkspaceRole.Owner && actorUserId != memberUserId)
        {
            return UseCaseResult<object>.Forbidden(
                "Only workspace owners can remove other members.",
                errorCode: "WorkspaceOwnerRequired");
        }

        var wsOwnerId = await db.Workspaces
            .AsNoTracking()
            .Where(w => w.Id == workspaceId)
            .Select(w => w.OwnerId)
            .FirstOrDefaultAsync(ct);

        if (memberUserId == wsOwnerId)
        {
            return UseCaseResult<object>.BadRequest(
                "The primary workspace owner cannot be removed or leave.",
                errorCode: "CannotRemovePrimaryOwner");
        }

        var member = await db.WorkspaceMembers
            .FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.UserId == memberUserId, ct);
        if (member is null)
        {
            return UseCaseResult<object>.NotFound("Workspace member not found.");
        }

        db.WorkspaceMembers.Remove(member);
        await db.SaveChangesAsync(ct);

        return UseCaseResult<object>.Ok(new { workspaceId, userId = memberUserId, removed = true });
    }

    public async Task<UseCaseResult<WorkspaceQuotaDto>> GetWorkspaceQuotaAsync(
        Guid actorUserId,
        Guid workspaceId,
        CancellationToken ct)
    {
        var actorRole = await accessService.GetMemberRoleAsync(workspaceId, actorUserId, ct);
        if (actorRole is null)
        {
            return UseCaseResult<WorkspaceQuotaDto>.NotFound("Workspace not found.");
        }

        var snap = await quotaService.GetWorkspaceQuotaSnapshotAsync(workspaceId, ct);
        return UseCaseResult<WorkspaceQuotaDto>.Ok(ToQuotaDto(snap));
    }

    public async Task<UseCaseResult<WorkspaceQuotaDto>> UpdateWorkspaceQuotaAsync(
        Guid actorUserId,
        Guid workspaceId,
        int dailyRequestsLimit,
        int dailyTokensLimit,
        CancellationToken ct)
    {
        var actorRole = await accessService.GetMemberRoleAsync(workspaceId, actorUserId, ct);
        if (actorRole is null)
        {
            return UseCaseResult<WorkspaceQuotaDto>.NotFound("Workspace not found.");
        }

        if (actorRole != WorkspaceRole.Owner)
        {
            return UseCaseResult<WorkspaceQuotaDto>.Forbidden(
                "Only workspace owners can configure workspace AI quota limits.",
                errorCode: "WorkspaceOwnerRequired");
        }

        if (dailyRequestsLimit <= 0 || dailyTokensLimit <= 0)
        {
            return UseCaseResult<WorkspaceQuotaDto>.BadRequest("Workspace AI quota limits must be positive integers.");
        }

        var updated = await quotaService.UpdateWorkspaceQuotaLimitsAsync(
            workspaceId,
            dailyRequestsLimit,
            dailyTokensLimit,
            ct);

        return UseCaseResult<WorkspaceQuotaDto>.Ok(ToQuotaDto(updated));
    }

    private static WorkspaceQuotaDto ToQuotaDto(WorkspaceAiQuotaSnapshot snap) => new(
        snap.WorkspaceId,
        snap.UsageDateUtc.ToString("yyyy-MM-dd"),
        snap.DailyRequestsUsed,
        snap.DailyRequestsLimit,
        snap.DailyTokensUsed,
        snap.DailyTokensLimit,
        snap.AiServiceEnabled);

    private static bool TryParseAssignableRole(string? rawRole, out WorkspaceRole parsedRole, out string? error)
    {
        parsedRole = WorkspaceRole.Viewer;
        error = null;

        if (string.IsNullOrWhiteSpace(rawRole))
        {
            error = "Member role is required ('Editor' or 'Viewer').";
            return false;
        }

        var normalized = rawRole.Trim();
        if (string.Equals(normalized, nameof(WorkspaceRole.Editor), StringComparison.OrdinalIgnoreCase))
        {
            parsedRole = WorkspaceRole.Editor;
            return true;
        }

        if (string.Equals(normalized, nameof(WorkspaceRole.Viewer), StringComparison.OrdinalIgnoreCase))
        {
            parsedRole = WorkspaceRole.Viewer;
            return true;
        }

        error = "Invalid member role. Assignable roles are 'Editor' or 'Viewer'.";
        return false;
    }
}
