using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using PrintConnect.domain.entities;
using PrintConnect.domain.Entities;

namespace PrintConnect.infrastructure.Data
{
    public class MasterCrmDbContext : IdentityDbContext<IdentityUser>
    {
        public MasterCrmDbContext(DbContextOptions<MasterCrmDbContext> options) : base(options) { }

        public DbSet<Company> Companies => Set<Company>();
        public DbSet<CompanyDatabase> CompanyDatabases => Set<CompanyDatabase>();
        public DbSet<Device> Devices => Set<Device>();
        public DbSet<CompanyUser> CompanyUsers => Set<CompanyUser>();             // Phase 8A
        public DbSet<PlatformAuditLog> PlatformAuditLogs => Set<PlatformAuditLog>(); // Phase 8A
        public DbSet<SubscriptionPlan> SubscriptionPlans => Set<SubscriptionPlan>();             // Phase 9
        public DbSet<CompanySubscription> CompanySubscriptions => Set<CompanySubscription>();    // Phase 9
        public DbSet<TermsVersion> TermsVersions => Set<TermsVersion>();                         // Phase 9
        public DbSet<CompanyTermsAcceptance> CompanyTermsAcceptances => Set<CompanyTermsAcceptance>(); // Phase 9

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            // ---------- Phase 9: subscriptions and terms (new tables only) ----------
            builder.Entity<SubscriptionPlan>(entity =>
            {
                entity.HasKey(x => x.PlanId);
                entity.Property(x => x.PlanCode).HasMaxLength(30).IsRequired();
                entity.Property(x => x.PlanName).HasMaxLength(100).IsRequired();
                entity.Property(x => x.MonthlyPrice).HasPrecision(18, 2);
                entity.Property(x => x.IsActive).HasDefaultValue(true);
                entity.Property(x => x.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.HasIndex(x => x.PlanCode).IsUnique();
                entity.ToTable(t => t.HasCheckConstraint("CK_SubscriptionPlans_Limits",
                    "[MonthlyPrice] >= 0 AND [MaxUsers] > 0 AND [MaxBranches] > 0"));
            });

            builder.Entity<CompanySubscription>(entity =>
            {
                entity.HasKey(x => x.CompanySubscriptionId);
                entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
                entity.Property(x => x.StartDate).HasColumnType("date");
                entity.Property(x => x.EndDate).HasColumnType("date");
                entity.Property(x => x.Notes).HasMaxLength(500);
                entity.Property(x => x.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                // At most one current subscription per company.
                entity.HasIndex(x => x.CompanyId).IsUnique()
                      .HasFilter("[Status] IN ('Trial','Active','PastDue')")
                      .HasDatabaseName("UX_CompanySubscriptions_Current");
                entity.HasIndex(x => new { x.CompanyId, x.CompanySubscriptionId });
                entity.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Plan).WithMany().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Restrict);
                entity.ToTable(t =>
                {
                    t.HasCheckConstraint("CK_CompanySubscriptions_Status",
                        "[Status] IN ('Trial','Active','PastDue','Cancelled','Expired','Superseded')");
                    t.HasCheckConstraint("CK_CompanySubscriptions_Dates", "[EndDate] IS NULL OR [EndDate] >= [StartDate]");
                });
            });

            builder.Entity<TermsVersion>(entity =>
            {
                entity.HasKey(x => x.TermsVersionId);
                entity.Property(x => x.VersionLabel).HasMaxLength(30).IsRequired();
                entity.Property(x => x.Title).HasMaxLength(200).IsRequired();
                entity.Property(x => x.Content).IsRequired();
                entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
                entity.Property(x => x.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                entity.Property(x => x.PublishedByUserId).HasMaxLength(450);
                entity.HasIndex(x => x.VersionLabel).IsUnique();
                // At most one published version at any time.
                entity.HasIndex(x => x.Status).IsUnique().HasFilter("[Status] = 'Published'")
                      .HasDatabaseName("UX_TermsVersions_Published");
                entity.ToTable(t => t.HasCheckConstraint("CK_TermsVersions_Status", "[Status] IN ('Draft','Published','Retired')"));
            });

            builder.Entity<CompanyTermsAcceptance>(entity =>
            {
                entity.HasKey(x => x.CompanyTermsAcceptanceId);
                entity.Property(x => x.AcceptedByUserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.AcceptedByName).HasMaxLength(256).IsRequired();
                entity.Property(x => x.AcceptedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.HasIndex(x => new { x.CompanyId, x.TermsVersionId }).IsUnique();
                entity.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.TermsVersion).WithMany().HasForeignKey(x => x.TermsVersionId).OnDelete(DeleteBehavior.Restrict);
            });

            // Phase 8A: one company per user. Role comes from Identity (AspNetUserRoles).
            builder.Entity<CompanyUser>(entity =>
            {
                entity.HasKey(x => x.CompanyUserId);
                entity.Property(x => x.UserId).HasMaxLength(450).IsRequired();
                entity.Property(x => x.DisplayName).HasMaxLength(150).IsRequired();
                entity.Property(x => x.CreatedByUserId).HasMaxLength(450);
                entity.Property(x => x.DeactivatedByUserId).HasMaxLength(450);
                entity.Property(x => x.IsActive).HasDefaultValue(true);
                entity.Property(x => x.CreatedAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.RowVersion).IsRowVersion();
                entity.HasIndex(x => x.UserId).IsUnique();
                entity.HasIndex(x => x.CompanyId);
                entity.HasOne<IdentityUser>()
                      .WithMany()
                      .HasForeignKey(x => x.UserId)
                      .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.Company)
                      .WithMany()
                      .HasForeignKey(x => x.CompanyId)
                      .OnDelete(DeleteBehavior.Restrict);
            });

            // Phase 8A: append-only audit trail (UPDATE/DELETE blocked by trigger in the migration).
            builder.Entity<PlatformAuditLog>(entity =>
            {
                entity.HasKey(x => x.PlatformAuditLogId);
                entity.Property(x => x.OccurredAt).HasDefaultValueSql("SYSUTCDATETIME()");
                entity.Property(x => x.ActorUserId).HasMaxLength(450);
                entity.Property(x => x.ActorEmail).HasMaxLength(256);
                entity.Property(x => x.Action).HasMaxLength(100).IsRequired();
                entity.Property(x => x.TargetType).HasMaxLength(100);
                entity.Property(x => x.TargetId).HasMaxLength(100);
                entity.Property(x => x.IpAddress).HasMaxLength(64);
                entity.HasIndex(x => x.OccurredAt);
                entity.HasIndex(x => new { x.CompanyId, x.OccurredAt });
                // Trigger present: EF must not use OUTPUT without INTO on inserts.
                entity.ToTable(t => t.HasTrigger("TR_PlatformAuditLogs_AppendOnly"));
            });

            builder.Entity<Company>(entity =>
            {
                entity.HasKey(x => x.CompanyId);
                entity.Property(x => x.CompanyCode).HasMaxLength(50).IsRequired();
                entity.HasIndex(x => x.CompanyCode).IsUnique();
            });

            builder.Entity<CompanyDatabase>(entity =>
            {
                entity.HasKey(x => x.CompanyDatabaseId);
                entity.HasOne(x => x.Company)
                      .WithMany()
                      .HasForeignKey(x => x.CompanyId)
                      .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<Device>(entity =>
            {
                entity.HasKey(x => x.DeviceId);
                entity.Property(x => x.DeviceCode).HasMaxLength(50).IsRequired();
                entity.Property(x => x.DeviceName).HasMaxLength(200).IsRequired();
                entity.HasOne(x => x.Company)
                      .WithMany(x => x.Devices)
                      .HasForeignKey(x => x.CompanyId)
                      .OnDelete(DeleteBehavior.Restrict);
            });
        }
    }

    // --- FACTORY FOR MASTER CLOUD MIGRATION ---
    public class MasterCrmDbContextDesignTimeFactory : IDesignTimeDbContextFactory<MasterCrmDbContext>
    {
        public MasterCrmDbContext CreateDbContext(string[] args)
        {
            var optionsBuilder = new DbContextOptionsBuilder<MasterCrmDbContext>();

            optionsBuilder.UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=PCStoreCRM_Master;Trusted_Connection=True;TrustServerCertificate=True;");

            return new MasterCrmDbContext(optionsBuilder.Options);
        }
    }
}