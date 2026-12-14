using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace GamingCafe.Api.Data;

internal static class DeviceWriteTransaction
{
    public static async Task<IDbContextTransaction?> BeginAsync(
        GamingCafeDbContext? db, string key, CancellationToken ct)
    {
        if (db?.Database.IsNpgsql() != true)
            return null;

        if (db.Database.CurrentTransaction != null)
        {
            await LockAsync(db, key, ct);
            return null;
        }

        var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await LockAsync(db, key, ct);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    public static Task LockAsync(GamingCafeDbContext db, string key, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
}
