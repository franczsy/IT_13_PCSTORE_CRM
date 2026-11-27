using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;

namespace Printcconnect.api.Sales;

public sealed record OpResult(int StatusCode, string? Error, string Message, object? Data = null)
{
    public static OpResult Ok(string message, object? data = null) => new(200, null, message, data);
    public static OpResult Bad(string code, string message) => new(400, code, message);
    public static OpResult Conflict(string code, string message, object? data = null) => new(409, code, message, data);
    public static OpResult NotFound(string message) => new(404, "NotFound", message);
    public IResult ToHttp() => Results.Json(new { error = Error, message = Message, data = Data }, statusCode: StatusCode);
}

public sealed record ReturnLineRequest(int OrderItemId, int Quantity);
public sealed record InspectLineRequest(int SalesReturnItemId, int ResellableQuantity, int DefectiveQuantity, string? Notes);

// Phase 8D: returns, delivery rejections, order cancellations and return dispositions.
//
// Inventory rules enforced here (each operation is ONE transaction, retried on deadlock):
//  * Eligibility comes ONLY from a verified deduction: the Sale ledger row of the order line.
//    Lines sold before stock tracking (no Sale row) have 0 eligible units: they can't be returned into stock
//    and cancelling them releases nothing.
//  * OrderItemReturnBalances caps claimed units at the eligible quantity with an atomic conditional update
//    plus a DB CHECK, so concurrent or duplicate requests can never exceed what was sold and deducted.
//  * Returned goods are received into PendingInspection at the RECEIVING branch (never Available).
//    Only a Manager decision moves them on: Restock -> Available, Quarantine -> Quarantine,
//    then SupplierReturn / Repaired (-> Available) / WriteOff. Sales only ever read the Available bucket.
//  * Every state change is a conditional UPDATE on the expected current state, and every stock change is a
//    StockMovements row whose unique (SourceType, SourceId, MovementType, Bucket) index forbids repeats.
//  * Inventories.QuantityOnHand (company Available total) changes only when Available changes.
public sealed class ReturnsService(ILogger<ReturnsService> log)
{
    private const string OrderItemSource = "OrderItem";
    private const string ReturnItemSource = "SalesReturnItem";
    private const string InspectionSource = "ReturnInspection";

    // ---------------------------------------------------------------- order lookup
    public async Task<OpResult> GetOrderAsync(TenantCrmDbContext db, int orderId, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().Where(o => o.OrderId == orderId)
            .Select(o => new { o.OrderId, o.OrderDate, o.Status, o.TotalAmount, o.BranchId, o.CustomerId, CustomerName = o.Customer!.CustomerName })
            .FirstOrDefaultAsync(ct);
        if (order is null) return OpResult.NotFound($"Order {orderId} not found.");

        var lines = await db.OrderItems.AsNoTracking().Where(i => i.OrderId == orderId)
            .Select(i => new
            {
                i.OrderItemId, i.ProductId, i.Product!.ProductCode, i.Product.ProductName, i.Quantity, i.UnitPrice,
                Deducted = -(db.StockMovements.Where(m => m.SourceType == OrderItemSource && m.SourceId == i.OrderItemId
                              && m.MovementType == StockMovementTypes.Sale && m.Bucket == StockBuckets.Available)
                           .Sum(m => (decimal?)m.QuantityChange) ?? 0m),
                Released = db.StockMovements.Where(m => m.SourceType == OrderItemSource && m.SourceId == i.OrderItemId
                              && m.MovementType == StockMovementTypes.CancelRelease).Sum(m => (decimal?)m.QuantityChange) ?? 0m,
                Claimed = db.OrderItemReturnBalances.Where(b => b.OrderItemId == i.OrderItemId).Select(b => (int?)b.ReturnedQuantity).FirstOrDefault() ?? 0
            }).OrderBy(i => i.OrderItemId).ToListAsync(ct);

        var history = await db.OrderStatusHistory.AsNoTracking().Where(h => h.OrderId == orderId).OrderBy(h => h.OrderStatusHistoryId)
            .Select(h => new { h.FromStatus, h.ToStatus, h.Reason, h.StockEffect, h.ChangedAt, h.ChangedByName }).ToListAsync(ct);
        var branchCode = await db.Branches.Where(b => b.BranchId == (order.BranchId ?? BranchDefaults.MainBranchId)).Select(b => b.BranchCode).FirstOrDefaultAsync(ct);

        var shaped = lines.Select(l =>
        {
            var deducted = (int)l.Deducted;
            var eligible = l.Released > 0 ? 0 : Math.Max(0, deducted - l.Claimed);
            return new
            {
                l.OrderItemId, l.ProductId, l.ProductCode, l.ProductName, SoldQuantity = l.Quantity, l.UnitPrice,
                DeductedQuantity = deducted, ClaimedForReturn = l.Claimed, EligibleToReturn = eligible,
                StockTracked = deducted > 0
            };
        }).ToList();
        var anyEligible = shaped.Any(l => l.EligibleToReturn > 0);
        return OpResult.Ok("Order loaded.", new
        {
            order.OrderId, order.OrderDate, order.Status, order.TotalAmount, order.CustomerId, order.CustomerName,
            SellingBranchId = order.BranchId ?? BranchDefaults.MainBranchId, SellingBranchCode = branchCode,
            StockTracked = shaped.Any(l => l.StockTracked),
            CanCancel = order.Status is OrderStatuses.Pending or OrderStatuses.Paid,
            CanDispatch = order.Status == OrderStatuses.Paid,
            CanDeliver = order.Status is OrderStatuses.Paid or OrderStatuses.OutForDelivery,
            CanReturn = order.Status == OrderStatuses.Delivered && anyEligible,
            CanReject = order.Status == OrderStatuses.OutForDelivery && anyEligible,
            Lines = shaped, History = history
        });
    }

    // ---------------------------------------------------------------- order status actions
    public Task<OpResult> DispatchAsync(TenantCrmDbContext db, int orderId, StockActor actor, CancellationToken ct) =>
        SimpleStatusAsync(db, orderId, [OrderStatuses.Paid], OrderStatuses.OutForDelivery, "Out for delivery", actor, ct);

    public Task<OpResult> DeliverAsync(TenantCrmDbContext db, int orderId, StockActor actor, CancellationToken ct) =>
        SimpleStatusAsync(db, orderId, [OrderStatuses.Paid, OrderStatuses.OutForDelivery], OrderStatuses.Delivered, "Delivered / handed over", actor, ct);

    private async Task<OpResult> SimpleStatusAsync(TenantCrmDbContext db, int orderId, string[] from, string to, string reason,
        StockActor actor, CancellationToken ct)
    {
        var current = await db.Orders.AsNoTracking().Where(o => o.OrderId == orderId).Select(o => o.Status).FirstOrDefaultAsync(ct);
        if (current is null) return OpResult.NotFound($"Order {orderId} not found.");
        if (current == to) return OpResult.Conflict("AlreadyInStatus", $"Order {orderId} is already {to}.");
        if (!from.Contains(current)) return OpResult.Conflict("InvalidStatus", $"Order {orderId} is {current}; it must be {string.Join(" or ", from)}.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var rows = await db.Orders.Where(o => o.OrderId == orderId && o.Status == current)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, to), ct);
        if (rows != 1) return OpResult.Conflict("ConcurrentChange", "The order was changed by someone else. Refresh and try again.");
        db.OrderStatusHistory.Add(History(orderId, current, to, reason, "No stock movement.", actor));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return OpResult.Ok($"Order {orderId} is now {to}.", new { orderId, status = to });
    }

    // Cancellation before fulfillment (Pending / Paid). Releases ONLY verified deductions, at the branch that
    // was deducted. Orders sold before stock tracking (e.g. historical 212/213) change status with NO stock movement.
    public async Task<OpResult> CancelOrderAsync(TenantCrmDbContext db, int orderId, string? reason, StockActor actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason)) return OpResult.Bad("ReasonRequired", "A cancellation reason is required.");
        if (reason.Length > 500) return OpResult.Bad("ReasonTooLong", "Reason may be at most 500 characters.");
        var current = await db.Orders.AsNoTracking().Where(o => o.OrderId == orderId).Select(o => o.Status).FirstOrDefaultAsync(ct);
        if (current is null) return OpResult.NotFound($"Order {orderId} not found.");
        if (current == OrderStatuses.Cancelled) return OpResult.Conflict("AlreadyCancelled", $"Order {orderId} is already cancelled. Nothing was changed.");
        if (current is not (OrderStatuses.Pending or OrderStatuses.Paid))
            return OpResult.Conflict("InvalidStatus", $"Order {orderId} is {current}. Only Pending or Paid (unfulfilled) orders can be cancelled; use a return or delivery rejection instead.");

        return await BranchStock.WithDeadlockRetryAsync(db, async () =>
        {
            var now = DateTime.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var rows = await db.Orders.Where(o => o.OrderId == orderId && o.Status == current)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatuses.Cancelled), ct);
            if (rows != 1) return OpResult.Conflict("ConcurrentChange", "The order was changed by someone else. Refresh and try again.");

            // Verified deductions per line, with the branch they were taken from (NULL branch = MAIN, pre-branch).
            var sales = await db.StockMovements.Where(m => m.OrderId == orderId && m.SourceType == OrderItemSource
                    && m.MovementType == StockMovementTypes.Sale && m.Bucket == StockBuckets.Available)
                .Select(m => new { m.SourceId, m.ProductId, BranchId = m.BranchId ?? BranchDefaults.MainBranchId, Qty = -m.QuantityChange })
                .OrderBy(m => m.ProductId).ToListAsync(ct);

            var effects = new List<string>();
            var group = Guid.NewGuid();
            foreach (var s in sales)
            {
                await BranchStock.IncrementAsync(db, s.BranchId, s.ProductId, StockBuckets.Available, s.Qty, now, ct);
                await AdjustCompanyTotalAsync(db, s.ProductId, s.Qty, now, ct);
                var after = await BranchStock.BalanceAsync(db, s.BranchId, s.ProductId, StockBuckets.Available, ct);
                db.StockMovements.Add(Movement(s.ProductId, s.BranchId, StockBuckets.Available, StockMovementTypes.CancelRelease,
                    s.Qty, after, group, OrderItemSource, s.SourceId, orderId, actor, $"Order {orderId} cancelled before fulfillment: {reason.Trim()}", now));
                effects.Add($"released {SaleResult.Qty(s.Qty)} of product {s.ProductId} to branch {s.BranchId}");
            }
            var effect = effects.Count == 0
                ? "No stock movement: no verified stock deduction for this order (sold before stock tracking or never deducted)."
                : "Released verified deductions: " + string.Join("; ", effects) + ".";
            db.OrderStatusHistory.Add(History(orderId, current, OrderStatuses.Cancelled, reason.Trim(), effect, actor));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return OpResult.Ok($"Order {orderId} cancelled. {effect}", new { orderId, status = OrderStatuses.Cancelled, stockEffect = effect, releasedLines = sales.Count });
        }, log);
    }

    // ---------------------------------------------------------------- create return / rejection
    public async Task<OpResult> CreateReturnAsync(TenantCrmDbContext db, int orderId, string? returnType, string? reason,
        IReadOnlyList<ReturnLineRequest>? lines, Guid? clientRequestId, StockActor actor, CancellationToken ct)
    {
        var type = returnType ?? SalesReturnTypes.CustomerReturn;
        if (type is not (SalesReturnTypes.CustomerReturn or SalesReturnTypes.DeliveryRejection))
            return OpResult.Bad("InvalidType", "returnType must be CustomerReturn or DeliveryRejection.");
        if (string.IsNullOrWhiteSpace(reason)) return OpResult.Bad("ReasonRequired", "A reason is required.");
        if (reason.Length > 500) return OpResult.Bad("ReasonTooLong", "Reason may be at most 500 characters.");
        if (clientRequestId == Guid.Empty) return OpResult.Bad("InvalidClientRequestId", "clientRequestId must not be an empty GUID.");

        if (clientRequestId is Guid key)
        {
            var existing = await db.SalesReturns.AsNoTracking().FirstOrDefaultAsync(r => r.ClientRequestId == key, ct);
            if (existing is not null)
                return OpResult.Ok($"Return {existing.ReturnNumber} was already submitted; nothing was changed.",
                    new { salesReturnId = existing.SalesReturnId, returnNumber = existing.ReturnNumber, duplicate = true });
        }

        var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.OrderId == orderId, ct);
        if (order is null) return OpResult.NotFound($"Order {orderId} not found.");
        var required = type == SalesReturnTypes.CustomerReturn ? OrderStatuses.Delivered : OrderStatuses.OutForDelivery;
        if (order.Status != required)
            return OpResult.Conflict("InvalidStatus", type == SalesReturnTypes.CustomerReturn
                ? $"Order {orderId} is {order.Status}. Customer returns require a Delivered order (cancel unfulfilled orders instead)."
                : $"Order {orderId} is {order.Status}. A delivery can only be rejected while the order is OutForDelivery.");

        var orderLines = await db.OrderItems.AsNoTracking().Where(i => i.OrderId == orderId).ToDictionaryAsync(i => i.OrderItemId, ct);
        var deducted = await db.StockMovements.AsNoTracking()
            .Where(m => m.OrderId == orderId && m.SourceType == OrderItemSource && m.MovementType == StockMovementTypes.Sale && m.Bucket == StockBuckets.Available)
            .GroupBy(m => m.SourceId!.Value).Select(g => new { Id = g.Key, Qty = -g.Sum(m => m.QuantityChange) })
            .ToDictionaryAsync(x => x.Id, x => (int)x.Qty, ct);
        var claimed = await db.OrderItemReturnBalances.AsNoTracking().Where(b => orderLines.Keys.Contains(b.OrderItemId))
            .ToDictionaryAsync(b => b.OrderItemId, b => b.ReturnedQuantity, ct);

        List<ReturnLineRequest> requested;
        if (type == SalesReturnTypes.DeliveryRejection)
        {
            // The whole delivery comes back: every remaining eligible unit of every line.
            requested = orderLines.Keys.Select(id => new ReturnLineRequest(id, deducted.GetValueOrDefault(id) - claimed.GetValueOrDefault(id)))
                .Where(l => l.Quantity > 0).ToList();
            if (requested.Count == 0)
                return OpResult.Conflict("NotEligible", "This order has no verified stock deduction to receive back (sold before stock tracking).");
        }
        else
        {
            requested = (lines ?? []).ToList();
            if (requested.Count == 0) return OpResult.Bad("NoItems", "Choose at least one order line to return.");
            if (requested.Any(l => l.Quantity <= 0)) return OpResult.Bad("InvalidQuantity", "Return quantity must be at least 1.");
            if (requested.GroupBy(l => l.OrderItemId).Any(g => g.Count() > 1)) return OpResult.Bad("DuplicateLine", "Each order line may appear only once.");
            var foreign = requested.Where(l => !orderLines.ContainsKey(l.OrderItemId)).Select(l => l.OrderItemId).ToList();
            if (foreign.Count > 0) return OpResult.Bad("LineNotInOrder", $"Order line(s) {string.Join(", ", foreign)} do not belong to order {orderId}.");
            foreach (var l in requested)
            {
                var eligible = deducted.GetValueOrDefault(l.OrderItemId) - claimed.GetValueOrDefault(l.OrderItemId);
                if (deducted.GetValueOrDefault(l.OrderItemId) == 0)
                    return OpResult.Conflict("NotEligible", $"Order line {l.OrderItemId} has no verified stock deduction (sold before stock tracking), so it cannot be returned into stock.");
                if (l.Quantity > eligible)
                    return OpResult.Conflict("ExceedsEligible", $"Return quantity exceeds the eligible sold quantity. Eligible: {Math.Max(0, eligible)}. Requested: {l.Quantity}.",
                        new { l.OrderItemId, eligible = Math.Max(0, eligible), requested = l.Quantity });
            }
        }

        return await BranchStock.WithDeadlockRetryAsync(db, async () =>
        {
            var now = DateTime.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var ret = new SalesReturn
            {
                OrderId = orderId, ReturnType = type, Status = SalesReturnStatuses.AwaitingReceipt, Reason = reason.Trim(),
                SellingBranchId = order.BranchId ?? BranchDefaults.MainBranchId, ClientRequestId = clientRequestId,
                RequestedAt = now, RequestedByUserId = actor.UserId, RequestedByName = actor.Name
            };
            foreach (var l in requested.OrderBy(l => l.OrderItemId))
                ret.Items.Add(new SalesReturnItem
                {
                    OrderItemId = l.OrderItemId, ProductId = orderLines[l.OrderItemId].ProductId, Quantity = l.Quantity,
                    UnitPriceSnapshot = orderLines[l.OrderItemId].UnitPrice
                });
            db.SalesReturns.Add(ret);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException ex) when (clientRequestId is not null && BranchStock.IsUniqueViolation(ex))
            {
                await tx.RollbackAsync(ct); db.ChangeTracker.Clear();
                var dup = await db.SalesReturns.AsNoTracking().FirstAsync(r => r.ClientRequestId == clientRequestId, ct);
                return OpResult.Ok($"Return {dup.ReturnNumber} was already submitted; nothing was changed.",
                    new { salesReturnId = dup.SalesReturnId, returnNumber = dup.ReturnNumber, duplicate = true });
            }

            // Atomic claim against the eligible (deducted) quantity of each line.
            foreach (var item in ret.Items.OrderBy(i => i.OrderItemId))
            {
                await db.Database.ExecuteSqlInterpolatedAsync($@"
INSERT INTO dbo.OrderItemReturnBalances (OrderItemId, EligibleQuantity, ReturnedQuantity)
SELECT {item.OrderItemId},
       ISNULL((SELECT CAST(-SUM(QuantityChange) AS int) FROM dbo.StockMovements
               WHERE SourceType = {OrderItemSource} AND SourceId = {item.OrderItemId}
                 AND MovementType = {StockMovementTypes.Sale} AND Bucket = {StockBuckets.Available}), 0), 0
WHERE NOT EXISTS (SELECT 1 FROM dbo.OrderItemReturnBalances WITH (UPDLOCK, HOLDLOCK) WHERE OrderItemId = {item.OrderItemId});", ct);
                var qty = item.Quantity;
                var ok = await db.OrderItemReturnBalances
                    .Where(b => b.OrderItemId == item.OrderItemId && b.ReturnedQuantity + qty <= b.EligibleQuantity)
                    .ExecuteUpdateAsync(s => s.SetProperty(b => b.ReturnedQuantity, b => b.ReturnedQuantity + qty), ct);
                if (ok != 1)
                {
                    await tx.RollbackAsync(ct); db.ChangeTracker.Clear();
                    var bal = await db.OrderItemReturnBalances.AsNoTracking().FirstOrDefaultAsync(b => b.OrderItemId == item.OrderItemId, ct);
                    var left = bal is null ? 0 : Math.Max(0, bal.EligibleQuantity - bal.ReturnedQuantity);
                    return OpResult.Conflict("ExceedsEligible", $"Return quantity exceeds the eligible sold quantity. Eligible: {left}. Requested: {qty}.",
                        new { item.OrderItemId, eligible = left, requested = qty });
                }
            }

            if (type == SalesReturnTypes.DeliveryRejection)
            {
                var rows = await db.Orders.Where(o => o.OrderId == orderId && o.Status == OrderStatuses.OutForDelivery)
                    .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, OrderStatuses.DeliveryRejected), ct);
                if (rows != 1)
                {
                    await tx.RollbackAsync(ct); db.ChangeTracker.Clear();
                    return OpResult.Conflict("ConcurrentChange", "The order was changed by someone else. Refresh and try again.");
                }
                db.OrderStatusHistory.Add(History(orderId, OrderStatuses.OutForDelivery, OrderStatuses.DeliveryRejected, reason.Trim(),
                    $"Goods tracked by return {ret.SalesReturnId} until physically received; no stock change yet.", actor));
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return OpResult.Ok($"{(type == SalesReturnTypes.DeliveryRejection ? "Delivery rejection" : "Return")} {ret.ReturnNumber} recorded. Awaiting physical receipt; stock is not changed yet.",
                new { salesReturnId = ret.SalesReturnId, returnNumber = ret.ReturnNumber, status = ret.Status, duplicate = false });
        }, log);
    }

    // ---------------------------------------------------------------- receive
    public async Task<OpResult> ReceiveAsync(TenantCrmDbContext db, int returnId, int receivingBranchId, StockActor actor, CancellationToken ct)
    {
        var ret = await db.SalesReturns.AsNoTracking().Include(r => r.Items).FirstOrDefaultAsync(r => r.SalesReturnId == returnId, ct);
        if (ret is null) return OpResult.NotFound($"Return {returnId} not found.");
        if (ret.Status != SalesReturnStatuses.AwaitingReceipt)
            return OpResult.Conflict("AlreadyReceived", $"Return {ret.ReturnNumber} is {ret.Status}; it was already received or cancelled. Nothing was changed.");
        var branch = await db.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.BranchId == receivingBranchId, ct);
        if (branch is null) return OpResult.Bad("BranchNotFound", $"Branch {receivingBranchId} not found.");
        if (!branch.IsActive) return OpResult.Bad("BranchInactive", $"Branch {branch.BranchCode} is inactive.");

        return await BranchStock.WithDeadlockRetryAsync(db, async () =>
        {
            var now = DateTime.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (!await BranchStock.IsActiveLockedAsync(db, receivingBranchId, ct))
                return OpResult.Bad("BranchInactive", $"Branch {branch.BranchCode} is inactive.");
            var rows = await db.SalesReturns.Where(r => r.SalesReturnId == returnId && r.Status == SalesReturnStatuses.AwaitingReceipt)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, SalesReturnStatuses.Received)
                    .SetProperty(r => r.ReceivingBranchId, receivingBranchId)
                    .SetProperty(r => r.ReceivedAt, now)
                    .SetProperty(r => r.ReceivedByUserId, actor.UserId)
                    .SetProperty(r => r.ReceivedByName, actor.Name), ct);
            if (rows != 1) return OpResult.Conflict("AlreadyReceived", $"Return {ret.ReturnNumber} was already received or cancelled. Nothing was changed.");

            var group = Guid.NewGuid();
            foreach (var item in ret.Items.OrderBy(i => i.ProductId))
            {
                await BranchStock.IncrementAsync(db, receivingBranchId, item.ProductId, StockBuckets.PendingInspection, item.Quantity, now, ct);
                var after = await BranchStock.BalanceAsync(db, receivingBranchId, item.ProductId, StockBuckets.PendingInspection, ct);
                db.StockMovements.Add(Movement(item.ProductId, receivingBranchId, StockBuckets.PendingInspection, StockMovementTypes.ReturnReceived,
                    item.Quantity, after, group, ReturnItemSource, item.SalesReturnItemId, ret.OrderId, actor,
                    $"{ret.ReturnNumber} received at {branch.BranchCode} (awaiting inspection)", now));
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return OpResult.Ok($"Return {ret.ReturnNumber} received at {branch.BranchCode}. Goods are in Pending Inspection (not sellable).",
                new { salesReturnId = returnId, status = SalesReturnStatuses.Received, receivingBranchId });
        }, log);
    }

    // ---------------------------------------------------------------- inspect
    public async Task<OpResult> InspectAsync(TenantCrmDbContext db, int returnId, IReadOnlyList<InspectLineRequest>? lines, StockActor actor, CancellationToken ct)
    {
        var ret = await db.SalesReturns.AsNoTracking().Include(r => r.Items).FirstOrDefaultAsync(r => r.SalesReturnId == returnId, ct);
        if (ret is null) return OpResult.NotFound($"Return {returnId} not found.");
        if (ret.Status != SalesReturnStatuses.Received)
            return OpResult.Conflict("InvalidStatus", ret.Status == SalesReturnStatuses.AwaitingReceipt
                ? $"Return {ret.ReturnNumber} has not been physically received yet."
                : $"Return {ret.ReturnNumber} is {ret.Status}; inspection is already recorded.");
        if (lines is null || lines.Count == 0) return OpResult.Bad("NoItems", "Provide an inspection result for at least one returned item.");
        foreach (var l in lines)
        {
            var item = ret.Items.FirstOrDefault(i => i.SalesReturnItemId == l.SalesReturnItemId);
            if (item is null) return OpResult.Bad("ItemNotInReturn", $"Item {l.SalesReturnItemId} is not part of return {ret.ReturnNumber}.");
            if (l.ResellableQuantity < 0 || l.DefectiveQuantity < 0 || l.ResellableQuantity + l.DefectiveQuantity != item.Quantity)
                return OpResult.Bad("QuantityMismatch", $"Resellable + defective must equal the returned quantity ({item.Quantity}) for item {item.SalesReturnItemId}.");
            if (l.Notes is { Length: > 500 }) return OpResult.Bad("NotesTooLong", "Notes may be at most 500 characters.");
        }
        if (lines.GroupBy(l => l.SalesReturnItemId).Any(g => g.Count() > 1)) return OpResult.Bad("DuplicateLine", "Each item may be inspected once.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var l in lines)
        {
            var item = ret.Items.First(i => i.SalesReturnItemId == l.SalesReturnItemId);
            var rows = await db.SalesReturnItems.Where(i => i.SalesReturnItemId == item.SalesReturnItemId && i.InspectedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.InspectedAt, now), ct);
            if (rows != 1) return OpResult.Conflict("AlreadyInspected", $"Item {item.SalesReturnItemId} was already inspected. Nothing was changed.");
            foreach (var (condition, qty) in new[] { (ReturnConditions.Resellable, l.ResellableQuantity), (ReturnConditions.Defective, l.DefectiveQuantity) })
                if (qty > 0)
                    db.ReturnInspections.Add(new ReturnInspection
                    {
                        SalesReturnItemId = item.SalesReturnItemId, ProductId = item.ProductId, BranchId = ret.ReceivingBranchId!.Value,
                        Quantity = qty, Condition = condition, Notes = string.IsNullOrWhiteSpace(l.Notes) ? null : l.Notes.Trim(),
                        Disposition = ReturnDispositionStates.AwaitingDecision, InspectedAt = now,
                        InspectedByUserId = actor.UserId, InspectedByName = actor.Name
                    });
        }
        await db.SaveChangesAsync(ct);
        var allInspected = !await db.SalesReturnItems.AnyAsync(i => i.SalesReturnId == returnId && i.InspectedAt == null, ct);
        if (allInspected)
            await db.SalesReturns.Where(r => r.SalesReturnId == returnId && r.Status == SalesReturnStatuses.Received)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, SalesReturnStatuses.Inspected), ct);
        await tx.CommitAsync(ct);
        return OpResult.Ok(allInspected
                ? $"Inspection recorded for {ret.ReturnNumber}. A Manager must now decide each line (restock, quarantine, ...)."
                : $"Inspection recorded. Other items of {ret.ReturnNumber} still need inspection.",
            new { salesReturnId = returnId, status = allInspected ? SalesReturnStatuses.Inspected : SalesReturnStatuses.Received });
    }

    // ---------------------------------------------------------------- Manager decisions
    private sealed record Transition(string From, string To, string? FromBucket, string? ToBucket, string MovementType, bool RequiresResellable, bool ReasonRequired);

    private static readonly Dictionary<string, Transition> Transitions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Restock"] = new(ReturnDispositionStates.AwaitingDecision, ReturnDispositionStates.Restocked, StockBuckets.PendingInspection, StockBuckets.Available, StockMovementTypes.ReturnRestocked, true, false),
        ["Quarantine"] = new(ReturnDispositionStates.AwaitingDecision, ReturnDispositionStates.Quarantined, StockBuckets.PendingInspection, StockBuckets.Quarantine, StockMovementTypes.ReturnQuarantined, false, false),
        ["SupplierReturn"] = new(ReturnDispositionStates.Quarantined, ReturnDispositionStates.SupplierReturned, StockBuckets.Quarantine, null, StockMovementTypes.SupplierReturn, false, false),
        ["Repaired"] = new(ReturnDispositionStates.Quarantined, ReturnDispositionStates.Repaired, StockBuckets.Quarantine, StockBuckets.Available, StockMovementTypes.ReturnRepaired, false, false),
        ["WriteOff"] = new(ReturnDispositionStates.Quarantined, ReturnDispositionStates.WrittenOff, StockBuckets.Quarantine, null, StockMovementTypes.WriteOff, false, true),
    };

    public async Task<OpResult> DecideAsync(TenantCrmDbContext db, int inspectionId, string? action, string? reason, int? supplierId,
        string? reference, StockActor actor, CancellationToken ct)
    {
        if (action is null || !Transitions.TryGetValue(action, out var t))
            return OpResult.Bad("InvalidAction", "action must be Restock, Quarantine, SupplierReturn, Repaired or WriteOff.");
        if (t.ReasonRequired && string.IsNullOrWhiteSpace(reason)) return OpResult.Bad("ReasonRequired", "A reason is required for a write-off.");
        if (reason is { Length: > 500 } || reference is { Length: > 100 }) return OpResult.Bad("TooLong", "Reason max 500, reference max 100 characters.");
        if (supplierId is int sid && !await db.Suppliers.AnyAsync(s => s.SupplierId == sid, ct)) return OpResult.Bad("SupplierNotFound", $"Supplier {sid} not found.");

        var insp = await db.ReturnInspections.AsNoTracking().Include(i => i.SalesReturnItem).ThenInclude(i => i!.SalesReturn)
            .FirstOrDefaultAsync(i => i.ReturnInspectionId == inspectionId, ct);
        if (insp is null) return OpResult.NotFound($"Inspection line {inspectionId} not found.");
        if (t.RequiresResellable && insp.Condition != ReturnConditions.Resellable)
            return OpResult.Bad("NotResellable", "Defective goods cannot be restocked. Quarantine them first; after repair use 'Repaired'.");
        if (insp.Disposition != t.From)
            return OpResult.Conflict("AlreadyDecided", $"This line is {insp.Disposition}; '{action}' requires {t.From}. Nothing was changed.");
        var ret = insp.SalesReturnItem!.SalesReturn!;
        var branchCode = await db.Branches.Where(b => b.BranchId == insp.BranchId).Select(b => b.BranchCode).FirstAsync(ct);

        return await BranchStock.WithDeadlockRetryAsync(db, async () =>
        {
            var now = DateTime.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var rows = await db.ReturnInspections.Where(i => i.ReturnInspectionId == inspectionId && i.Disposition == t.From)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Disposition, t.To).SetProperty(i => i.DecidedAt, now)
                    .SetProperty(i => i.DecidedByName, actor.Name), ct);
            if (rows != 1) return OpResult.Conflict("AlreadyDecided", "This line was already decided by someone else. Nothing was changed.");

            decimal qty = insp.Quantity;
            var group = Guid.NewGuid();
            var note = $"{ret.ReturnNumber} line {inspectionId}: {action}{(string.IsNullOrWhiteSpace(reason) ? "" : " - " + reason.Trim())}";
            if (!await BranchStock.TryDecrementAsync(db, insp.BranchId, insp.ProductId, t.FromBucket!, qty, now, ct))
                throw new InvalidOperationException($"{t.FromBucket} balance at branch {insp.BranchId} is lower than inspection line {inspectionId}.");
            var fromAfter = await BranchStock.BalanceAsync(db, insp.BranchId, insp.ProductId, t.FromBucket!, ct);
            db.StockMovements.Add(Movement(insp.ProductId, insp.BranchId, t.FromBucket!, t.MovementType, -qty, fromAfter, group,
                InspectionSource, inspectionId, ret.OrderId, actor, note, now));
            if (t.ToBucket is string to)
            {
                await BranchStock.IncrementAsync(db, insp.BranchId, insp.ProductId, to, qty, now, ct);
                if (to == StockBuckets.Available) await AdjustCompanyTotalAsync(db, insp.ProductId, qty, now, ct);
                var toAfter = await BranchStock.BalanceAsync(db, insp.BranchId, insp.ProductId, to, ct);
                db.StockMovements.Add(Movement(insp.ProductId, insp.BranchId, to, t.MovementType, qty, toAfter, group,
                    InspectionSource, inspectionId, ret.OrderId, actor, note, now));
            }
            db.ReturnDispositions.Add(new ReturnDisposition
            {
                ReturnInspectionId = inspectionId, Action = action, FromDisposition = t.From, ToDisposition = t.To,
                Quantity = insp.Quantity, Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
                SupplierId = supplierId, Reference = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim(),
                DecidedAt = now, DecidedByUserId = actor.UserId, DecidedByName = actor.Name
            });
            await db.SaveChangesAsync(ct);

            // Complete the return when every item is inspected and every line has a final disposition.
            var open = await db.ReturnInspections.AnyAsync(i => i.SalesReturnItem!.SalesReturnId == ret.SalesReturnId
                && !ReturnDispositionStates.Final.Contains(i.Disposition), ct);
            var uninspected = await db.SalesReturnItems.AnyAsync(i => i.SalesReturnId == ret.SalesReturnId && i.InspectedAt == null, ct);
            if (!open && !uninspected)
                await db.SalesReturns.Where(r => r.SalesReturnId == ret.SalesReturnId && r.Status == SalesReturnStatuses.Inspected)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, SalesReturnStatuses.Completed).SetProperty(r => r.CompletedAt, now), ct);
            await tx.CommitAsync(ct);
            var where = t.ToBucket switch
            {
                StockBuckets.Available => $"now AVAILABLE for sale at {branchCode}",
                StockBuckets.Quarantine => $"moved to QUARANTINE at {branchCode} (not sellable)",
                _ => $"removed from stock at {branchCode}"
            };
            return OpResult.Ok($"{insp.Quantity} unit(s) {where}.", new { inspectionId, disposition = t.To, returnCompleted = !open && !uninspected });
        }, log);
    }

    // ---------------------------------------------------------------- cancel a return request (before receipt)
    public async Task<OpResult> CancelReturnAsync(TenantCrmDbContext db, int returnId, string? reason, StockActor actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason)) return OpResult.Bad("ReasonRequired", "A reason is required.");
        var ret = await db.SalesReturns.AsNoTracking().Include(r => r.Items).FirstOrDefaultAsync(r => r.SalesReturnId == returnId, ct);
        if (ret is null) return OpResult.NotFound($"Return {returnId} not found.");
        if (ret.ReturnType == SalesReturnTypes.DeliveryRejection)
            return OpResult.Conflict("RejectionCannotBeCancelled", "A rejected delivery must be physically received; it cannot be withdrawn.");
        if (ret.Status != SalesReturnStatuses.AwaitingReceipt)
            return OpResult.Conflict("InvalidStatus", $"Return {ret.ReturnNumber} is {ret.Status}; only returns awaiting receipt can be cancelled.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var rows = await db.SalesReturns.Where(r => r.SalesReturnId == returnId && r.Status == SalesReturnStatuses.AwaitingReceipt)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, SalesReturnStatuses.Cancelled)
                .SetProperty(r => r.CancelledAt, DateTime.UtcNow).SetProperty(r => r.CancelledByName, actor.Name), ct);
        if (rows != 1) return OpResult.Conflict("ConcurrentChange", "The return was changed by someone else. Refresh and try again.");
        foreach (var item in ret.Items)
        {
            var q = item.Quantity;
            await db.OrderItemReturnBalances.Where(b => b.OrderItemId == item.OrderItemId && b.ReturnedQuantity >= q)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.ReturnedQuantity, b => b.ReturnedQuantity - q), ct);
        }
        await tx.CommitAsync(ct);
        return OpResult.Ok($"Return {ret.ReturnNumber} cancelled before receipt. The units can be returned again later.", new { salesReturnId = returnId });
    }

    // ---------------------------------------------------------------- helpers
    private static async Task AdjustCompanyTotalAsync(TenantCrmDbContext db, int productId, decimal delta, DateTime now, CancellationToken ct)
    {
        var rows = await db.Inventories.Where(i => i.ProductId == productId && i.QuantityOnHand + delta >= 0)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.QuantityOnHand, i => i.QuantityOnHand + delta).SetProperty(i => i.LastUpdatedAt, now), ct);
        if (rows == 0)
        {
            if (delta < 0) throw new InvalidOperationException($"Company stock total for product {productId} would go negative.");
            db.Inventories.Add(new Inventory { ProductId = productId, QuantityOnHand = delta, ReorderLevel = 0, LastUpdatedAt = now });
            await db.SaveChangesAsync(ct);
        }
    }

    private static StockMovement Movement(int productId, int branchId, string bucket, string type, decimal change, decimal after,
        Guid group, string sourceType, int? sourceId, int? orderId, StockActor actor, string reason, DateTime now) => new()
    {
        OccurredAt = now, ProductId = productId, BranchId = branchId, Bucket = bucket, MovementType = type,
        QuantityChange = change, QuantityBefore = after - change, QuantityAfter = after, MovementGroupId = group,
        SourceType = sourceType, SourceId = sourceId, OrderId = orderId,
        PerformedByUserId = actor.UserId, PerformedByName = actor.Name, Reason = reason.Length > 500 ? reason[..500] : reason
    };

    private static OrderStatusHistory History(int orderId, string from, string to, string? reason, string effect, StockActor actor) => new()
    {
        OrderId = orderId, FromStatus = from, ToStatus = to, Reason = reason, StockEffect = effect,
        ChangedAt = DateTime.UtcNow, ChangedByUserId = actor.UserId, ChangedByName = actor.Name
    };
}
