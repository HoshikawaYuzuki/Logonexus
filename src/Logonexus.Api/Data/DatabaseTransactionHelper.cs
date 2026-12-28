using System.Data;
using Logonexus.Api.Application.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Logonexus.Api.Data;

/// <summary>
/// Isolates EF relational vs non-relational transaction lifecycle semantics behind one cohesive persistence helper.
/// </summary>
internal static class DatabaseTransactionHelper
{
    public static async Task<IDbContextTransaction?> BeginTransactionIfRelationalAsync(
        LogonexusDbContext db,
        CancellationToken ct = default)
        => db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(ct)
            : null;

    public static async Task<IDbContextTransaction?> BeginTransactionIfRelationalAsync(
        LogonexusDbContext db,
        IsolationLevel isolationLevel,
        CancellationToken ct = default)
        => db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(isolationLevel, ct)
            : null;

    public static async Task PersistStagedUploadAsync(
        LogonexusDbContext db,
        Guid documentCollectionId,
        IUploadTransactionHook hook,
        Action<IDbContextTransaction?> setActiveTransaction,
        Action onBeforeSaveStage,
        Action onCommitAttemptStage,
        CancellationToken ct)
    {
        if (db.Database.IsRelational())
        {
            onBeforeSaveStage();
            var tx = await db.Database.BeginTransactionAsync(ct);
            setActiveTransaction(tx);
            await db.SaveChangesAsync(ct);

            await hook.OnBeforeCommitAsync(documentCollectionId, ct);

            ct.ThrowIfCancellationRequested();
            onCommitAttemptStage();

            await hook.CustomCommitAsync(() => tx.CommitAsync(ct), tx, db, documentCollectionId, ct);
            return;
        }

        await hook.OnBeforeCommitAsync(documentCollectionId, ct);

        ct.ThrowIfCancellationRequested();
        onCommitAttemptStage();

        await hook.CustomCommitAsync(() => db.SaveChangesAsync(ct), null, db, documentCollectionId, ct);
    }
}
