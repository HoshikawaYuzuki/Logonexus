using System.Security.Cryptography;
using Logonexus.Module.Identity.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Logonexus.Api.Data;

public partial class LogonexusDbContext
{
    private const int AccountIdSaveAttempts = 10;

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        for (var attempt = 0; ; attempt++)
        {
            AssignAccountIds();
            try
            {
                return base.SaveChanges(acceptAllChangesOnSuccess);
            }
            catch (DbUpdateException exception) when (attempt < AccountIdSaveAttempts - 1 && IsAccountIdCollision(exception))
            {
                ResetPendingAccountIds();
            }
        }
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            await AssignAccountIdsAsync(cancellationToken);
            try
            {
                return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            }
            catch (DbUpdateException exception) when (attempt < AccountIdSaveAttempts - 1 && IsAccountIdCollision(exception))
            {
                ResetPendingAccountIds();
            }
        }
    }

    private List<ApplicationUser> PendingUsers() => ChangeTracker.Entries<ApplicationUser>()
        .Where(entry => entry.State == EntityState.Added)
        .Select(entry => entry.Entity).ToList();

    private void AssignAccountIds()
    {
        var pending = PendingUsers();
        var reserved = pending.Where(user => user.AccountId != 0).Select(user => user.AccountId).ToHashSet();
        foreach (var user in pending.Where(user => user.AccountId == 0))
        {
            int candidate;
            do { candidate = RandomNumberGenerator.GetInt32(10000000, 100000000); }
            while (reserved.Contains(candidate) || Users.AsNoTracking().Any(existing => existing.AccountId == candidate));
            user.AccountId = candidate;
            reserved.Add(candidate);
        }
    }

    private async Task AssignAccountIdsAsync(CancellationToken cancellationToken)
    {
        var pending = PendingUsers();
        var reserved = pending.Where(user => user.AccountId != 0).Select(user => user.AccountId).ToHashSet();
        foreach (var user in pending.Where(user => user.AccountId == 0))
        {
            int candidate;
            do { candidate = RandomNumberGenerator.GetInt32(10000000, 100000000); }
            while (reserved.Contains(candidate) || await Users.AsNoTracking().AnyAsync(existing => existing.AccountId == candidate, cancellationToken));
            user.AccountId = candidate;
            reserved.Add(candidate);
        }
    }

    private void ResetPendingAccountIds()
    {
        foreach (var user in PendingUsers()) user.AccountId = 0;
    }

    private static bool IsAccountIdCollision(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "IX_AspNetUsers_AccountId"
        };
}
