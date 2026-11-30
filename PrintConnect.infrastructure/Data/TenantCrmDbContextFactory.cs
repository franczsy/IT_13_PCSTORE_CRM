using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore.Design;

namespace PrintConnect.infrastructure.Data
{
    // Thrown when a company is inactive/suspended or has no active database mapping. The API maps it to 403.
    public sealed class TenantUnavailableException(string message) : Exception(message);

    public interface ITenantCrmDbContextFactory
    {
        Task<TenantCrmDbContext> CreateAsync(int companyId);
    }

    public class TenantCrmDbContextFactory : ITenantCrmDbContextFactory
    {
        private readonly MasterCrmDbContext _masterDb;
        private readonly IConfiguration _configuration;

        public TenantCrmDbContextFactory(MasterCrmDbContext masterDb, IConfiguration configuration)
        {
            _masterDb = masterDb;
            _configuration = configuration;
        }

        public async Task<TenantCrmDbContext> CreateAsync(int companyId)
        {
            // Phase 8A: the company itself must be active too (suspension), not only its DB mapping.
            var companyDb = await _masterDb.CompanyDatabases
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.CompanyId == companyId && x.IsActive && x.Company!.IsActive);

            if (companyDb == null)
            {
                throw new TenantUnavailableException($"Company {companyId} is not available (inactive, suspended or not provisioned).");
            }

            var userId = _configuration[$"TenantCredentials:{companyDb.CredentialKey}:UserId"];
            var password = _configuration[$"TenantCredentials:{companyDb.CredentialKey}:Password"];

            var connection = new SqlConnectionStringBuilder
            {
                DataSource = companyDb.ServerName,
                InitialCatalog = companyDb.DatabaseName,
                TrustServerCertificate = true,
                IntegratedSecurity = string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(password)
            };
            if (!connection.IntegratedSecurity)
            {
                connection.UserID = userId;
                connection.Password = password;
                connection.Encrypt = SqlConnectionEncryptOption.Optional;
                connection.MultipleActiveResultSets = true;
            }
            var options = new DbContextOptionsBuilder<TenantCrmDbContext>()
                .UseSqlServer(connection.ConnectionString)
                .Options;

            return new TenantCrmDbContext(options);
        }
    }

    // --- FACTORY FOR TENANT CLOUD MIGRATION ---
    public class TenantCrmDbContextDesignTimeFactory : IDesignTimeDbContextFactory<TenantCrmDbContext>
    {
        public TenantCrmDbContext CreateDbContext(string[] args)
        {
            var optionsBuilder = new DbContextOptionsBuilder<TenantCrmDbContext>();

            // Updated with the Tenant's specific public server and credentials
            optionsBuilder.UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=PCStoreCRM_Tenant;Trusted_Connection=True;TrustServerCertificate=True;");

            return new TenantCrmDbContext(optionsBuilder.Options);
        }
    }
}