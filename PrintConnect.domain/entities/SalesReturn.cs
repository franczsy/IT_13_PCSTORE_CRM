using PrintConnect.domain.entities;

namespace PrintConnect.domain.Entities
{
    // Phase 8D: a customer return or a rejected delivery for ONE order.
    // Goods never go straight to sellable stock: Receive -> PendingInspection -> Inspect -> Manager decision.
    public class SalesReturn
    {
        public int SalesReturnId { get; set; }
        public string ReturnNumber { get; set; } = string.Empty;      // computed: RET-000001
        public int OrderId { get; set; }
        public string ReturnType { get; set; } = SalesReturnTypes.CustomerReturn;
        public string Status { get; set; } = SalesReturnStatuses.AwaitingReceipt;
        public string Reason { get; set; } = string.Empty;
        public int SellingBranchId { get; set; }                       // branch the order was sold from
        public int? ReceivingBranchId { get; set; }                    // set when physically received
        public Guid? ClientRequestId { get; set; }
        public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
        public string? RequestedByUserId { get; set; }
        public string? RequestedByName { get; set; }
        public DateTime? ReceivedAt { get; set; }
        public string? ReceivedByUserId { get; set; }
        public string? ReceivedByName { get; set; }
        public DateTime? CompletedAt { get; set; }
        public DateTime? CancelledAt { get; set; }
        public string? CancelledByName { get; set; }

        public Order? Order { get; set; }
        public List<SalesReturnItem> Items { get; set; } = new();
    }

    public class SalesReturnItem
    {
        public int SalesReturnItemId { get; set; }
        public int SalesReturnId { get; set; }
        public int OrderItemId { get; set; }
        public int ProductId { get; set; }
        public int Quantity { get; set; }
        public decimal UnitPriceSnapshot { get; set; }                 // copied from OrderItems.UnitPrice
        public DateTime? InspectedAt { get; set; }                    // set once; prevents double inspection

        public SalesReturn? SalesReturn { get; set; }
        public Product? Product { get; set; }
        public List<ReturnInspection> Inspections { get; set; } = new();
    }

    // One inspection result line (an item can be split: e.g. 2 resellable + 1 defective).
    public class ReturnInspection
    {
        public int ReturnInspectionId { get; set; }
        public int SalesReturnItemId { get; set; }
        public int ProductId { get; set; }
        public int BranchId { get; set; }                              // receiving branch (where the goods are)
        public int Quantity { get; set; }
        public string Condition { get; set; } = ReturnConditions.Resellable;
        public string? Notes { get; set; }
        public string Disposition { get; set; } = ReturnDispositionStates.AwaitingDecision;
        public DateTime InspectedAt { get; set; } = DateTime.UtcNow;
        public string? InspectedByUserId { get; set; }
        public string? InspectedByName { get; set; }
        public DateTime? DecidedAt { get; set; }
        public string? DecidedByName { get; set; }

        public SalesReturnItem? SalesReturnItem { get; set; }
    }

    // Append-only log of every Manager decision on an inspection line (DB trigger blocks UPDATE/DELETE).
    public class ReturnDisposition
    {
        public long ReturnDispositionId { get; set; }
        public int ReturnInspectionId { get; set; }
        public string Action { get; set; } = string.Empty;
        public string FromDisposition { get; set; } = string.Empty;
        public string ToDisposition { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public string? Reason { get; set; }
        public int? SupplierId { get; set; }
        public string? Reference { get; set; }
        public DateTime DecidedAt { get; set; } = DateTime.UtcNow;
        public string? DecidedByUserId { get; set; }
        public string? DecidedByName { get; set; }
    }

    // Per order line: how many units are eligible for return (verified Sale deduction) and how many
    // are already claimed by return requests. CHECK (ReturnedQuantity <= EligibleQuantity) in the database.
    public class OrderItemReturnBalance
    {
        public int OrderItemId { get; set; }
        public int EligibleQuantity { get; set; }
        public int ReturnedQuantity { get; set; }
    }

    // Append-only audit of order status changes made by the Stage D workflow (DB trigger blocks UPDATE/DELETE).
    public class OrderStatusHistory
    {
        public long OrderStatusHistoryId { get; set; }
        public int OrderId { get; set; }
        public string FromStatus { get; set; } = string.Empty;
        public string ToStatus { get; set; } = string.Empty;
        public string? Reason { get; set; }
        public string? StockEffect { get; set; }
        public DateTime ChangedAt { get; set; } = DateTime.UtcNow;
        public string? ChangedByUserId { get; set; }
        public string? ChangedByName { get; set; }
    }

    public static class SalesReturnTypes
    {
        public const string CustomerReturn = "CustomerReturn";
        public const string DeliveryRejection = "DeliveryRejection";
    }

    public static class SalesReturnStatuses
    {
        public const string AwaitingReceipt = "AwaitingReceipt";   // requested / rejected delivery in transit
        public const string Received = "Received";                 // in PendingInspection at the receiving branch
        public const string Inspected = "Inspected";               // every item inspected, decisions pending
        public const string Completed = "Completed";               // every inspection line has a final disposition
        public const string Cancelled = "Cancelled";               // withdrawn before receipt
    }

    public static class ReturnConditions
    {
        public const string Resellable = "Resellable";
        public const string Defective = "Defective";
    }

    public static class ReturnDispositionStates
    {
        public const string AwaitingDecision = "AwaitingDecision";
        public const string Restocked = "Restocked";               // final
        public const string Quarantined = "Quarantined";
        public const string SupplierReturned = "SupplierReturned"; // final
        public const string Repaired = "Repaired";                 // final (back to Available)
        public const string WrittenOff = "WrittenOff";             // final
        public static readonly string[] Final = [Restocked, SupplierReturned, Repaired, WrittenOff];
    }

    public static class OrderStatuses
    {
        public const string Pending = "Pending";
        public const string Paid = "Paid";
        public const string OutForDelivery = "OutForDelivery";
        public const string Delivered = "Delivered";
        public const string Cancelled = "Cancelled";
        public const string DeliveryRejected = "DeliveryRejected";
    }
}
