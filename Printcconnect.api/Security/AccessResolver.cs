using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PrintConnect.infrastructure.Data;

namespace Printcconnect.api.Security;

// Result of resolving who the caller is, checked against the database on every request
// (not just the token), so deactivation, lockout, role changes and company suspension
// take effect immediately even for tokens that have not expired yet.
public sealed record CallerAccess(
    string? UserId,
    string? Email,
    bool UserFound,
    bool LockedOut,
    bool SessionRevoked,
    IReadOnlyList<string> Roles,
    int? CompanyId,
    string? CompanyName,
    bool MembershipActive,
    bool CompanyActive,
    bool CompanyDatabaseActive,
    string? DisplayName)
{
    public bool IsSuperAdmin => UserFound && !LockedOut && !SessionRevoked && Roles.Contains(AppRoles.SuperAdmin);

    public string? TenantRole
    {
        get
        {
            var tenantRoles = Roles.Where(r => AppRoles.TenantRoles.Contains(r)).ToList();
            return tenantRoles.Count == 1 ? tenantRoles[0] : null; // 0 or ambiguous => no tenant role
        }
    }

    // Returns null when access to the given company is allowed, otherwise the denial reason.
    public string? DenyTenantReason(int companyId)
    {
        if (!UserFound) return "unknown user";
        if (LockedOut) return "account deactivated or locked";
        if (SessionRevoked) return "session expired. Sign in again";
        if (Roles.Contains(AppRoles.SuperAdmin)) return "platform accounts cannot access tenant data";
        if (CompanyId is null) return "no company membership";
        if (!MembershipActive) return "company membership inactive";
        if (CompanyId != companyId) return "not a member of the requested company";
        if (!CompanyActive) return "company suspended";
        if (!CompanyDatabaseActive) return "company database inactive";
        if (TenantRole is null) return "no single tenant role assigned";
        return null;
    }
}

public sealed class AccessResolver(MasterCrmDbContext db, UserManager<IdentityUser> users,
    IOptions<IdentityOptions> identityOptions)
{
    private CallerAccess? _cached; // scoped service => cached for one HTTP request only

    public async Task<CallerAccess> ResolveAsync(ClaimsPrincipal principal)
    {
        if (_cached is not null) return _cached;

        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = string.IsNullOrEmpty(userId) ? null : await users.FindByIdAsync(userId);
        if (user is null)
            return _cached = new CallerAccess(userId, null, false, false, true, [], null, null, false, false, false, null);

        var lockedOut = await users.IsLockedOutAsync(user);
        var stamp = principal.FindFirstValue(identityOptions.Value.ClaimsIdentity.SecurityStampClaimType);
        var sessionRevoked = string.IsNullOrEmpty(stamp) || !string.Equals(stamp, user.SecurityStamp, StringComparison.Ordinal);
        var roles = (await users.GetRolesAsync(user)).ToList();

        var membership = await db.CompanyUsers.AsNoTracking()
            .Where(x => x.UserId == user.Id)
            .Select(x => new
            {
                x.CompanyId, x.IsActive, x.DisplayName,
                CompanyName = x.Company!.CompanyName,
                CompanyActive = x.Company.IsActive
            })
            .FirstOrDefaultAsync();

        var dbActive = membership is not null &&
            await db.CompanyDatabases.AsNoTracking().AnyAsync(x => x.CompanyId == membership.CompanyId && x.IsActive);

        return _cached = new CallerAccess(
            user.Id, user.Email, true, lockedOut, sessionRevoked, roles,
            membership?.CompanyId, membership?.CompanyName,
            membership?.IsActive ?? false, membership?.CompanyActive ?? false, dbActive,
            membership?.DisplayName);
    }
}
