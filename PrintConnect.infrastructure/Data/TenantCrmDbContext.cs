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

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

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
            });

            // Separate complaint table. Migrated records remember their original InquiryId.
            builder.Entity<Complaint>(entity =>
            {
                entity.HasKey(x => x.ComplaintId);
                entity.Property(x => x.ComplaintId).ValueGeneratedOnAdd();
                entity.Property(x => x.CustomerName).HasMaxLength(100).IsRequired();
                entity.Property(x => x.Subject).HasMaxLength(200).IsRequired();
                entity.Property(x => x.Status).HasMaxLength(50).IsRequired();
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
        }
    }
}