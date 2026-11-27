using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;

namespace Printcconnect.api.Sales;

// Who performed a stock change (recorded on every StockMovement).
public sealed record StockActor(string? UserId, string? Name);

public sealed record SaleLineResult(int ProductId, int Quantity, decimal UnitPrice, decimal RemainingStock);
public sealed record ShortageLine(int ProductId, string ProductCode, string ProductName, int Requested, decimal Available,
    int? BranchId = null, string? BranchCode = null);

public abstract record SaleResult
{
    public sealed record Created(int OrderId, decimal TotalAmount, string Status, int BranchId, IReadOnlyList<SaleLineResult> Lines) : SaleResult;
    public sealed record Duplicate(int OrderId, decimal TotalAmount, string Status) : SaleResult;
    public sealed record Invalid(string Code, string Message, object? Details = null) : SaleResult;
    public sealed record InsufficientStock(IReadOnlyList<ShortageLine> Lines) : SaleResult
    {
        public string Message => InsufficientMessage(Lines);
    }

    public static string Qty(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string InsufficientMessage(IReadOnlyList<ShortageLine> lines) => lines.Count == 1
        ? $"Insufficient Stock. Available: {Qty(lines[0].Available)}. Requested: {lines[0].Requested}."
        : "Insufficient Stock. " + string.Join(" ", lines.Select(l =>
            $"{l.ProductCode}: Available: {Qty(l.Available)}. Requested: {l.Requested}."));
}

// Phase 8B/8C: a completed sale (status "Paid", the only status the API creates) deducts stock
// from the SELLING BRANCH, atomically with the order.
//
// Inside ONE database transaction:
//  * The order row is inserted first, claiming the ClientRequestId (unique index). A concurrent duplicate
//    blocks on that key and then returns the original order. No second deduction.
//  * The branch is re-checked as active under a shared lock (cannot be deactivated mid-sale).
//  * Each line (in ProductId order) is deducted with atomic conditional UPDATEs:
//        BranchInventories: Quantity -= q WHERE branch/product/'Available' AND Quantity >= q
//        Inventories      : QuantityOnHand -= q (company-wide total, kept equal to the sum over branches)
//    0 rows => insufficient stock at that branch => the whole transaction (order included) is rolled back.
//  * One Sale StockMovement per OrderItem (BranchId set); a unique index prevents a second deduction.
//  * CHECK constraints keep every balance >= 0 as a last line of defence.
// Historical orders are never touched.
public sealed class SalesService(ILogger<SalesService> log)
{
    public const string CompletedStatus = "Paid";

    public async Task<SaleResult> CreateCompletedSaleAsync(TenantCrmDbContext db, int customerId, int? branchId,
        IReadOnlyList<(int ProductId, int Quantity)> items, Guid? clientRequestId, StockActor actor, CancellationToken ct = default)
    {
        // ---- 1. Validation (read-only) ----
        if (items is null || items.Count == 0)
            return new SaleResult.Invalid("NoItems", "An order needs at least one item.");
        var badQty = items.Where(i => i.Quantity <= 0).ToList();
        if (badQty.Count > 0)
            return new SaleResult.Invalid("InvalidQuantity", "Quantity must be at least 1.",
                badQty.Select(i => new { i.ProductId, i.Quantity }));
        var dupes = items.GroupBy(i => i.ProductId).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (dupes.Count > 0)
            return new SaleResult.Invalid("DuplicateProduct", "Each product may appear only once per order.", dupes);
        if (clientRequestId == Guid.Empty)
            return new SaleResult.Invalid("InvalidClientRequestId", "clientRequestId must not be an empty GUID.");

        // Phase 8C: selling branch. Omitted => MAIN (backward compatible with Stage B clients).
        var sellingBranchId = branchId ?? BranchDefaults.MainBranchId;
        var branch = await db.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.BranchId == sellingBranchId, ct);
        if (branch is null) return new SaleResult.Invalid("BranchNotFound", $"Branch {sellingBranchId} not found.");
        if (!branch.IsActive) return new SaleResult.Invalid("BranchInactive", $"Branch {branch.BranchCode} is inactive and cannot sell.");

        if (!await db.Customers.AnyAsync(c => c.CustomerId == customerId, ct))
            return new SaleResult.Invalid("CustomerNotFound", $"Customer {customerId} not found.");

        var ids = items.Select(i => i.ProductId).ToList();
        var products = await db.Products.AsNoTracking().Where(p => ids.Contains(p.ProductId)).ToDictionaryAsync(p => p.ProductId, ct);
        var missing = ids.Where(id => !products.ContainsKey(id)).ToList();
        if (missing.Count > 0)
            return new SaleResult.Invalid("ProductNotFound", $"Product(s) not found: {string.Join(", ", missing)}.", missing);
        var inactive = ids.Where(id => !products[id].IsActive).ToList();
        if (inactive.Count > 0)
            return new SaleResult.Invalid("ProductInactive",
                $"Product(s) are archived and cannot be sold: {string.Join(", ", inactive.Select(id => products[id].ProductCode))}.", inactive);

        // ---- 2. Idempotent replay fast path ----
        if (clientRequestId is Guid key)
        {
            var existing = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.ClientRequestId == key, ct);
            if (existing is not null) return new SaleResult.Duplicate(existing.OrderId, existing.TotalAmount, existing.Status);
        }

        // ---- 3. Pre-check at the selling branch (the transactional update is the real guard) ----
        var stock = await BranchStock.AvailableAsync(db, sellingBranchId, ids, ct);
        var shortages = items.Where(i => i.Quantity > stock.GetValueOrDefault(i.ProductId))
            .Select(i => Shortage(products[i.ProductId], i.Quantity, stock.GetValueOrDefault(i.ProductId), branch)).ToList();
        if (shortages.Count > 0) return new SaleResult.InsufficientStock(shortages);

        // ---- 4. Atomic write, retried only on deadlock ----
        return await BranchStock.WithDeadlockRetryAsync(db,
            () => WriteAsync(db, customerId, branch, items, products, clientRequestId, actor, ct), log);
    }

    private static async Task<SaleResult> WriteAsync(TenantCrmDbContext db, int customerId, Branch branch,
        IReadOnlyList<(int ProductId, int Quantity)> items, Dictionary<int, PrintConnect.domain.entities.Product> products,
        Guid? clientRequestId, StockActor actor, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var order = new Order
        {
            CustomerId = customerId, OrderDate = now, Status = CompletedStatus,
            ClientRequestId = clientRequestId, BranchId = branch.BranchId
        };
        foreach (var (productId, quantity) in items)
            order.OrderItems.Add(new OrderItem { ProductId = productId, Quantity = quantity, UnitPrice = products[productId].UnitPrice });
        order.TotalAmount = order.OrderItems.Sum(i => i.UnitPrice * i.Quantity);
        db.Orders.Add(order);

        try
        {
            await db.SaveChangesAsync(ct); // claims ClientRequestId; assigns OrderId / OrderItemIds
        }
        catch (DbUpdateException ex) when (clientRequestId is not null && BranchStock.IsUniqueViolation(ex))
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var existing = await db.Orders.AsNoTracking().FirstAsync(o => o.ClientRequestId == clientRequestId, ct);
            return new SaleResult.Duplicate(existing.OrderId, existing.TotalAmount, existing.Status);
        }

        if (!await BranchStock.IsActiveLockedAsync(db, branch.BranchId, ct))
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return new SaleResult.Invalid("BranchInactive", $"Branch {branch.BranchCode} was deactivated; the sale was not recorded.");
        }

        var groupId = Guid.NewGuid();
        var lines = new List<SaleLineResult>();
        foreach (var line in order.OrderItems.OrderBy(i => i.ProductId))
        {
            var qty = (decimal)line.Quantity;
            if (!await BranchStock.TryDecrementAsync(db, branch.BranchId, line.ProductId, StockBuckets.Available, qty, now, ct))
            {
                // Lost a race (or no stock row at this branch): undo everything, including the order.
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                var available = await BranchStock.BalanceAsync(db, branch.BranchId, line.ProductId, StockBuckets.Available, ct);
                return new SaleResult.InsufficientStock([Shortage(products[line.ProductId], line.Quantity, available, branch)]);
            }

            // Company-wide total. It always covers the branch quantity; 0 rows would mean the totals are out of sync.
            var totalRows = await db.Inventories
                .Where(i => i.ProductId == line.ProductId && i.QuantityOnHand >= qty)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.QuantityOnHand, i => i.QuantityOnHand - qty)
                    .SetProperty(i => i.LastUpdatedAt, now), ct);
            if (totalRows != 1)
                throw new InvalidOperationException($"Company stock total for product {line.ProductId} is out of sync with branch stock.");

            var after = await BranchStock.BalanceAsync(db, branch.BranchId, line.ProductId, StockBuckets.Available, ct);
            db.StockMovements.Add(new StockMovement
            {
                OccurredAt = now,
                ProductId = line.ProductId,
                BranchId = branch.BranchId,
                Bucket = StockBuckets.Available,
                MovementType = StockMovementTypes.Sale,
                QuantityChange = -qty,
                QuantityBefore = after + qty,
                QuantityAfter = after,
                MovementGroupId = groupId,
                SourceType = "OrderItem",
                SourceId = line.OrderItemId,
                OrderId = order.OrderId,
                PerformedByUserId = actor.UserId,
                PerformedByName = actor.Name
            });
            lines.Add(new SaleLineResult(line.ProductId, line.Quantity, line.UnitPrice, after));
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new SaleResult.Created(order.OrderId, order.TotalAmount, order.Status, branch.BranchId, lines);
    }

    private static ShortageLine Shortage(PrintConnect.domain.entities.Product p, int requested, decimal available, Branch branch) =>
        new(p.ProductId, p.ProductCode, p.ProductName, requested, available, branch.BranchId, branch.BranchCode);
}
