using System.Data;
using System.Net.Mail;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;
using Printcconnect.api.Crm;

namespace Printcconnect.api.Security;

// Phase 9: "Manage Staff Accounts and Permissions" inside ONE company (/tenant/{companyId}/team, Manager or Admin).
// Privilege boundaries, enforced here and never in the client:
//   - Manager: may create, rename, deactivate and reactivate Staff accounts only.
//   - Admin:   may do the same for Staff and Manager accounts, and change a member between Staff and Manager.
//   - Nobody manages their own account here, and nobody can create, change or deactivate Admin or Super Admin
//     accounts here (company Admins are managed by the Super Admin on /platform).
//   - Members of another company are invisible (404) even when their user ID is known.
// Permissions = the member's tenant role plus their customer / lead / follow-up assignments.
internal static class TeamEndpoints
{
    internal static void MapTeamManagement(this RouteGroupBuilder tenant)
    {
        var team = tenant.MapGroup("/team").RequireAuthorization(Policies.TenantManagerOrAdmin);
        team.MapGet("", ListAsync);
        team.MapPost("", CreateAsync);
        team.MapPut("/{userId}", RenameAsync);
        team.MapPost("/{userId}/role", ChangeRoleAsync).RequireAuthorization(Policies.TenantAdmin);
        team.MapPost("/{userId}/deactivate", (int companyId, string userId, TeamReason request, UserManager<IdentityUser> users,
            MasterCrmDbContext db, AccessResolver resolver, HttpContext http, CancellationToken ct) =>
            SetActiveAsync(companyId, userId, false, request, users, db, resolver, http, ct));
        team.MapPost("/{userId}/activate", (int companyId, string userId, TeamReason request, UserManager<IdentityUser> users,
            MasterCrmDbContext db, AccessResolver resolver, HttpContext http, CancellationToken ct) =>
            SetActiveAsync(companyId, userId, true, request, users, db, resolver, http, ct));
    }

    // Roles a caller may create or manage. Admin and SuperAdmin are never manageable here.
    internal static string[] ManageableRoles(string? callerRole) => callerRole switch
    {
        AppRoles.Admin => [AppRoles.Manager, AppRoles.Staff],
        AppRoles.Manager => [AppRoles.Staff],
        _ => []
    };

    private static async Task<IResult> ListAsync(int companyId, MasterCrmDbContext db, AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        var me = await resolver.ResolveAsync(user);
        var manageable = ManageableRoles(me.TenantRole);
        return Results.Ok((await TeamDirectory.ListAsync(db, companyId, ct)).Select(m => new
        {
            m.UserId, m.DisplayName, m.Email, m.Role, m.IsActive, m.CreatedAt, m.DeactivatedAt,
            IsSelf = m.UserId == me.UserId,
            CanManage = m.UserId != me.UserId && m.Role is not null && manageable.Contains(m.Role)
        }));
    }

    private static async Task<IResult> CreateAsync(int companyId, CreateMember request, UserManager<IdentityUser> users, MasterCrmDbContext db,
        AccessResolver resolver, HttpContext http, CancellationToken ct)
    {
        var me = await resolver.ResolveAsync(http.User);
        var role = AppRoles.All.FirstOrDefault(r => string.Equals(r, request.Role?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (role is null) return Invalid("Choose a role: Staff or Manager.");
        if (!ManageableRoles(me.TenantRole).Contains(role))
            return Forbidden(role is AppRoles.Admin or AppRoles.SuperAdmin
                ? "Administrator accounts are created by the platform Super Admin, not from the team page."
                : $"Your role ({me.TenantRole}) cannot create {role} accounts.");
        var email = request.Email?.Trim();
        var name = request.DisplayName?.Trim();
        if (!ValidText(email, 256) || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email ||
            !ValidText(name, 150) || request.Password is not { Length: > 0 and <= 256 })
            return Invalid("Enter a valid email, display name and password.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await db.Companies.AnyAsync(c => c.CompanyId == companyId && c.IsActive, ct)) return Conflict("The company is not active.");
        if (await users.FindByEmailAsync(email!) is not null || await users.FindByNameAsync(email!) is not null)
            return Conflict("An account already uses this email.");
        var account = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true, LockoutEnabled = true };
        var created = await users.CreateAsync(account, request.Password);
        if (!created.Succeeded) return Invalid(string.Join(" ", created.Errors.Select(e => e.Description)));
        if (!(await users.AddToRoleAsync(account, role)).Succeeded) return Conflict("Unable to assign the role. No account was saved.");
        db.CompanyUsers.Add(new CompanyUser
        {
            CompanyId = companyId, UserId = account.Id, DisplayName = name!, IsActive = true, CreatedAt = DateTime.UtcNow, CreatedByUserId = me.UserId
        });
        Audit(db, http, "TenantUser.Created", account.Id, companyId, new { role, createdByRole = me.TenantRole });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { userId = account.Id, message = $"{role} account created for {name}." });
    }

    private static async Task<IResult> RenameAsync(int companyId, string userId, RenameMember request, MasterCrmDbContext db,
        AccessResolver resolver, HttpContext http, CancellationToken ct)
    {
        var name = request.DisplayName?.Trim();
        if (!ValidText(name, 150)) return Invalid("Enter a display name up to 150 characters.");
        var (target, denied) = await AuthorizeTargetAsync(companyId, userId, db, resolver, http, ct);
        if (denied is not null) return denied;
        var member = await db.CompanyUsers.SingleAsync(m => m.UserId == userId && m.CompanyId == companyId, ct);
        member.DisplayName = name!;
        Audit(db, http, "TenantUser.Renamed", userId, companyId, new { target!.Role });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { message = "Display name saved." });
    }

    private static async Task<IResult> ChangeRoleAsync(int companyId, string userId, ChangeRole request, UserManager<IdentityUser> users,
        MasterCrmDbContext db, AccessResolver resolver, HttpContext http, CancellationToken ct)
    {
        var role = AppRoles.All.FirstOrDefault(r => string.Equals(r, request.Role?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (role is null) return Invalid("Choose a role: Staff or Manager.");
        var (target, denied) = await AuthorizeTargetAsync(companyId, userId, db, resolver, http, ct);
        if (denied is not null) return denied;
        var me = await resolver.ResolveAsync(http.User);
        if (!ManageableRoles(me.TenantRole).Contains(role))
            return Forbidden("Members can only be moved between Staff and Manager. Administrator accounts are managed by the Super Admin.");
        if (target!.Role == role) return Results.Ok(new { message = $"Already {role}." });

        var account = await users.FindByIdAsync(userId);
        if (account is null) return Results.NotFound();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!(await users.RemoveFromRoleAsync(account, target.Role!)).Succeeded || !(await users.AddToRoleAsync(account, role)).Succeeded)
            return Conflict("The role could not be changed. Refresh and try again.");
        Audit(db, http, "TenantUser.RoleChanged", userId, companyId, new { from = target.Role, to = role });
        // The new role is enforced on the next request (roles are read per request); rotating the stamp also
        // signs the member out so their desktop session reloads its role.
        if (!(await users.UpdateSecurityStampAsync(account)).Succeeded) return Conflict("The account changed. Refresh and try again.");
        await tx.CommitAsync(ct);
        return Results.Ok(new { message = $"{target.DisplayName} is now {role}. They must sign in again." });
    }

    private static async Task<IResult> SetActiveAsync(int companyId, string userId, bool active, TeamReason request, UserManager<IdentityUser> users,
        MasterCrmDbContext db, AccessResolver resolver, HttpContext http, CancellationToken ct)
    {
        var reason = request.Reason?.Trim();
        if (!ValidText(reason, 500)) return Invalid("Enter a reason up to 500 characters.");
        var (target, denied) = await AuthorizeTargetAsync(companyId, userId, db, resolver, http, ct);
        if (denied is not null) return denied;
        var me = await resolver.ResolveAsync(http.User);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var member = await db.CompanyUsers.SingleAsync(m => m.UserId == userId && m.CompanyId == companyId, ct);
        if (member.IsActive == active) return Results.Ok(new { message = active ? "Already active." : "Already inactive." });
        var account = await users.FindByIdAsync(userId);
        if (account is null) return Results.NotFound();
        member.IsActive = active;
        member.DeactivatedAt = active ? null : DateTime.UtcNow;
        member.DeactivatedByUserId = active ? null : me.UserId;
        account.LockoutEnabled = true;
        account.LockoutEnd = active ? null : DateTimeOffset.MaxValue;
        account.AccessFailedCount = 0;
        Audit(db, http, active ? "TenantUser.Activated" : "TenantUser.Deactivated", userId, companyId, new { target!.Role, reason });
        try
        {
            // Saves lockout, membership and audit together; the new stamp revokes existing bearer and refresh tokens.
            if (!(await users.UpdateSecurityStampAsync(account)).Succeeded) return Conflict("The account changed. Refresh and try again.");
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException) { return Conflict("The account changed. Refresh and try again."); }
        return Results.Ok(new { message = active ? $"{target.DisplayName} can sign in again." : $"{target.DisplayName} was deactivated and signed out." });
    }

    // The target must be a member of THIS company (else 404), not the caller, and in a role the caller may manage (else 403).
    private static async Task<(TeamDirectory.Member? Target, IResult? Denied)> AuthorizeTargetAsync(int companyId, string userId,
        MasterCrmDbContext db, AccessResolver resolver, HttpContext http, CancellationToken ct)
    {
        var me = await resolver.ResolveAsync(http.User);
        var target = (await TeamDirectory.ListAsync(db, companyId, ct)).FirstOrDefault(m => m.UserId == userId);
        if (target is null) return (null, Results.NotFound(new { message = "No such member in your company." }));
        if (target.UserId == me.UserId) return (null, Forbidden("You cannot change your own account from the team page."));
        if (target.Role is null || !ManageableRoles(me.TenantRole).Contains(target.Role))
            return (null, Forbidden(target.Role == AppRoles.Admin
                ? "Administrator accounts are managed by the platform Super Admin."
                : $"Your role ({me.TenantRole}) cannot manage {target.Role ?? "this"} accounts."));
        return (target, null);
    }

    private static void Audit(MasterCrmDbContext db, HttpContext http, string action, string userId, int companyId, object details) =>
        PlatformAudit.Add(db, action, true, http.User.FindFirstValue(ClaimTypes.NameIdentifier), http.User.Identity?.Name,
            "User", userId, companyId, details, http.Connection.RemoteIpAddress?.ToString());

    private static IResult Invalid(string message) => Results.BadRequest(new { message });
    private static IResult Conflict(string message) => Results.Conflict(new { message });
    private static IResult Forbidden(string message) => Results.Json(new { message }, statusCode: StatusCodes.Status403Forbidden);
    private static bool ValidText(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl);

    internal sealed record CreateMember(string? Email, string? DisplayName, string? Password, string? Role);
    internal sealed record RenameMember(string? DisplayName);
    internal sealed record ChangeRole(string? Role);
    internal sealed record TeamReason(string? Reason);
}
