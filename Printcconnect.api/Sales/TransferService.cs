using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;

namespace Printcconnect.api.Sales;

public abstract record TransferResult
{
    public sealed record Created(int StockTransferId, string TransferNumber, IReadOnlyList<TransferLineResult> Lines) : TransferResult;
    public sealed record Duplicate(int StockTransferId, string TransferNumber) : TransferResult;
    public sealed record Invalid(string Code, string Message, object? Details = null) : TransferResult;
    public sealed record InsufficientStock(IReadOnlyList<ShortageLine> Lines) : TransferResult
    {
        public string Message => SaleResult.InsufficientMessage(Lines);
    }
}

public sealed record TransferLineResult(int ProductId, int Quantity, decimal FromRemaining, decimal ToNewBalance);

// Phase 8C: basic branch-to-branch transfer, completed in ONE transaction:
//   * header inserted first (claims ClientRequestId => duplicate submissions return the original transfer),
//   * both branches re-checked active under shared locks,
//   * per item (ProductId order; within an item, lower BranchId first => no lock-order deadlocks):
//       source Available -= q  (atomic, only if Quantity >= q; else the whole transfer rolls back => 409)
//       destination Available += q
//   * two ledger rows per item, sharing one MovementGroupId: TransferOut (source, -q) and TransferIn (destination, +q).
// The company-wide total (Inventories) does not change: stock only moves between branches.
public sealed class TransferService(ILogger<TransferService> log)
{
    public async Task<TransferResult> CreateAsync(TenantCrmDbContext db, int fromBranchId, int toBranchId,
        IReadOnlyList<(int ProductId, int Quantity)> items, string? notes, Guid? clientRequestId, StockActor actor, CancellationToken ct = default)
    {
        if (fromBranchId == toBranchId)
            return new TransferResult.Invalid("SameBranch", "Source and destination branches must be different.");
        if (items is null || items.Count == 0)
            return new TransferResult.Invalid("NoItems", "A transfer needs at least one item.");
        var badQty = items.Where(i => i.Quantity <= 0).ToList();
        if (badQty.Count > 0)
            return new TransferResult.Invalid("InvalidQuantity", "Quantity must be at least 1.", badQty.Select(i => new { i.ProductId, i.Quantity }));
        if (items.GroupBy(i => i.ProductId).Any(g => g.Count() > 1))
            return new TransferResult.Invalid("DuplicateProduct", "Each product may appear only once per transfer.");
        if (clientRequestId == Guid.Empty)
            return new TransferResult.Invalid("InvalidClientRequestId", "clientRequestId must not be an empty GUID.");
        if (notes is { Length: > 500 })
            return new TransferResult.Invalid("NotesTooLong", "Notes may be at most 500 characters.");

        var branches = await db.Branches.AsNoTracking().Where(b => b.BranchId == fromBranchId || b.BranchId == toBranchId)
            .ToDictionaryAsync(b => b.BranchId, ct);
        if (!branches.TryGetValue(fromBranchId, out var from)) return new TransferResult.Invalid("BranchNotFound", $"Source branch {fromBranchId} not found.");
        if (!branches.TryGetValue(toBranchId, out var to)) return new TransferResult.Invalid("BranchNotFound", $"Destination branch {toBranchId} not found.");
        if (!from.IsActive) return new TransferResult.Invalid("BranchInactive", $"Source branch {from.BranchCode} is inactive.");
        if (!to.IsActive) return new TransferResult.Invalid("BranchInactive", $"Destination branch {to.BranchCode} is inactive.");

        var ids = items.Select(i => i.ProductId).ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.ProductId)).ToDictionaryAsync(p => p.ProductId, ct);
        var missing = ids.Where(id => !products.ContainsKey(id)).ToList();
        if (missing.Count > 0)
            return new TransferResult.Invalid("ProductNotFound", $"Product(s) not found: {string.Join(", ", missing)}.", missing);
        var inactive = ids.Where(id => !products[id].IsActive).ToList();
        if (inactive.Count > 0)
            return new TransferResult.Invalid("ProductInactive", "Archived products cannot be transferred.", inactive);

        if (clientRequestId is Guid key)
        {
            var existing = await db.StockTransfers.AsNoTracking().FirstOrDefaultAsync(t => t.ClientRequestId == key, ct);
            if (existing is not null) return new TransferResult.Duplicate(existing.StockTransferId, existing.TransferNumber);
        }

        var stock = await BranchStock.AvailableAsync(db, fromBranchId, ids, ct);
        var shortages = items.Where(i => i.Quantity > stock.GetValueOrDefault(i.ProductId))
            .Select(i => Shortage(products[i.ProductId], i.Quantity, stock.GetValueOrDefault(i.ProductId), from)).ToList();
        if (shortages.Count > 0) return new TransferResult.InsufficientStock(shortages);

        return await BranchStock.WithDeadlockRetryAsync(db,
            () => WriteAsync(db, from, to, items, products, notes, clientRequestId, actor, ct), log);
    }

    private static async Task<TransferResult> WriteAsync(TenantCrmDbContext db, Branch from, Branch to,
        IReadOnlyList<(int ProductId, int Quantity)> items, Dictionary<int, PrintConnect.domain.entities.Product> products,
        string? notes, Guid? clientRequestId, StockActor actor, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var transfer = new StockTransfer
        {
            FromBranchId = from.BranchId, ToBranchId = to.BranchId, Status = StockTransferStatuses.Completed,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(), ClientRequestId = clientRequestId,
            CreatedAt = now, CompletedAt = now, CreatedByUserId = actor.UserId, CreatedByName = actor.Name
        };
        foreach (var (productId, quantity) in items)
            transfer.Items.Add(new StockTransferItem { ProductId = productId, Quantity = quantity });
        db.StockTransfers.Add(transfer);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (clientRequestId is not null && BranchStock.IsUniqueViolation(ex))
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var existing = await db.StockTransfers.AsNoTracking().FirstAsync(t => t.ClientRequestId == clientRequestId, ct);
            return new TransferResult.Duplicate(existing.StockTransferId, existing.TransferNumber);
        }

        // Shared locks on both branch rows, lower ID first.
        foreach (var id in new[] { from.BranchId, to.BranchId }.OrderBy(x => x))
        {
            if (!await BranchStock.IsActiveLockedAsync(db, id, ct))
            {
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                return new TransferResult.Invalid("BranchInactive", $"Branch {(id == from.BranchId ? from.BranchCode : to.BranchCode)} was deactivated; nothing was transferred.");
            }
        }

        var lines = new List<TransferLineResult>();
        foreach (var item in transfer.Items.OrderBy(i => i.ProductId))
        {
            var qty = (decimal)item.Quantity;
            var groupId = Guid.NewGuid();
            bool ok;
            if (from.BranchId < to.BranchId)
            {
                ok = await BranchStock.TryDecrementAsync(db, from.BranchId, item.ProductId, StockBuckets.Available, qty, now, ct);
                if (ok) await BranchStock.IncrementAsync(db, to.BranchId, item.ProductId, StockBuckets.Available, qty, now, ct);
            }
            else
            {
                await BranchStock.IncrementAsync(db, to.BranchId, item.ProductId, StockBuckets.Available, qty, now, ct);
                ok = await BranchStock.TryDecrementAsync(db, from.BranchId, item.ProductId, StockBuckets.Available, qty, now, ct);
            }
            if (!ok)
            {
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                var available = await BranchStock.BalanceAsync(db, from.BranchId, item.ProductId, StockBuckets.Available, ct);
                return new TransferResult.InsufficientStock([Shortage(products[item.ProductId], item.Quantity, available, from)]);
            }

            var fromAfter = await BranchStock.BalanceAsync(db, from.BranchId, item.ProductId, StockBuckets.Available, ct);
            var toAfter = await BranchStock.BalanceAsync(db, to.BranchId, item.ProductId, StockBuckets.Available, ct);
            db.StockMovements.Add(Movement(item, from.BranchId, StockMovementTypes.TransferOut, -qty, fromAfter + qty, fromAfter, groupId, transfer, from, to, actor, now));
            db.StockMovements.Add(Movement(item, to.BranchId, StockMovementTypes.TransferIn, qty, toAfter - qty, toAfter, groupId, transfer, from, to, actor, now));
            lines.Add(new TransferLineResult(item.ProductId, item.Quantity, fromAfter, toAfter));
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new TransferResult.Created(transfer.StockTransferId, transfer.TransferNumber, lines);
    }

    private static StockMovement Movement(StockTransferItem item, int branchId, string type, decimal change, decimal before,
        decimal after, Guid groupId, StockTransfer transfer, Branch from, Branch to, StockActor actor, DateTime now) => new()
    {
        OccurredAt = now,
        ProductId = item.ProductId,
        BranchId = branchId,
        Bucket = StockBuckets.Available,
        MovementType = type,
        QuantityChange = change,
        QuantityBefore = before,
        QuantityAfter = after,
        MovementGroupId = groupId,
        SourceType = "StockTransferItem",
        SourceId = item.StockTransferItemId,
        OrderId = null,
        PerformedByUserId = actor.UserId,
        PerformedByName = actor.Name,
        Reason = $"{transfer.TransferNumber}: {from.BranchCode} -> {to.BranchCode}"
    };

    private static ShortageLine Shortage(PrintConnect.domain.entities.Product p, int requested, decimal available, Branch branch) =>
        new(p.ProductId, p.ProductCode, p.ProductName, requested, available, branch.BranchId, branch.BranchCode);
}
