using PrintConnect.domain.entities;

namespace PrintConnect.domain.Entities
{
    // Phase 8B: append-only stock ledger (tenant DB). A database trigger rejects UPDATE/DELETE;
    // corrections are recorded as new movements.
    //
    // Single-entry design: each row changes exactly ONE stock bucket at ONE location by QuantityChange.
    // A move between buckets or branches (Stage C transfers, Stage D inspections) is two rows sharing a
    // MovementGroupId. This keeps Stage C/D additive: no column or meaning changes later.
    //
    //   Bucket   : "Available" in Stage B (sellable stock = Inventories.QuantityOnHand).
    //              Stage D adds PendingInspection / Quarantine / AwaitingSupplier.
    //   BranchId : NULL in Stage B = company-level stock before branch tracking (treated as MAIN).
    //              Stage C adds the Branches table and an FK; existing NULL rows stay valid.
    public class StockMovement
    {
        public long StockMovementId { get; set; }
        public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
        public int ProductId { get; set; }
        public int? BranchId { get; set; }
        public string Bucket { get; set; } = StockBuckets.Available;
        public string MovementType { get; set; } = string.Empty;
        public decimal QuantityChange { get; set; }   // signed: sale = negative
        public decimal QuantityBefore { get; set; }   // bucket balance before this movement
        public decimal QuantityAfter { get; set; }    // = QuantityBefore + QuantityChange (DB CHECK)
        public Guid MovementGroupId { get; set; } = Guid.NewGuid();
        public string? SourceType { get; set; }       // e.g. "OrderItem", "InventoryAdjustment", "Migration"
        public int? SourceId { get; set; }            // e.g. OrderItemId
        public int? OrderId { get; set; }             // related order, when any
        public string? PerformedByUserId { get; set; }
        public string? PerformedByName { get; set; }
        public string? Reason { get; set; }

        public Product? Product { get; set; }
    }

    public static class StockBuckets
    {
        public const string Available = "Available";
        public const string PendingInspection = "PendingInspection"; // Phase 8D: received returns, not sellable
        public const string Quarantine = "Quarantine";               // Phase 8D: defective, not sellable
    }

    public static class StockMovementTypes
    {
        public const string OpeningBalance = "OpeningBalance"; // baseline from existing stock at migration
        public const string Sale = "Sale";                     // completed (Paid) sale
        public const string Adjustment = "Adjustment";         // manual Set Stock
        public const string StockCreated = "StockCreated";     // first inventory record for a product
        public const string TransferOut = "TransferOut";       // Phase 8C: leaves the source branch
        public const string TransferIn = "TransferIn";         // Phase 8C: arrives at the destination branch
        public const string CancelRelease = "CancelRelease";   // Phase 8D: unfulfilled order cancelled; verified deduction released
        public const string ReturnReceived = "ReturnReceived"; // Phase 8D: returned goods arrive (PendingInspection)
        public const string ReturnRestocked = "ReturnRestocked";     // PendingInspection -> Available (Manager)
        public const string ReturnQuarantined = "ReturnQuarantined"; // PendingInspection -> Quarantine (Manager)
        public const string SupplierReturn = "SupplierReturn";       // Quarantine -> out to supplier
        public const string ReturnRepaired = "ReturnRepaired";       // Quarantine -> Available after repair
        public const string WriteOff = "WriteOff";                   // Quarantine -> out (scrapped)
    }
}
