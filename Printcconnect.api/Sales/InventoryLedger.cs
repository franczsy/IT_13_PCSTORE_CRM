using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;

namespace Printcconnect.api.Sales;

public abstract record StockSetResult
{
    public sealed record Ok(int InventoryId, int ProductId, decimal QuantityOnHand, decimal ReorderLevel, decimal Change) : StockSetResult;
    public sealed record Invalid(string Message) : StockSetResult;
    public sealed record NotFound(string Message) : StockSetResult;
    public sealed record Conflict(string Message) : StockSetResult;
}

// Phase 8B: manual stock changes (Set Stock) are recorded in the ledger in the same transaction.
// The inventory row is read WITH (UPDLOCK, HOLDLOCK) so a concurrent sale cannot slip between the
// "before" read and the write; the recorded before/after therefore always match the real balance.
public sealed class InventoryLedger
{
    public async Task<StockSetResult> SetStockAsync(TenantCrmDbContext db, int productId, decimal quantityOnHand,
        decimal reorderLevel, string? reason, bool createOnly, StockActor actor, CancellationToken ct = default)
    {
        if (quantityOnHand < 0 || reorderLevel < 0)
            return new StockSetResult.Invalid("Stock and reorder level cannot be negative.");
        if (quantityOnHand != decimal.Truncate(quantityOnHand))
            return new StockSetResult.Invalid("Stock must be a whole number of units.");

        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.ProductId == productId, ct);
        if (product is null || (!createOnly && !product.IsActive))
            return new StockSetResult.NotFound(createOnly ? "Product not found." : "Active product not found.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await db.Inventories
            .FromSqlInterpolated($"SELECT * FROM dbo.Inventories WITH (UPDLOCK, HOLDLOCK, ROWLOCK) WHERE ProductId = {productId}")
            .FirstOrDefaultAsync(ct);

        if (row is not null && createOnly)
            return new StockSetResult.Conflict("Inventory exists. Use PUT /inventory/{productId} instead.");

        var created = row is null;
        var before = row?.QuantityOnHand ?? 0m;
        if (row is null)
        {
            row = new Inventory { ProductId = productId };
            db.Inventories.Add(row);
        }
        row.QuantityOnHand = quantityOnHand;
        row.ReorderLevel = reorderLevel;
        row.LastUpdatedAt = DateTime.UtcNow;

        try
        {
            await db.SaveChangesAsync(ct); // assigns InventoryId when created
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            return new StockSetResult.Conflict("Inventory for this product was created concurrently. Refresh and try again.");
        }

        var change = quantityOnHand - before;
        if (change != 0)
        {
            db.StockMovements.Add(new StockMovement
            {
                OccurredAt = row.LastUpdatedAt,
                ProductId = productId,
                Bucket = StockBuckets.Available,
                MovementType = created ? StockMovementTypes.StockCreated : StockMovementTypes.Adjustment,
                QuantityChange = change,
                QuantityBefore = before,
                QuantityAfter = quantityOnHand,
                SourceType = "InventoryAdjustment",
                SourceId = null,
                PerformedByUserId = actor.UserId,
                PerformedByName = actor.Name,
                Reason = string.IsNullOrWhiteSpace(reason) ? "Manual stock update (Set Stock)" : reason.Trim()
            });
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return new StockSetResult.Ok(row.InventoryId, productId, row.QuantityOnHand, row.ReorderLevel, change);
    }
}
