using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;

namespace Printcconnect.api.Sales;

public abstract record StockSetResult
{
    public sealed record Ok(int InventoryId, int ProductId, int BranchId, decimal BranchQuantity, decimal QuantityOnHand,
        decimal ReorderLevel, decimal Change) : StockSetResult;
    public sealed record Invalid(string Message) : StockSetResult;
    public sealed record NotFound(string Message) : StockSetResult;
    public sealed record Conflict(string Message) : StockSetResult;
}

// Phase 8B/8C: manual stock count ("Set Stock") for ONE branch. In one transaction:
//   * the branch's Available quantity is set to the counted value (row locked with UPDLOCK),
//   * the company-wide total Inventories.QuantityOnHand changes by the same delta,
//   * an Adjustment / StockCreated movement records before -> after at that branch.
// Other branches are never affected by a count at this branch.
public sealed class InventoryLedger(ILogger<InventoryLedger> log)
{
    // expectedQuantity (optional, Phase 8D UI): the branch quantity the user saw. If the branch quantity changed
    // since (e.g. a concurrent sale or transfer), nothing is saved and Conflict is returned, so the displayed
    // "difference" is always truthful. Set Stock remains ABSOLUTE: the result equals quantityOnHand.
    public async Task<StockSetResult> SetStockAsync(TenantCrmDbContext db, int? branchId, int productId, decimal quantityOnHand,
        decimal? reorderLevel, string? reason, bool createOnly, StockActor actor, CancellationToken ct = default,
        decimal? expectedQuantity = null)
    {
        if (quantityOnHand < 0 || reorderLevel < 0)
            return new StockSetResult.Invalid("Stock and reorder level cannot be negative.");
        if (quantityOnHand != decimal.Truncate(quantityOnHand))
            return new StockSetResult.Invalid("Stock must be a whole number of units.");
        if (reason is { Length: > 500 })
            return new StockSetResult.Invalid("Adjustment reason may be at most 500 characters.");

        var targetBranchId = branchId ?? BranchDefaults.MainBranchId;
        var branch = await db.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.BranchId == targetBranchId, ct);
        if (branch is null) return new StockSetResult.NotFound($"Branch {targetBranchId} not found.");
        if (!branch.IsActive) return new StockSetResult.Invalid($"Branch {branch.BranchCode} is inactive.");

        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.ProductId == productId, ct);
        if (product is null || (!createOnly && !product.IsActive))
            return new StockSetResult.NotFound(createOnly ? "Product not found." : "Active product not found.");

        return await BranchStock.WithDeadlockRetryAsync(db, async () =>
        {
            var now = DateTime.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (!await BranchStock.IsActiveLockedAsync(db, targetBranchId, ct))
                return new StockSetResult.Invalid($"Branch {branch.BranchCode} is inactive.");

            // Lock order: branch stock row first, then the company row (same order as sales).
            await BranchStock.EnsureRowAsync(db, targetBranchId, productId, StockBuckets.Available, ct);
            var branchRow = await db.BranchInventories
                .FromSqlInterpolated($"SELECT * FROM dbo.BranchInventories WITH (UPDLOCK, ROWLOCK) WHERE BranchId = {targetBranchId} AND ProductId = {productId} AND Bucket = {StockBuckets.Available}")
                .SingleAsync(ct);
            var company = await db.Inventories
                .FromSqlInterpolated($"SELECT * FROM dbo.Inventories WITH (UPDLOCK, HOLDLOCK, ROWLOCK) WHERE ProductId = {productId}")
                .FirstOrDefaultAsync(ct);

            if (company is not null && createOnly)
                return new StockSetResult.Conflict("Inventory exists. Use PUT /inventory/{productId} instead.");

            var created = company is null;
            var before = branchRow.Quantity;
            if (expectedQuantity is decimal expected && expected != before)
                return new StockSetResult.Conflict(
                    $"Stock for this product at {branch.BranchCode} changed from {SaleResult.Qty(expected)} to {SaleResult.Qty(before)} " +
                    "since you opened the dialog (a sale, transfer or another count). Nothing was saved; review the new figure and try again.");
            var change = quantityOnHand - before;

            if (company is null)
            {
                company = new Inventory { ProductId = productId, QuantityOnHand = 0, ReorderLevel = 0 };
                db.Inventories.Add(company);
            }
            company.QuantityOnHand += change;
            if (reorderLevel is decimal rl) company.ReorderLevel = rl;
            company.LastUpdatedAt = now;
            branchRow.Quantity = quantityOnHand;
            branchRow.UpdatedAt = now;

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (BranchStock.IsUniqueViolation(ex))
            {
                return new StockSetResult.Conflict("Inventory for this product was created concurrently. Refresh and try again.");
            }

            if (change != 0)
            {
                db.StockMovements.Add(new StockMovement
                {
                    OccurredAt = now,
                    ProductId = productId,
                    BranchId = targetBranchId,
                    Bucket = StockBuckets.Available,
                    MovementType = created ? StockMovementTypes.StockCreated : StockMovementTypes.Adjustment,
                    QuantityChange = change,
                    QuantityBefore = before,
                    QuantityAfter = quantityOnHand,
                    SourceType = "InventoryAdjustment",
                    SourceId = null,
                    PerformedByUserId = actor.UserId,
                    PerformedByName = actor.Name,
                    Reason = string.IsNullOrWhiteSpace(reason) ? $"Manual stock update (Set Stock) at {branch.BranchCode}" : reason.Trim()
                });
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return (StockSetResult)new StockSetResult.Ok(company.InventoryId, productId, targetBranchId, quantityOnHand,
                company.QuantityOnHand, company.ReorderLevel, change);
        }, log);
    }
}
