using Microsoft.EntityFrameworkCore;

namespace Logonexus.Api.Data;

internal static class QueryableAccessExtensions
{
    /// <summary>
    /// Returns the workspace IDs where <paramref name="userId"/> is either the primary Owner or an invited WorkspaceMember.
    /// Evaluates cleanly in PostgreSQL (EXISTS/IN subquery) and EF Core InMemoryDatabase.
    /// </summary>
    public static IQueryable<Guid> AccessibleWorkspaceIds(this LogonexusDbContext db, Guid userId)
        => db.Workspaces
            .Where(w => w.OwnerId == userId || w.Members.Any(m => m.UserId == userId))
            .Select(w => w.Id);
}
