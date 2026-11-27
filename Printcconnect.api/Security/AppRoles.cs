namespace Printcconnect.api.Security;

// The four roles from the original CRM proposal. Stored as ASP.NET Core Identity roles.
public static class AppRoles
{
    public const string SuperAdmin = "SuperAdmin";
    public const string Admin = "Admin";
    public const string Manager = "Manager";
    public const string Staff = "Staff";

    public static readonly string[] All = [SuperAdmin, Admin, Manager, Staff];
    public static readonly string[] TenantRoles = [Admin, Manager, Staff];

    // Fixed IDs so the migration seed is deterministic and its Down() can remove exactly these rows.
    public static readonly IReadOnlyDictionary<string, string> RoleIds = new Dictionary<string, string>
    {
        [SuperAdmin] = "8a000000-0000-0000-0000-000000000001",
        [Admin]      = "8a000000-0000-0000-0000-000000000002",
        [Manager]    = "8a000000-0000-0000-0000-000000000003",
        [Staff]      = "8a000000-0000-0000-0000-000000000004",
    };
}

// Authorization policy names used on endpoints.
public static class Policies
{
    // Any active member of the company in the route (Admin, Manager or Staff).
    public const string TenantAnyRole = "Tenant.AnyRole";
    // Products/inventory/suppliers maintenance.
    public const string TenantManagerOrAdmin = "Tenant.ManagerOrAdmin";
    // Business dashboard, reports, settings, branches.
    public const string TenantAdmin = "Tenant.Admin";
    // Platform administration. Never grants tenant data.
    public const string PlatformSuperAdmin = "Platform.SuperAdmin";
}
