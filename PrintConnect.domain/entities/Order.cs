using System;
using System.Collections.Generic;

namespace PrintConnect.domain.Entities
{
    public class Order
    {
        public int OrderId { get; set; }
        public int CustomerId { get; set; }
        public DateTime OrderDate { get; set; } = DateTime.UtcNow;
        public decimal TotalAmount { get; set; }

        // "Pending", "Paid", "Delivered"
        public string Status { get; set; } = "Pending";

        // Phase 8B: client-generated idempotency key. A repeated submission with the same key returns
        // the original order instead of creating (and deducting) again. NULL for all historical orders.
        public Guid? ClientRequestId { get; set; }

        // Phase 8C: selling branch for new orders. NULL for historical orders (before branches existed).
        public int? BranchId { get; set; }

        // Navigation property
        public Customer? Customer { get; set; }
        public List<OrderItem> OrderItems { get; set; } = new();
    }
}