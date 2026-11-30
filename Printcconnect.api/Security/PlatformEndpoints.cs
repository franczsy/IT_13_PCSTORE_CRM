using System.Data;
using System.Net.Mail;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.entities;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;

namespace Printcconnect.api.Security;

internal static class PlatformEndpoints
{
    internal static void MapPlatformAdministration(this RouteGroupBuilder platform)
    {
        platform.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (SqlException ex) when (ex.Number == 1205)
            {
                return Conflict("Another platform action changed these records. Refresh and try again.");
            }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 1205 or 2601 or 2627 })
            {
                return Conflict("Another platform action changed or created these records. Refresh and try again.");
            }
        });
        platform.MapGet("/companies", ListCompaniesAsync);
        platform.MapPost("/companies", RegisterCompanyAsync);
        platform.MapPut("/companies/{companyId:int}", RenameCompanyAsync);
        platform.MapPost("/companies/{companyId:int}/suspend", (
            int companyId, ChangeReason request, MasterCrmDbContext db, HttpContext http, CancellationToken ct) =>
            SetCompanyStatusAsync(companyId, false, request, db, http, ct));
        platform.MapPost("/companies/{companyId:int}/activate", (
            int companyId, ChangeReason request, MasterCrmDbContext db, HttpContext http, CancellationToken ct) =>
            SetCompanyStatusAsync(companyId, true, request, db, http, ct));

        platform.MapGet("/companies/{companyId:int}/admins", ListAdminsAsync);
        platform.MapPost("/companies/{companyId:int}/admins", CreateAdminAsync);
        platform.MapPost("/admins/{userId}/deactivate", (
            string userId, ChangeReason request, UserManager<IdentityUser> users, MasterCrmDbContext db, HttpContext http, CancellationToken ct) =>
            SetAdminStatusAsync(userId, false, request, users, db, http, ct));
        platform.MapPost("/admins/{userId}/activate", (
            string userId, ChangeReason request, UserManager<IdentityUser> users, MasterCrmDbContext db, HttpContext http, CancellationToken ct) =>
            SetAdminStatusAsync(userId, true, request, users, db, http, ct));

        platform.MapGet("/audit-logs", ListAuditAsync);
    }

    private static async Task<IResult> ListCompaniesAsync(MasterCrmDbContext db, CancellationToken ct) =>
        Results.Ok(await db.Companies.AsNoTracking().OrderBy(c => c.CompanyName).ThenBy(c => c.CompanyId)
            .Select(c => new
            {
                c.CompanyId, c.CompanyCode, c.CompanyName, c.IsActive, c.CreatedAt,
                databaseReady = db.CompanyDatabases.Any(mapping => mapping.CompanyId == c.CompanyId && mapping.IsActive),
                memberCount = db.CompanyUsers.Count(member => member.CompanyId == c.CompanyId && member.IsActive)
            }).ToListAsync(ct));

    private static async Task<IResult> RegisterCompanyAsync(RegisterCompany request, MasterCrmDbContext db,
        IConfiguration config, HttpContext http, CancellationToken ct)
    {
        var code = request.Company?.CompanyCode?.Trim();
        var name = request.Company?.CompanyName?.Trim();
        var server = request.CompanyDb?.ServerName?.Trim();
        var database = request.CompanyDb?.DatabaseName?.Trim();
        var credentialKey = request.CompanyDb?.CredentialKey?.Trim() ?? "";
        if (!ValidText(code, 50) || !ValidText(name, 200) || !ValidText(server, 255) || !ValidText(database, 128) ||
            credentialKey.Length > 128 || credentialKey.Any(c => char.IsControl(c) || c is ':' or ';'))
            return Invalid("Enter a company code, company name, SQL Server and tenant database with valid lengths.");

        var connection = db.Database.GetDbConnection();
        var approved = config.GetSection("Platform:AllowedTenantServers").GetChildren().Select(entry => entry.Value);
        if (!string.Equals(connection.DataSource, server, StringComparison.OrdinalIgnoreCase) &&
            !approved.Contains(server, StringComparer.OrdinalIgnoreCase))
            return Invalid("This SQL Server has not been approved for tenant registration.");
        if (new[] { connection.Database, "master", "model", "msdb", "tempdb" }.Contains(database, StringComparer.OrdinalIgnoreCase))
            return Invalid("Choose a separately provisioned tenant database.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (await db.Companies.AnyAsync(c => c.CompanyCode.ToUpper() == code!.ToUpperInvariant(), ct))
            return Conflict("This company code is already registered.");
        if (await db.CompanyDatabases.AnyAsync(m => m.DatabaseName.ToUpper() == database!.ToUpperInvariant() ||
            (credentialKey != "" && m.CredentialKey.ToUpper() == credentialKey.ToUpperInvariant()), ct))
            return Conflict("This database name or credential key is already assigned.");

        var company = new Company { CompanyCode = code!, CompanyName = name! };
        db.Companies.Add(company);
        db.CompanyDatabases.Add(new CompanyDatabase
        {
            Company = company, ServerName = server!, DatabaseName = database!, CredentialKey = credentialKey
        });
        await db.SaveChangesAsync(ct);
        Audit(db, http, "Company.Created", "Company", company.CompanyId.ToString(), company.CompanyId,
            new { company.CompanyCode, company.CompanyName });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { company.CompanyId });
    }

    private static async Task<IResult> RenameCompanyAsync(int companyId, RenameCompany request,
        MasterCrmDbContext db, HttpContext http, CancellationToken ct)
    {
        var name = request.CompanyName?.Trim();
        if (!ValidText(name, 200)) return Invalid("Enter a company name up to 200 characters.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var old = await db.Companies.Where(c => c.CompanyId == companyId).Select(c => c.CompanyName).SingleOrDefaultAsync(ct);
        if (old is null) return Results.NotFound();
        if (string.Equals(old, name, StringComparison.Ordinal)) return Results.NoContent();

        var changed = await db.Companies.Where(c => c.CompanyId == companyId && EF.Functions.Collate(c.CompanyName, "Latin1_General_100_BIN2") == old)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CompanyName, name!), ct);
        if (changed == 0) return Conflict("The company name changed. Refresh and try again.");
        Audit(db, http, "Company.Renamed", "Company", companyId.ToString(), companyId, new { previousName = old, companyName = name });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> SetCompanyStatusAsync(int companyId, bool active, ChangeReason request,
        MasterCrmDbContext db, HttpContext http, CancellationToken ct)
    {
        var reason = request.Reason?.Trim();
        if (!ValidText(reason, 500)) return Invalid("Enter a reason up to 500 characters.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var changed = await db.Companies.Where(c => c.CompanyId == companyId && c.IsActive != active)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsActive, active), ct);
        if (changed == 0)
            return await db.Companies.AnyAsync(c => c.CompanyId == companyId, ct) ? Results.NoContent() : Results.NotFound();

        Audit(db, http, active ? "Company.Activated" : "Company.Suspended", "Company", companyId.ToString(), companyId, new { reason });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static IQueryable<CompanyUser> AdminMemberships(MasterCrmDbContext db) =>
        db.CompanyUsers.Where(member => db.UserRoles.Any(link => link.UserId == member.UserId &&
            db.Roles.Any(role => role.Id == link.RoleId && role.Name == AppRoles.Admin)) &&
            !db.UserRoles.Any(link => link.UserId == member.UserId &&
            db.Roles.Any(role => role.Id == link.RoleId && role.Name != AppRoles.Admin)));

    private static async Task<IResult> ListAdminsAsync(int companyId, MasterCrmDbContext db, CancellationToken ct)
    {
        if (!await db.Companies.AnyAsync(c => c.CompanyId == companyId, ct)) return Results.NotFound();
        var admins = from member in AdminMemberships(db).AsNoTracking()
                     join user in db.Users.AsNoTracking() on member.UserId equals user.Id
                     where member.CompanyId == companyId
                     orderby member.DisplayName, member.UserId
                     select new
                     {
                         member.UserId, member.DisplayName, user.Email, member.IsActive, member.CreatedAt, member.DeactivatedAt
                     };
        return Results.Ok(await admins.ToListAsync(ct));
    }

    private static async Task<IResult> CreateAdminAsync(int companyId, CreateAdmin request, UserManager<IdentityUser> users,
        MasterCrmDbContext db, HttpContext http, CancellationToken ct)
    {
        var email = request.Email?.Trim();
        var name = request.DisplayName?.Trim();
        if (!ValidText(email, 256) || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email ||
            !ValidText(name, 150) || request.Password is not { Length: > 0 and <= 256 })
            return Invalid("Enter a valid email, display name and password.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var company = await db.Companies.AsNoTracking().SingleOrDefaultAsync(c => c.CompanyId == companyId, ct);
        if (company is null) return Results.NotFound();
        if (!company.IsActive) return Conflict("Activate the company before creating an administrator.");
        if (await users.FindByEmailAsync(email!) is not null || await users.FindByNameAsync(email!) is not null)
            return Conflict("An account already uses this email.");
        if (!await db.Roles.AnyAsync(r => r.Name == AppRoles.Admin, ct))
            return Results.Problem("The administrator role has not been provisioned.");

        var user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true, LockoutEnabled = true };
        var created = await users.CreateAsync(user, request.Password);
        if (!created.Succeeded) return Invalid(string.Join(" ", created.Errors.Select(error => error.Description)));
        var role = await users.AddToRoleAsync(user, AppRoles.Admin);
        if (!role.Succeeded) return Conflict("Unable to assign the administrator role. No account was saved.");
        db.CompanyUsers.Add(new CompanyUser
        {
            CompanyId = companyId, UserId = user.Id, DisplayName = name!, IsActive = true,
            CreatedByUserId = http.User.FindFirstValue(ClaimTypes.NameIdentifier)
        });
        Audit(db, http, "AdminUser.Created", "User", user.Id, companyId);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { userId = user.Id });
    }

    private static async Task<IResult> SetAdminStatusAsync(string userId, bool active, ChangeReason request,
        UserManager<IdentityUser> users, MasterCrmDbContext db, HttpContext http, CancellationToken ct)
    {
        var reason = request.Reason?.Trim();
        if (!ValidText(reason, 500)) return Invalid("Enter a reason up to 500 characters.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var member = await AdminMemberships(db).SingleOrDefaultAsync(m => m.UserId == userId, ct);
        if (member is null) return Results.NotFound();
        if (member.IsActive == active) return Results.NoContent();

        var user = await users.FindByIdAsync(userId);
        if (user is null) return Results.NotFound();
        if (active && !await db.Companies.AnyAsync(c => c.CompanyId == member.CompanyId && c.IsActive, ct))
            return Conflict("Activate the company before reactivating its administrator.");

        member.IsActive = active;
        member.DeactivatedAt = active ? null : DateTime.UtcNow;
        member.DeactivatedByUserId = active ? null : http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        user.LockoutEnabled = true;
        user.LockoutEnd = active ? null : DateTimeOffset.MaxValue;
        user.AccessFailedCount = 0;
        Audit(db, http, active ? "AdminUser.Activated" : "AdminUser.Deactivated", "User", userId, member.CompanyId, new { reason });

        try
        {
            // Identity saves the lockout, membership and audit together on the same context.
            // Rotating the stamp also revokes previously issued bearer and refresh tokens.
            var result = await users.UpdateSecurityStampAsync(user);
            if (!result.Succeeded) return Conflict("The account changed. Refresh and try again.");
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("The account changed. Refresh and try again.");
        }
        return Results.NoContent();
    }

    private static async Task<IResult> ListAuditAsync(MasterCrmDbContext db, int? companyId, string? action,
        DateTimeOffset? from, DateTimeOffset? to, int? take, CancellationToken ct)
    {
        if (from > to || action?.Length > 100) return Invalid("Check the audit filters.");
        var query = db.PlatformAuditLogs.AsNoTracking();
        if (companyId.HasValue) query = query.Where(a => a.CompanyId == companyId);
        if (!string.IsNullOrWhiteSpace(action)) query = query.Where(a => a.Action == action);
        if (from is { } start) query = query.Where(a => a.OccurredAt >= start.UtcDateTime);
        if (to is { } end) query = query.Where(a => a.OccurredAt <= end.UtcDateTime);
        return Results.Ok(await query.OrderByDescending(a => a.OccurredAt).ThenByDescending(a => a.PlatformAuditLogId)
            .Take(Math.Clamp(take ?? 100, 1, 500))
            .Select(a => new
            {
                a.PlatformAuditLogId, a.OccurredAt, a.Action, a.Succeeded, a.ActorEmail,
                a.TargetType, a.TargetId, a.CompanyId, a.DetailsJson
            }).ToListAsync(ct));
    }

    private static void Audit(MasterCrmDbContext db, HttpContext http, string action, string type, string id, int companyId, object? details = null) =>
        PlatformAudit.Add(db, action, true, http.User.FindFirstValue(ClaimTypes.NameIdentifier), http.User.Identity?.Name,
            type, id, companyId, details, http.Connection.RemoteIpAddress?.ToString());

    private static IResult Invalid(string message) => Results.BadRequest(new { message });
    private static IResult Conflict(string message) => Results.Conflict(new { message });
    private static bool ValidText(string? value, int max) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl);

    internal sealed record RegisterCompany(CompanyInput? Company, DatabaseInput? CompanyDb);
    internal sealed record CompanyInput(string? CompanyCode, string? CompanyName);
    internal sealed record DatabaseInput(string? ServerName, string? DatabaseName, string? CredentialKey);
    internal sealed record RenameCompany(string? CompanyName);
    internal sealed record ChangeReason(string? Reason);
    internal sealed record CreateAdmin(string? Email, string? DisplayName, string? Password);
}
