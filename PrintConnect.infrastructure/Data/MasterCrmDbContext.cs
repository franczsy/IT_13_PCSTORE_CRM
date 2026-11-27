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

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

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