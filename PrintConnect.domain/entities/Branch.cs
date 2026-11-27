using PrintConnect.domain.entities;

namespace PrintConnect.domain.Entities
{
    // Phase 8C: a physical store/warehouse location inside ONE company's tenant database
    // (branches never get their own databases).
    public class Branch
    {
        public int BranchId { get; set; }
        public string BranchCode { get; set; } = string.Empty;
        public string BranchName { get; set; } = string.Empty;
        public string? Address { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }
        public string? UpdatedByUserId { get; set; }
        public string? UpdatedByName { get; set; }
    }

    public static class BranchDefaults
    {
        // Created by the Phase 8C migration with this fixed ID. Stage B ledger rows with BranchId NULL
        // (recorded before branches existed) belong to this branch.
        public const int MainBranchId = 1;
        public const string MainBranchCode = "MAIN";
    }

    // Phase 8C: stock balance per branch, product and bucket. Mirrors the StockMovements ledger:
    //   BranchInventories.Quantity = SUM(StockMovements.QuantityChange) for the same (branch, product, bucket),
    //   where ledger rows with BranchId NULL count as MAIN.
    // Company-wide sellable stock (Inventories.QuantityOnHand) = SUM(Quantity) over Bucket = 'Available'.
    // Stage D adds rows for other buckets (PendingInspection, Quarantine, ...) without a schema change.
    public class BranchInventory
    {
        public int BranchInventoryId { get; set; }
        public int BranchId { get; set; }
        public int ProductId { get; set; }
        public string Bucket { get; set; } = StockBuckets.Available;
        public decimal Quantity { get; set; }
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

        public Branch? Branch { get; set; }
        public Product? Product { get; set; }
    }

    // Phase 8C: stock moved between two branches. Basic transfers complete immediately
    // (dispatch and receipt in one transaction); Status allows a two-step flow later.
    public class StockTransfer
    {
        public int StockTransferId { get; set; }
        public string TransferNumber { get; set; } = string.Empty;   // computed: TRF-000001
        public int FromBranchId { get; set; }
        public int ToBranchId { get; set; }
        public string Status { get; set; } = StockTransferStatuses.Completed;
        public string? Notes { get; set; }
        public Guid? ClientRequestId { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string? CreatedByUserId { get; set; }
        public string? CreatedByName { get; set; }
        public DateTime? CompletedAt { get; set; }

        public Branch? FromBranch { get; set; }
        public Branch? ToBranch { get; set; }
        public List<StockTransferItem> Items { get; set; } = new();
    }

    public class StockTransferItem
    {
        public int StockTransferItemId { get; set; }
        public int StockTransferId { get; set; }
        public int ProductId { get; set; }
        public int Quantity { get; set; }

        public StockTransfer? StockTransfer { get; set; }
        public Product? Product { get; set; }
    }

    public static class StockTransferStatuses
    {
        public const string Completed = "Completed";
    }
}
