using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;
using Printcconnect.api.Security;

namespace Printcconnect.api.Provisioning;

// Server-side account provisioning. NOT an HTTP endpoint: it only runs when an operator starts
// the API executable with "provision ..." on the server, using the server's own DB connection.
//
//   dotnet run --project Printcconnect.api -- provision verify
//   dotnet run --project Printcconnect.api -- provision link-company-user --email admin@pcstore.local --company 1 --role Admin --display-name "Store Admin"
//   dotnet run --project Printcconnect.api -- provision create-super-admin --email owner@platform.local
//   dotnet run --project Printcconnect.api -- provision create-company-user --email staff1@pcstore.local --company 1 --role Staff --display-name "Staff One"
//
// Passwords for new accounts are read from the PCSTORE_PROVISION_PASSWORD environment variable
// (or typed at a masked prompt when interactive). They are never accepted as arguments,
// never logged and never written to the audit log.
// Existing accounts are never modified credential-wise and never duplicated.
public static class ProvisioningCli
{
    public static bool IsProvisioningCommand(string[] args) =>
        args.Length > 0 && string.Equals(args[0], "provision", StringComparison.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(IServiceProvider rootServices, string[] args)
    {
        using var scope = rootServices.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<MasterCrmDbContext>();
        var users = sp.GetRequiredService<UserManager<IdentityUser>>();
        var roles = sp.GetRequiredService<RoleManager<IdentityRole>>();

        var command = args.Length > 1 ? args[1].ToLowerInvariant() : "help";
        var opts = ParseOptions(args.Skip(2).ToArray());
        Console.WriteLine($"Master database: {db.Database.GetDbConnection().DataSource} / {db.Database.GetDbConnection().Database}");

        try
        {
            return command switch
            {
                "verify" => await VerifyAsync(db),
                "link-company-user" => await LinkCompanyUserAsync(db, users, roles, opts),
                "create-super-admin" => await CreateSuperAdminAsync(db, users, roles, opts),
                "create-company-user" => await CreateCompanyUserAsync(db, users, roles, opts),
                _ => Help()
            };
        }
        catch (ProvisioningException ex)
        {
            Console.Error.WriteLine("REFUSED: " + ex.Message);
            return 2;
        }
    }

    private static int Help()
    {
        Console.WriteLine("Commands: verify | link-company-user | create-super-admin | create-company-user  (see ProvisioningCli.cs)");
        return 1;
    }

    // ---------- verify (read-only) ----------
    private static async Task<int> VerifyAsync(MasterCrmDbContext db)
    {
        var roleRows = await db.Roles.AsNoTracking().OrderBy(r => r.Name).Select(r => r.Name).ToListAsync();
        Console.WriteLine("Roles: " + (roleRows.Count == 0 ? "(none)" : string.Join(", ", roleRows)));

        var rows = await (from u in db.Users.AsNoTracking()
                          join cu in db.CompanyUsers.AsNoTracking() on u.Id equals cu.UserId into m
                          from cu in m.DefaultIfEmpty()
                          select new
                          {
                              u.Email, u.LockoutEnd,
                              Roles = (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id
                                       where ur.UserId == u.Id select r.Name).ToList(),
                              CompanyId = (int?)cu.CompanyId,
                              MemberActive = (bool?)cu.IsActive
                          }).ToListAsync();

        foreach (var r in rows.OrderBy(r => r.Email))
        {
            var locked = r.LockoutEnd is not null && r.LockoutEnd > DateTimeOffset.UtcNow ? " LOCKED" : "";
            Console.WriteLine($"  {r.Email,-35} roles=[{string.Join(",", r.Roles)}] company={(r.CompanyId?.ToString() ?? "-")} memberActive={(r.MemberActive?.ToString() ?? "-")}{locked}");
        }

        var activeCompanies = await db.Companies.AsNoTracking().Where(c => c.IsActive).Select(c => c.CompanyId).ToListAsync();
        foreach (var companyId in activeCompanies)
        {
            var activeAdmins = rows.Count(r => r.CompanyId == companyId && r.MemberActive == true && r.Roles.Contains(AppRoles.Admin));
            Console.WriteLine($"Company {companyId}: active Admin members = {activeAdmins}{(activeAdmins == 0 ? "  <-- WARNING: nobody can use this company once tenant authorization is enforced" : "")}");
        }
        return 0;
    }

    // ---------- link an EXISTING user to a company (credentials untouched) ----------
    private static async Task<int> LinkCompanyUserAsync(MasterCrmDbContext db, UserManager<IdentityUser> users,
        RoleManager<IdentityRole> roles, Dictionary<string, string> opts)
    {
        var email = Required(opts, "email");
        var companyId = int.Parse(Required(opts, "company"));
        var role = TenantRole(Required(opts, "role"));

        var user = await users.FindByEmailAsync(email)
                   ?? throw new ProvisioningException($"No existing account '{email}'. This command never creates accounts.");
        var displayName = opts.GetValueOrDefault("display-name") ?? user.UserName ?? email;
        await RequireActiveCompanyAsync(db, companyId);

        var currentRoles = await users.GetRolesAsync(user);
        if (currentRoles.Contains(AppRoles.SuperAdmin))
            throw new ProvisioningException("Account is a SuperAdmin; platform accounts cannot be tenant members.");
        var otherTenantRoles = currentRoles.Where(r => AppRoles.TenantRoles.Contains(r) && r != role).ToList();
        if (otherTenantRoles.Count > 0)
            throw new ProvisioningException($"Account already has tenant role(s) {string.Join(",", otherTenantRoles)}; role changes are not done here.");

        var existing = await db.CompanyUsers.FirstOrDefaultAsync(x => x.UserId == user.Id);
        if (existing is not null && existing.CompanyId != companyId)
            throw new ProvisioningException($"Account already belongs to company {existing.CompanyId}.");

        await EnsureRolesAsync(roles);
        var stampBefore = user.SecurityStamp; var hashBefore = user.PasswordHash;

        await using var tx = await db.Database.BeginTransactionAsync();
        var changed = false;
        if (!currentRoles.Contains(role))
        {
            Check(await users.AddToRoleAsync(user, role), "assign role");
            changed = true;
        }
        if (existing is null)
        {
            db.CompanyUsers.Add(new CompanyUser { UserId = user.Id, CompanyId = companyId, DisplayName = displayName, IsActive = true, CreatedAt = DateTime.UtcNow });
            changed = true;
        }
        else if (!existing.IsActive)
        {
            throw new ProvisioningException("Membership exists but is deactivated; reactivation is an Admin/Super Admin action, not done here.");
        }
        PlatformAudit.Add(db, "Provisioning.CompanyUserLinked", true, null, "provisioning-cli", "User", user.Id, companyId,
            new { email, role, created = existing is null, roleAdded = !currentRoles.Contains(role) });
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        // Prove the credentials were not altered (AddToRoleAsync does not touch them; this asserts it).
        var reloaded = await users.FindByIdAsync(user.Id);
        if (reloaded!.PasswordHash != hashBefore)
            throw new ProvisioningException("Password hash changed unexpectedly. Investigate immediately.");
        Console.WriteLine(changed
            ? $"OK: {email} is now {role} of company {companyId}. Password unchanged. Security stamp {(reloaded.SecurityStamp == stampBefore ? "unchanged" : "rotated by Identity role change")}."
            : $"OK: {email} was already {role} of company {companyId}. Nothing changed except an audit entry.");
        return 0;
    }

    // ---------- create the platform Super Admin ----------
    private static async Task<int> CreateSuperAdminAsync(MasterCrmDbContext db, UserManager<IdentityUser> users,
        RoleManager<IdentityRole> roles, Dictionary<string, string> opts)
    {
        var email = Required(opts, "email");
        if (await users.FindByEmailAsync(email) is not null)
            throw new ProvisioningException($"Account '{email}' already exists. Use a dedicated new email; existing accounts are never converted or overwritten.");

        var password = ReadNewPassword();
        await EnsureRolesAsync(roles);

        await using var tx = await db.Database.BeginTransactionAsync();
        var user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true, LockoutEnabled = true };
        Check(await users.CreateAsync(user, password), "create account");
        Check(await users.AddToRoleAsync(user, AppRoles.SuperAdmin), "assign SuperAdmin role");
        PlatformAudit.Add(db, "Provisioning.SuperAdminCreated", true, null, "provisioning-cli", "User", user.Id, null, new { email });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        Console.WriteLine($"OK: Super Admin '{email}' created. It has no company membership and cannot access tenant data.");
        return 0;
    }

    // ---------- create a NEW tenant user (Admin/Manager/Staff) ----------
    private static async Task<int> CreateCompanyUserAsync(MasterCrmDbContext db, UserManager<IdentityUser> users,
        RoleManager<IdentityRole> roles, Dictionary<string, string> opts)
    {
        var email = Required(opts, "email");
        var companyId = int.Parse(Required(opts, "company"));
        var role = TenantRole(Required(opts, "role"));
        var displayName = opts.GetValueOrDefault("display-name") ?? email;
        if (await users.FindByEmailAsync(email) is not null)
            throw new ProvisioningException($"Account '{email}' already exists. Use link-company-user for existing accounts.");
        await RequireActiveCompanyAsync(db, companyId);

        var password = ReadNewPassword();
        await EnsureRolesAsync(roles);

        await using var tx = await db.Database.BeginTransactionAsync();
        var user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true, LockoutEnabled = true };
        Check(await users.CreateAsync(user, password), "create account");
        Check(await users.AddToRoleAsync(user, role), "assign role");
        db.CompanyUsers.Add(new CompanyUser { UserId = user.Id, CompanyId = companyId, DisplayName = displayName, IsActive = true, CreatedAt = DateTime.UtcNow });
        PlatformAudit.Add(db, "Provisioning.CompanyUserCreated", true, null, "provisioning-cli", "User", user.Id, companyId, new { email, role });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        Console.WriteLine($"OK: {role} '{email}' created for company {companyId}.");
        return 0;
    }

    // ---------- helpers ----------
    private static async Task EnsureRolesAsync(RoleManager<IdentityRole> roles)
    {
        foreach (var name in AppRoles.All)
            if (!await roles.RoleExistsAsync(name))
                Check(await roles.CreateAsync(new IdentityRole(name) { Id = AppRoles.RoleIds[name] }), $"create role {name}");
    }

    private static async Task RequireActiveCompanyAsync(MasterCrmDbContext db, int companyId)
    {
        var company = await db.Companies.AsNoTracking().FirstOrDefaultAsync(c => c.CompanyId == companyId)
                      ?? throw new ProvisioningException($"Company {companyId} does not exist.");
        if (!company.IsActive) throw new ProvisioningException($"Company {companyId} is not active.");
    }

    private static string TenantRole(string value) =>
        AppRoles.TenantRoles.FirstOrDefault(r => string.Equals(r, value, StringComparison.OrdinalIgnoreCase))
        ?? throw new ProvisioningException($"Role must be one of {string.Join(", ", AppRoles.TenantRoles)}.");

    private static string ReadNewPassword()
    {
        var fromEnv = Environment.GetEnvironmentVariable("PCSTORE_PROVISION_PASSWORD");
        if (!string.IsNullOrEmpty(fromEnv)) return fromEnv;
        if (Console.IsInputRedirected)
            throw new ProvisioningException("Set PCSTORE_PROVISION_PASSWORD or run interactively to be prompted.");
        Console.Write("New password (hidden): ");
        var chars = new List<char>();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (chars.Count > 0) chars.RemoveAt(chars.Count - 1); continue; }
            chars.Add(key.KeyChar);
        }
        Console.WriteLine();
        return new string(chars.ToArray());
    }

    private static void Check(IdentityResult result, string step)
    {
        if (!result.Succeeded)
            throw new ProvisioningException($"{step} failed: {string.Join("; ", result.Errors.Select(e => e.Description))}");
    }

    private static string Required(Dictionary<string, string> opts, string key) =>
        opts.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : throw new ProvisioningException($"--{key} is required.");

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i].StartsWith("--")) result[args[i][2..]] = args[++i];
        return result;
    }

    private sealed class ProvisioningException(string message) : Exception(message);
}
