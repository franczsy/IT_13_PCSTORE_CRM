using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.entities;
using PrintConnect.domain.Entities;

namespace PrintConnect.infrastructure.Data
{
    public class TenantCrmDbContext : DbContext
    {
        public TenantCrmDbContext(DbContextOptions<TenantCrmDbContext> options) : base(options) { }

        // Tables
        public DbSet<Product> Products => Set<Product>();
        public DbSet<Inquiry> Inquiries => Set<Inquiry>();
        public DbSet<Complaint> Complaints => Set<Complaint>();
        public DbSet<Customer> Customers => Set<Customer>();
        public DbSet<Order> Orders => Set<Order>();
        public DbSet<OrderItem> OrderItems => Set<OrderItem>();
        public DbSet<Supplier> Suppliers => Set<Supplier>();       // Added
        public DbSet<Inventory> Inventories => Set<Inventory>();   // Added
        public DbSet<StockMovement> StockMovements => Set<StockMovement>(); // Phase 8B
        public DbSet<Branch> Branches => Set<Branch>();                                 // Phase 8C
        public DbSet<BranchInventory> BranchInventories => Set<BranchInventory>();     // Phase 8C
        public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();           // Phase 8C
        public DbSet<StockTransferItem> StockTransferItems => Set<StockTransferItem>(); // Phase 8C
        public DbSet<SalesReturn> SalesReturns => Set<SalesReturn>();                       // Phase 8D
        public DbSet<SalesReturnItem> SalesReturnItems => Set<SalesReturnItem>();           // Phase 8D
        public DbSet<ReturnInspection> ReturnInspections => Set<ReturnInspection>();        // Phase 8D
        public DbSet<ReturnDisposition> ReturnDispositions => Set<ReturnDisposition>();     // Phase 8D
        public DbSet<OrderItemReturnBalance> OrderItemReturnBalances => Set<OrderItemReturnBalance>(); // Phase 8D
        public DbSet<OrderStatusHistory> OrderStatusHistory => Set<OrderStatusHistory>();   // Phase 8D
        public DbSet<CustomerAssignment> CustomerAssignments => Set<CustomerAssignment>();  // Phase 9
        public DbSet<Lead> Leads => Set<Lead>();                                            // Phase 9
        public DbSet<FollowUp> FollowUps => Set<FollowUp>();                                // Phase 9
        public DbSet<Promotion> Promotions => Set<Promotion>();                             // Phase 9
        public DbSet<BusinessSetting> BusinessSettings => Set<BusinessSetting>();           // Phase 9

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);
            ConfigurePhase9(builder);

            // Product Configuration
            builder.Entity<Product>(entity =>
            {
                entity.HasKey(x => x.ProductId);
                entity.Property(x => x.ProductId).ValueGeneratedOnAdd();
                entity.Property(x => x.ProductCode).HasMaxLength(50).IsRequired();
                entity.Property(x => x.ProductName).HasMaxLength(200).IsRequired();
                entity.Property(x => x.UnitPrice).HasPrecision(18, 2);
                entity.HasIndex(x => x.ProductCode).IsUnique();
            });

            // Inquiry Configuration
            builder.Entity<Inquiry>(entity =>
            {
                entity.HasKey(x => x.InquiryId);
                entity.Property(x => x.InquiryId).ValueGeneratedOnAdd();
                entity.Property(x => x.CustomerName).HasMaxLength(100).IsRequired();
                entity.Property(x => x.Subject).HasMaxLength(200).IsRequired();
                entity.Property(x => x.Type).HasMaxLength(50).IsRequired();
                entity.Property(x => x.Status).HasMaxLength(50).IsRequired();
                // Phase 10: optional customer rating (Feedback only, enforced by the API).
                entity.ToTable(t => t.HasCheckConstraint("CK_Inquiries_Rating", "[Rating] IS NULL OR ([Rating] >= 1 AND [Rating] <= 5)"));
            });

            // Separate complaint table. Migrated records remember their original InquiryId.
            builder.Entity<Complaint>(entity =>
            {
                entity.HasKey(x => x.ComplaintId);
                entity.Property(x => x.ComplaintId).ValueGeneratedOnAdd();
                entity.Property(x => x.CustomerName).HasMaxLength(100).IsRequired();
                entity.Property(x => x.Subject).HasMaxLength(200).IsRequired();
                entity.Property(x => x.Status).HasMaxLength(50).IsRequired();
                entity.Property(x => x.UpdatedByName).HasMaxLength(256);   // Phase 10
                entity.HasIndex(x => x.LegacyInquiryId).IsUnique().HasFilter("[LegacyInquiryId] IS NOT NULL");
            });

            // Customer Configuration
            builder.Entity<Customer>(entity =>
            {
                entity.HasKey(x => x.CustomerId);
                entity.Property(x => x.CustomerId).ValueGeneratedOnAdd();
                entity.Property(x => x.CustomerName).HasMaxLength(150).IsRequired();
                entity.Property(x => x.EmailAddress).HasMaxLength(150);
                entity.Property(x => x.PhoneNumber).HasMaxLength(50);
            });

            // Order Configuration
            builder.Entity<Order>(entity =>
            {
                entity.HasKey(x => x.OrderId);
                entity.Property(x => x.TotalAmount).HasPrecision(18, 2);
                // Phase 8B: idempotency key; historical orders keep NULL.
                entity.HasIndex(x => x.ClientRequestId).IsUnique().HasFilter("[ClientRequestId] IS NOT NULL");
                // Phase 8C: selling branch (NULL for historical orders).
                entity.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Customer)
                      .WithMany()
                      .HasForeignKey(x => x.CustomerId)
                      .OnDelete(DeleteBehavior.Restrict);
            });

            // OrderItem Configuration
            builder.Entity<OrderItem>(entity =>
            {
                entity.HasKey(x => x.OrderItemId);
                entity.Property(x => x.UnitPrice).HasPrecision(18, 2);
                entity.HasOne(x => x.Order)
                      .WithMany(x => x.OrderItems)
                      .HasForeignKey(x => x.OrderId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            // Supplier Configuration
            builder.Entity<Supplier>(entity =>
            {
                entity.HasKey(x => x.SupplierId);
                entity.Property(x => x.SupplierId).ValueGeneratedOnAdd();
                entity.Property(x => x.SupplierCode).HasMaxLength(50).IsRequired();
                entity.HasIndex(x => x.SupplierCode).IsUnique();
            });

            // Inventory Configuration
            builder.Entity<Inventory>(entity =>
            {
                entity.HasKey(x => x.InventoryId);
                entity.Property(x => x.InventoryId).ValueGeneratedOnAdd();
                entity.Property(x => x.QuantityOnHand).HasPrecision(18, 2);
                entity.Property(x => x.ReorderLevel).HasPrecision(18, 2);

                // Phase 8B: one inventory row per product (was a non-unique index) and stock can never go negative.
                entity.HasIndex(x => x.ProductId).IsUnique();
                entity.ToTable(t => t.HasCheckConstraint("CK_Inventories_QuantityOnHand_NonNegative", "[QuantityOnHand] >= 0"));

                entity.HasOne(x => x.Product)
                      .WithMany()
                      .HasForeignKey(x => x.ProductId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            // Phase 8B: append-only stock ledger. See StockMovement for the branch-compatible design.
            builder.Entity<StockMovement>(entity =>
            {
                entity.HasKey(x => x.StockMovementId);
                entity.Property(x => x.OccurredAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.Bucket).HasMaxLength(30).IsRequired();
                entity.Property(x => x.MovementType).HasMaxLength(40).IsRequired();
                entity.Property(x => x.QuantityChange).HasPrecision(18, 2);
                entity.Property(x => x.QuantityBefore).HasPrecision(18, 2);
                entity.Property(x => x.QuantityAfter).HasPrecision(18, 2);
                entity.Property(x => x.SourceType).HasMaxLength(40);
                entity.Property(x => x.PerformedByUserId).HasMaxLength(450);
                entity.Property(x => x.PerformedByName).HasMaxLength(256);
                entity.Property(x => x.Reason).HasMaxLength(500);

                entity.HasIndex(x => new { x.ProductId, x.OccurredAt });
                entity.HasIndex(x => x.OrderId);
                entity.HasIndex(x => x.MovementGroupId);
                // A given source line can post a given movement type to a given bucket only once
                // (e.g. one Sale deduction per OrderItem). Database-level protection against double deduction.
                entity.HasIndex(x => new { x.SourceType, x.SourceId, x.MovementType, x.Bucket })
                      .IsUnique()
                      .HasFilter("[SourceId] IS NOT NULL")
                      .HasDatabaseName("UX_StockMovements_Source");

                entity.HasOne(x => x.Product)
                      .WithMany()
                      .HasForeignKey(x => x.ProductId)
                      .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<Order>()
                      .WithMany()
                      .HasForeignKey(x => x.OrderId)
                      .OnDelete(DeleteBehavior.Restrict);
                // Phase 8C: FK for the (already existing, nullable) BranchId. NULL rows = MAIN (pre-branch history).
                entity.HasOne<Branch>()
                      .WithMany()
                      .HasForeignKey(x => x.BranchId)
                      .OnDelete(DeleteBehavior.Restrict);

                entity.ToTable(t =>
                {
                    t.HasCheckConstraint("CK_StockMovements_QuantityChange_NonZero", "[QuantityChange] <> 0");
                    t.HasCheckConstraint("CK_StockMovements_Balance", "[QuantityAfter] = [QuantityBefore] + [QuantityChange]");
                    t.HasCheckConstraint("CK_StockMovements_NonNegative", "[QuantityBefore] >= 0 AND [QuantityAfter] >= 0");
                    t.HasTrigger("TR_StockMovements_AppendOnly");
                });
            });

            // ---------- Phase 8C: branches, branch stock, transfers ----------
            builder.Entity<Branch>(entity =>
            {
                entity.HasKey(x => x.BranchId);
                entity.Property(x => x.BranchCode).HasMaxLength(20).IsRequired();
                entity.Property(x => x.BranchName).HasMaxLength(150).IsRequired();
                entity.Property(x => x.Address).HasMaxLength(300);
                entity.Property(x => x.IsActive).HasDefaultValue(true);
                entity.Property(x => x.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.UpdatedByUserId).HasMaxLength(450);
                entity.Property(x => x.UpdatedByName).HasMaxLength(256);
                entity.HasIndex(x => x.BranchCode).IsUnique();
            });

            builder.Entity<BranchInventory>(entity =>
            {
                entity.HasKey(x => x.BranchInventoryId);
                entity.Property(x => x.Bucket).HasMaxLength(30).IsRequired();
                entity.Property(x => x.Quantity).HasPrecision(18, 2);
                entity.Property(x => x.UpdatedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.HasIndex(x => new { x.BranchId, x.ProductId, x.Bucket }).IsUnique();
                entity.HasIndex(x => new { x.ProductId, x.Bucket });
                entity.HasOne(x => x.Branch).WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
                entity.ToTable(t => t.HasCheckConstraint("CK_BranchInventories_Quantity_NonNegative", "[Quantity] >= 0"));
            });

            builder.Entity<StockTransfer>(entity =>
            {
                entity.HasKey(x => x.StockTransferId);
                entity.Property(x => x.TransferNumber).HasMaxLength(20)
                      .HasComputedColumnSql("CONCAT('TRF-', RIGHT(CONCAT('000000', [StockTransferId]), 6))", stored: true);
                entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
                entity.Property(x => x.Notes).HasMaxLength(500);
                entity.Property(x => x.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedByName).HasMaxLength(256);
                entity.HasIndex(x => x.ClientRequestId).IsUnique().HasFilter("[ClientRequestId] IS NOT NULL");
                entity.HasIndex(x => x.CreatedAt);
                entity.HasOne(x => x.FromBranch).WithMany().HasForeignKey(x => x.FromBranchId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.ToBranch).WithMany().HasForeignKey(x => x.ToBranchId).OnDelete(DeleteBehavior.Restrict);
                entity.ToTable(t => t.HasCheckConstraint("CK_StockTransfers_DifferentBranches", "[FromBranchId] <> [ToBranchId]"));
            });

            builder.Entity<StockTransferItem>(entity =>
            {
                entity.HasKey(x => x.StockTransferItemId);
                entity.HasIndex(x => new { x.StockTransferId, x.ProductId }).IsUnique();
                entity.HasOne(x => x.StockTransfer).WithMany(x => x.Items).HasForeignKey(x => x.StockTransferId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
                entity.ToTable(t => t.HasCheckConstraint("CK_StockTransferItems_Quantity_Positive", "[Quantity] > 0"));
            });

            // ---------- Phase 8D: returns and rejections ----------
            builder.Entity<SalesReturn>(entity =>
            {
                entity.HasKey(x => x.SalesReturnId);
                entity.Property(x => x.ReturnNumber).HasMaxLength(20)
                      .HasComputedColumnSql("CONCAT('RET-', RIGHT(CONCAT('000000', [SalesReturnId]), 6))", stored: true);
                entity.Property(x => x.ReturnType).HasMaxLength(30).IsRequired();
                entity.Property(x => x.Status).HasMaxLength(30).IsRequired();
                entity.Property(x => x.Reason).HasMaxLength(500).IsRequired();
                entity.Property(x => x.RequestedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.RequestedByUserId).HasMaxLength(450);
                entity.Property(x => x.RequestedByName).HasMaxLength(256);
                entity.Property(x => x.ReceivedByUserId).HasMaxLength(450);
                entity.Property(x => x.ReceivedByName).HasMaxLength(256);
                entity.Property(x => x.CancelledByName).HasMaxLength(256);
                entity.HasIndex(x => x.ClientRequestId).IsUnique().HasFilter("[ClientRequestId] IS NOT NULL");
                entity.HasIndex(x => x.OrderId);
                entity.HasIndex(x => x.Status);
                entity.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<Branch>().WithMany().HasForeignKey(x => x.SellingBranchId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<Branch>().WithMany().HasForeignKey(x => x.ReceivingBranchId).OnDelete(DeleteBehavior.Restrict);
                entity.ToTable(t =>
                {
                    t.HasCheckConstraint("CK_SalesReturns_Type", "[ReturnType] IN ('CustomerReturn','DeliveryRejection')");
                    t.HasCheckConstraint("CK_SalesReturns_Status", "[Status] IN ('AwaitingReceipt','Received','Inspected','Completed','Cancelled')");
                });
            });

            builder.Entity<SalesReturnItem>(entity =>
            {
                entity.HasKey(x => x.SalesReturnItemId);
                entity.Property(x => x.UnitPriceSnapshot).HasPrecision(18, 2);
                entity.HasIndex(x => new { x.SalesReturnId, x.OrderItemId }).IsUnique();
                entity.HasIndex(x => x.OrderItemId);
                entity.HasOne(x => x.SalesReturn).WithMany(x => x.Items).HasForeignKey(x => x.SalesReturnId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<OrderItem>().WithMany().HasForeignKey(x => x.OrderItemId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
                entity.ToTable(t => t.HasCheckConstraint("CK_SalesReturnItems_Quantity_Positive", "[Quantity] > 0"));
            });

            builder.Entity<ReturnInspection>(entity =>
            {
                entity.HasKey(x => x.ReturnInspectionId);
                entity.Property(x => x.Condition).HasMaxLength(20).IsRequired();
                entity.Property(x => x.Disposition).HasMaxLength(30).IsRequired();
                entity.Property(x => x.Notes).HasMaxLength(500);
                entity.Property(x => x.InspectedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.InspectedByUserId).HasMaxLength(450);
                entity.Property(x => x.InspectedByName).HasMaxLength(256);
                entity.Property(x => x.DecidedByName).HasMaxLength(256);
                entity.HasIndex(x => x.SalesReturnItemId);
                entity.HasIndex(x => x.Disposition);
                entity.HasOne(x => x.SalesReturnItem).WithMany(x => x.Inspections).HasForeignKey(x => x.SalesReturnItemId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<Branch>().WithMany().HasForeignKey(x => x.BranchId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<PrintConnect.domain.entities.Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
                entity.ToTable(t =>
                {
                    t.HasCheckConstraint("CK_ReturnInspections_Quantity_Positive", "[Quantity] > 0");
                    t.HasCheckConstraint("CK_ReturnInspections_Condition", "[Condition] IN ('Resellable','Defective')");
                    t.HasCheckConstraint("CK_ReturnInspections_Disposition",
                        "[Disposition] IN ('AwaitingDecision','Restocked','Quarantined','SupplierReturned','Repaired','WrittenOff')");
                    // Only resellable goods can be restocked straight from inspection.
                    t.HasCheckConstraint("CK_ReturnInspections_RestockResellable", "[Disposition] <> 'Restocked' OR [Condition] = 'Resellable'");
                });
            });

            builder.Entity<ReturnDisposition>(entity =>
            {
                entity.HasKey(x => x.ReturnDispositionId);
                entity.Property(x => x.Action).HasMaxLength(30).IsRequired();
                entity.Property(x => x.FromDisposition).HasMaxLength(30).IsRequired();
                entity.Property(x => x.ToDisposition).HasMaxLength(30).IsRequired();
                entity.Property(x => x.Reason).HasMaxLength(500);
                entity.Property(x => x.Reference).HasMaxLength(100);
                entity.Property(x => x.DecidedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.DecidedByUserId).HasMaxLength(450);
                entity.Property(x => x.DecidedByName).HasMaxLength(256);
                entity.HasIndex(x => x.ReturnInspectionId);
                entity.HasOne<ReturnInspection>().WithMany().HasForeignKey(x => x.ReturnInspectionId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<Supplier>().WithMany().HasForeignKey(x => x.SupplierId).OnDelete(DeleteBehavior.Restrict);
                entity.ToTable(t => t.HasTrigger("TR_ReturnDispositions_AppendOnly"));
            });

            builder.Entity<OrderItemReturnBalance>(entity =>
            {
                entity.HasKey(x => x.OrderItemId);
                entity.Property(x => x.OrderItemId).ValueGeneratedNever();
                entity.HasOne<OrderItem>().WithOne().HasForeignKey<OrderItemReturnBalance>(x => x.OrderItemId).OnDelete(DeleteBehavior.Restrict);
                entity.ToTable(t => t.HasCheckConstraint("CK_OrderItemReturnBalances_Range",
                    "[EligibleQuantity] >= 0 AND [ReturnedQuantity] >= 0 AND [ReturnedQuantity] <= [EligibleQuantity]"));
            });

            builder.Entity<OrderStatusHistory>(entity =>
            {
                entity.HasKey(x => x.OrderStatusHistoryId);
                entity.Property(x => x.FromStatus).HasMaxLength(30).IsRequired();
                entity.Property(x => x.ToStatus).HasMaxLength(30).IsRequired();
                entity.Property(x => x.Reason).HasMaxLength(500);
                entity.Property(x => x.StockEffect).HasMaxLength(500);
                entity.Property(x => x.ChangedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.ChangedByUserId).HasMaxLength(450);
                entity.Property(x => x.ChangedByName).HasMaxLength(256);
                entity.HasIndex(x => x.OrderId);
                entity.HasOne<Order>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
                entity.ToTable(t => t.HasTrigger("TR_OrderStatusHistory_AppendOnly"));
            });
        }

        // ---------- Phase 9: customer assignments, leads, follow-ups, promotions, business settings ----------
        // New tables only. Customers / Orders are referenced with Restrict so CRM rows can never delete history.
        private static void ConfigurePhase9(ModelBuilder builder)
        {
            static string In(params string[] values) => string.Join(",", values.Select(v => $"'{v}'"));

            builder.Entity<CustomerAssignment>(entity =>
            {
                entity.HasKey(x => x.CustomerAssignmentId);
                entity.Property(x => x.UserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.UserName).HasMaxLength(256).IsRequired();
                entity.Property(x => x.Source).HasMaxLength(30).IsRequired();
                entity.Property(x => x.IsActive).HasDefaultValue(true);
                entity.Property(x => x.AssignedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.AssignedByUserId).HasMaxLength(450);
                entity.Property(x => x.AssignedByName).HasMaxLength(256);
                entity.Property(x => x.RevokedByName).HasMaxLength(256);
                // One active assignment per (customer, user); revoked rows stay as history.
                entity.HasIndex(x => new { x.CustomerId, x.UserId }).IsUnique().HasFilter("[IsActive] = 1")
                      .HasDatabaseName("UX_CustomerAssignments_Active");
                entity.HasIndex(x => new { x.UserId, x.IsActive });
                entity.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
                entity.ToTable(t => t.HasCheckConstraint("CK_CustomerAssignments_Source", $"[Source] IN ({In(CustomerAssignmentSources.All)})"));
            });

            builder.Entity<Lead>(entity =>
            {
                entity.HasKey(x => x.LeadId);
                entity.Property(x => x.ContactName).HasMaxLength(150).IsRequired();
                entity.Property(x => x.EmailAddress).HasMaxLength(150);
                entity.Property(x => x.PhoneNumber).HasMaxLength(50);
                entity.Property(x => x.Source).HasMaxLength(50).IsRequired();
                entity.Property(x => x.Interest).HasMaxLength(300).IsRequired();
                entity.Property(x => x.Stage).HasMaxLength(20).IsRequired();
                entity.Property(x => x.EstimatedValue).HasPrecision(18, 2);
                entity.Property(x => x.Notes).HasMaxLength(1000);
                entity.Property(x => x.AssignedToUserId).HasMaxLength(450);
                entity.Property(x => x.AssignedToName).HasMaxLength(256);
                entity.Property(x => x.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedByName).HasMaxLength(256);
                entity.Property(x => x.UpdatedByUserId).HasMaxLength(450);
                entity.Property(x => x.UpdatedByName).HasMaxLength(256);
                entity.HasIndex(x => new { x.AssignedToUserId, x.Stage });
                entity.HasIndex(x => x.CustomerId);
                entity.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
                entity.ToTable(t =>
                {
                    t.HasCheckConstraint("CK_Leads_Stage", $"[Stage] IN ({In(LeadStages.All)})");
                    t.HasCheckConstraint("CK_Leads_EstimatedValue", "[EstimatedValue] IS NULL OR [EstimatedValue] >= 0");
                });
            });

            builder.Entity<FollowUp>(entity =>
            {
                entity.HasKey(x => x.FollowUpId);
                entity.Property(x => x.FollowUpType).HasMaxLength(20).IsRequired();
                entity.Property(x => x.Subject).HasMaxLength(200).IsRequired();
                entity.Property(x => x.Notes).HasMaxLength(1000);
                entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
                entity.Property(x => x.Outcome).HasMaxLength(500);
                entity.Property(x => x.AssignedToUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.AssignedToName).HasMaxLength(256).IsRequired();
                entity.Property(x => x.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedByName).HasMaxLength(256);
                entity.Property(x => x.CompletedByUserId).HasMaxLength(450);
                entity.Property(x => x.CompletedByName).HasMaxLength(256);
                entity.HasIndex(x => new { x.AssignedToUserId, x.Status, x.DueAt });
                entity.HasIndex(x => x.CustomerId);
                entity.HasIndex(x => x.LeadId);
                entity.HasIndex(x => x.PromotionId);
                entity.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Promotion).WithMany().HasForeignKey(x => x.PromotionId).OnDelete(DeleteBehavior.Restrict);
                entity.ToTable(t =>
                {
                    t.HasCheckConstraint("CK_FollowUps_Status", $"[Status] IN ({In(FollowUpStatuses.All)})");
                    t.HasCheckConstraint("CK_FollowUps_Type", $"[FollowUpType] IN ({In(FollowUpTypes.All)})");
                });
            });

            builder.Entity<Promotion>(entity =>
            {
                entity.HasKey(x => x.PromotionId);
                entity.Property(x => x.PromotionCode).HasMaxLength(30).IsRequired();
                entity.Property(x => x.Name).HasMaxLength(150).IsRequired();
                entity.Property(x => x.PromotionType).HasMaxLength(40).IsRequired();
                entity.Property(x => x.Description).HasMaxLength(1000);
                entity.Property(x => x.DiscountPercent).HasPrecision(5, 2);
                entity.Property(x => x.DiscountAmount).HasPrecision(18, 2);
                entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
                entity.Property(x => x.StartDate).HasColumnType("date");
                entity.Property(x => x.EndDate).HasColumnType("date");
                entity.Property(x => x.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                entity.Property(x => x.CreatedByName).HasMaxLength(256);
                entity.Property(x => x.UpdatedByName).HasMaxLength(256);
                entity.HasIndex(x => x.PromotionCode).IsUnique();
                entity.ToTable(t =>
                {
                    t.HasCheckConstraint("CK_Promotions_Type", $"[PromotionType] IN ({In(PromotionTypes.All)})");
                    t.HasCheckConstraint("CK_Promotions_Status", $"[Status] IN ({In(PromotionStatuses.All)})");
                    t.HasCheckConstraint("CK_Promotions_Dates", "[EndDate] >= [StartDate]");
                    t.HasCheckConstraint("CK_Promotions_Discount",
                        "([DiscountPercent] IS NULL OR ([DiscountPercent] > 0 AND [DiscountPercent] <= 100)) AND ([DiscountAmount] IS NULL OR [DiscountAmount] >= 0)");
                });
            });

            builder.Entity<BusinessSetting>(entity =>
            {
                entity.HasKey(x => x.SettingKey);
                entity.Property(x => x.SettingKey).HasMaxLength(100);
                entity.Property(x => x.SettingValue).HasMaxLength(2000).IsRequired();
                entity.Property(x => x.UpdatedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.UpdatedByUserId).HasMaxLength(450);
                entity.Property(x => x.UpdatedByName).HasMaxLength(256);
            });
        }
    }
}