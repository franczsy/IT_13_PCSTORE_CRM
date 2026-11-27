using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;

namespace Printcconnect.api.Sales;

// Phase 8C: atomic primitives for branch-level stock. All callers run these inside their own transaction.
//
// Lock order used everywhere (prevents lock-order deadlocks between sales, transfers and Set Stock):
//   1. Branches row (shared, HOLDLOCK) -- keeps the branch active until commit
//   2. BranchInventories rows, in (ProductId, BranchId) order
//   3. Inventories row (company total)
public static class BranchStock
{
    // Re-checks inside the transaction that the branch is active and holds a shared lock on it until commit,
    // so a concurrent "deactivate branch" cannot slip in between the check and the stock change.
    public static async Task<bool> IsActiveLockedAsync(TenantCrmDbContext db, int branchId, CancellationToken ct)
    {
        var active = await db.Database
            .SqlQuery<bool>($"SELECT IsActive AS [Value] FROM dbo.Branches WITH (HOLDLOCK, ROWLOCK) WHERE BranchId = {branchId}")
            .ToListAsync(ct);
        return active.Count == 1 && active[0];
    }

    // Creates the (branch, product, bucket) balance row with 0 if it does not exist. HOLDLOCK makes the
    // existence check and the insert atomic; the unique index is the final guard.
    public static Task EnsureRowAsync(TenantCrmDbContext db, int branchId, int productId, string bucket, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($@"
INSERT INTO dbo.BranchInventories (BranchId, ProductId, Bucket, Quantity, UpdatedAt)
SELECT {branchId}, {productId}, {bucket}, 0, SYSUTCDATETIME()
WHERE NOT EXISTS (SELECT 1 FROM dbo.BranchInventories WITH (UPDLOCK, HOLDLOCK)
                  WHERE BranchId = {branchId} AND ProductId = {productId} AND Bucket = {bucket});", ct);

    // Atomic conditional decrement: succeeds only if the branch bucket holds at least qty. Returns false otherwise.
    public static async Task<bool> TryDecrementAsync(TenantCrmDbContext db, int branchId, int productId, string bucket,
        decimal qty, DateTime now, CancellationToken ct) =>
        await db.BranchInventories
            .Where(b => b.BranchId == branchId && b.ProductId == productId && b.Bucket == bucket && b.Quantity >= qty)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Quantity, b => b.Quantity - qty).SetProperty(b => b.UpdatedAt, now), ct) == 1;

    public static async Task IncrementAsync(TenantCrmDbContext db, int branchId, int productId, string bucket,
        decimal qty, DateTime now, CancellationToken ct)
    {
        await EnsureRowAsync(db, branchId, productId, bucket, ct);
        var rows = await db.BranchInventories
            .Where(b => b.BranchId == branchId && b.ProductId == productId && b.Bucket == bucket)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Quantity, b => b.Quantity + qty).SetProperty(b => b.UpdatedAt, now), ct);
        if (rows != 1) throw new InvalidOperationException($"Branch stock row missing for branch {branchId}, product {productId}.");
    }

    // Balance as seen inside the current transaction (we hold the row lock after a change).
    public static async Task<decimal> BalanceAsync(TenantCrmDbContext db, int branchId, int productId, string bucket, CancellationToken ct) =>
        await db.BranchInventories.Where(b => b.BranchId == branchId && b.ProductId == productId && b.Bucket == bucket)
            .Select(b => (decimal?)b.Quantity).FirstOrDefaultAsync(ct) ?? 0m;

    public static async Task<Dictionary<int, decimal>> AvailableAsync(TenantCrmDbContext db, int branchId, IEnumerable<int> productIds, CancellationToken ct)
    {
        var ids = productIds.ToList();
        return await db.BranchInventories.AsNoTracking()
            .Where(b => b.BranchId == branchId && b.Bucket == StockBuckets.Available && ids.Contains(b.ProductId))
            .ToDictionaryAsync(b => b.ProductId, b => b.Quantity, ct);
    }

    public static bool IsUniqueViolation(Exception ex) =>
        (ex as SqlException ?? ex.InnerException as SqlException) is { Number: 2601 or 2627 };

    public static bool IsDeadlock(Exception ex) =>
        (ex as SqlException ?? ex.InnerException as SqlException)?.Number == 1205;

    // Runs an operation, retrying on SQL Server deadlock (1205) up to 3 attempts.
    public static async Task<T> WithDeadlockRetryAsync<T>(TenantCrmDbContext db, Func<Task<T>> operation, ILogger log)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await operation(); }
            catch (Exception ex) when (attempt < 3 && IsDeadlock(ex))
            {
                log.LogWarning("Deadlock (attempt {Attempt}); retrying.", attempt);
                db.ChangeTracker.Clear();
            }
        }
    }
}
