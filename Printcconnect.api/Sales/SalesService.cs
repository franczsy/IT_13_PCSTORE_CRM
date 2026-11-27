using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;

namespace Printcconnect.api.Sales;

// Who performed a stock change (recorded on every StockMovement).
public sealed record StockActor(string? UserId, string? Name);

public sealed record SaleLineResult(int ProductId, int Quantity, decimal UnitPrice, decimal RemainingStock);
public sealed record ShortageLine(int ProductId, string ProductCode, string ProductName, int Requested, decimal Available);

public abstract record SaleResult
{
    public sealed record Created(int OrderId, decimal TotalAmount, string Status, IReadOnlyList<SaleLineResult> Lines) : SaleResult;
    public sealed record Duplicate(int OrderId, decimal TotalAmount, string Status) : SaleResult;
    public sealed record Invalid(string Code, string Message, object? Details = null) : SaleResult;
    public sealed record InsufficientStock(IReadOnlyList<ShortageLine> Lines) : SaleResult
    {
        public string Message => Lines.Count == 1
            ? $"Insufficient Stock. Available: {Qty(Lines[0].Available)}. Requested: {Lines[0].Requested}."
            : "Insufficient Stock. " + string.Join(" ", Lines.Select(l =>
                $"{l.ProductCode}: Available: {Qty(l.Available)}. Requested: {l.Requested}."));
    }

    public static string Qty(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}

// Phase 8B: a completed sale (status "Paid", the only status the API creates) deducts stock.
//
// Integrity rules, all inside ONE database transaction:
//  * The order row is inserted first, which claims the ClientRequestId (unique index). A concurrent
//    duplicate blocks on that key and then returns the original order. No second deduction.
//  * Each line is deducted with an atomic conditional UPDATE:
//        UPDATE Inventories SET QuantityOnHand = QuantityOnHand - @q WHERE ProductId = @p AND QuantityOnHand >= @q
//    The row lock serialises concurrent sales of the same product; 0 rows affected => insufficient
//    stock => the whole transaction (order included) is rolled back. Concurrent requests cannot oversell.
//  * Lines are deducted in ProductId order to avoid lock-order deadlocks between multi-line orders.
//  * One Sale StockMovement per OrderItem; a unique index makes a second deduction for the same line impossible.
//  * A CHECK constraint keeps Inventories.QuantityOnHand >= 0 as a last line of defence.
// Historical orders are never touched: deduction happens only when a NEW order is created.
public sealed class SalesService(ILogger<SalesService> log)
{
    public const string CompletedStatus = "Paid";

    public async Task<SaleResult> CreateCompletedSaleAsync(TenantCrmDbContext db, int customerId,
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

        // ---- 3. Pre-check so the user sees every shortage at once (the transactional update is the real guard) ----
        var stock = await db.Inventories.AsNoTracking().Where(i => ids.Contains(i.ProductId))
            .ToDictionaryAsync(i => i.ProductId, i => i.QuantityOnHand, ct);
        var shortages = items.Where(i => i.Quantity > stock.GetValueOrDefault(i.ProductId))
            .Select(i => Shortage(products[i.ProductId], i.Quantity, stock.GetValueOrDefault(i.ProductId))).ToList();
        if (shortages.Count > 0) return new SaleResult.InsufficientStock(shortages);

        // ---- 4. Atomic write, retried only on SQL Server deadlock (1205) ----
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await WriteAsync(db, customerId, items, products, clientRequestId, actor, ct);
            }
            catch (Exception ex) when (attempt < 3 && IsDeadlock(ex))
            {
                log.LogWarning("Deadlock creating sale (attempt {Attempt}); retrying.", attempt);
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<SaleResult> WriteAsync(TenantCrmDbContext db, int customerId,
        IReadOnlyList<(int ProductId, int Quantity)> items, Dictionary<int, PrintConnect.domain.entities.Product> products,
        Guid? clientRequestId, StockActor actor, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var order = new Order { CustomerId = customerId, OrderDate = now, Status = CompletedStatus, ClientRequestId = clientRequestId };
        foreach (var (productId, quantity) in items)
            order.OrderItems.Add(new OrderItem { ProductId = productId, Quantity = quantity, UnitPrice = products[productId].UnitPrice });
        order.TotalAmount = order.OrderItems.Sum(i => i.UnitPrice * i.Quantity);
        db.Orders.Add(order);

        try
        {
            await db.SaveChangesAsync(ct); // claims ClientRequestId; assigns OrderId / OrderItemIds
        }
        catch (DbUpdateException ex) when (clientRequestId is not null && IsUniqueViolation(ex))
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var existing = await db.Orders.AsNoTracking().FirstAsync(o => o.ClientRequestId == clientRequestId, ct);
            return new SaleResult.Duplicate(existing.OrderId, existing.TotalAmount, existing.Status);
        }

        var groupId = Guid.NewGuid();
        var lines = new List<SaleLineResult>();
        foreach (var line in order.OrderItems.OrderBy(i => i.ProductId))
        {
            var qty = (decimal)line.Quantity;
            var affected = await db.Inventories
                .Where(i => i.ProductId == line.ProductId && i.QuantityOnHand >= qty)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.QuantityOnHand, i => i.QuantityOnHand - qty)
                    .SetProperty(i => i.LastUpdatedAt, now), ct);

            if (affected == 0)
            {
                // Lost a race (or no inventory row): undo everything, including the order.
                await tx.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                var available = await db.Inventories.AsNoTracking().Where(i => i.ProductId == line.ProductId)
                    .Select(i => (decimal?)i.QuantityOnHand).FirstOrDefaultAsync(ct) ?? 0m;
                return new SaleResult.InsufficientStock([Shortage(products[line.ProductId], line.Quantity, available)]);
            }

            // We hold the row's exclusive lock until commit, so this is exactly our post-deduction balance.
            var after = await db.Inventories.Where(i => i.ProductId == line.ProductId)
                .Select(i => i.QuantityOnHand).SingleAsync(ct);

            db.StockMovements.Add(new StockMovement
            {
                OccurredAt = now,
                ProductId = line.ProductId,
                BranchId = null,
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
        return new SaleResult.Created(order.OrderId, order.TotalAmount, order.Status, lines);
    }

    private static ShortageLine Shortage(PrintConnect.domain.entities.Product p, int requested, decimal available) =>
        new(p.ProductId, p.ProductCode, p.ProductName, requested, available);

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqlException sql && (sql.Number == 2601 || sql.Number == 2627);

    private static bool IsDeadlock(Exception ex) =>
        (ex as SqlException ?? ex.InnerException as SqlException)?.Number == 1205;
}
