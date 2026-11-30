using System.Globalization;
using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;
using Printcconnect.api.Security;

namespace Printcconnect.api.Crm;

// "View Authorized Customer Records" (14 Nov 2026 documentation): Staff visibility is restricted to
// assigned accounts/customers. A customer is authorized for a Staff member when it is
//   - explicitly assigned to them (CustomerAssignments, active), or
//   - linked to a lead currently assigned to them, or
//   - linked to a follow-up currently assigned to them.
// Managers and Admins are not restricted. During the transition an Admin can set the business setting
// StaffCustomerAccess = AllCustomers, which restores the previous "Staff sees every customer" behaviour.
public static class CustomerScope
{
    // null = unrestricted. Otherwise the customer IDs the caller may see.
    public static async Task<int[]?> AuthorizedIdsAsync(TenantCrmDbContext db, CallerAccess me, CancellationToken ct = default)
    {
        if (me.TenantRole != AppRoles.Staff) return null;
        if (await BusinessSettingsCatalog.GetAsync(db, BusinessSettingsCatalog.StaffCustomerAccess, ct) == BusinessSettingsCatalog.AllCustomers)
            return null;
        var uid = me.UserId ?? "";
        return (await db.CustomerAssignments.AsNoTracking().Where(a => a.UserId == uid && a.IsActive).Select(a => a.CustomerId)
            .Concat(db.Leads.AsNoTracking().Where(l => l.AssignedToUserId == uid && l.CustomerId != null).Select(l => l.CustomerId!.Value))
            .Concat(db.FollowUps.AsNoTracking().Where(f => f.AssignedToUserId == uid && f.CustomerId != null).Select(f => f.CustomerId!.Value))
            .ToListAsync(ct)).Distinct().ToArray();
    }

    public static async Task<bool> CanSeeCustomerAsync(TenantCrmDbContext db, CallerAccess me, int customerId, CancellationToken ct = default) =>
        await AuthorizedIdsAsync(db, me, ct) is not { } ids || ids.Contains(customerId);

    // Returns a 403 result when a Staff caller may not act on the order's customer; null when allowed
    // (unknown orders fall through so the existing service returns its usual 404).
    public static async Task<IResult?> DenyOrderAsync(TenantCrmDbContext db, CallerAccess me, int orderId, CancellationToken ct = default)
    {
        if (await AuthorizedIdsAsync(db, me, ct) is not { } ids) return null;
        var customerId = await db.Orders.AsNoTracking().Where(o => o.OrderId == orderId).Select(o => (int?)o.CustomerId).FirstOrDefaultAsync(ct);
        return customerId is int c && !ids.Contains(c) ? NotAssigned() : null;
    }

    public static async Task<IResult?> DenyReturnAsync(TenantCrmDbContext db, CallerAccess me, int returnId, CancellationToken ct = default)
    {
        if (await AuthorizedIdsAsync(db, me, ct) is not { } ids) return null;
        var customerId = await db.SalesReturns.AsNoTracking().Where(r => r.SalesReturnId == returnId)
            .Select(r => (int?)r.Order!.CustomerId).FirstOrDefaultAsync(ct);
        return customerId is int c && !ids.Contains(c) ? NotAssigned() : null;
    }

    public static IResult NotAssigned() => Results.Json(new
    {
        error = "CustomerNotAssigned",
        message = "This customer is not assigned to you. Ask a Manager to assign the customer, lead or follow-up."
    }, statusCode: StatusCodes.Status403Forbidden);
}

// Members of ONE company, read from the Master DB (CompanyUsers + Identity roles). Used to validate
// assignees and to name rows in reports. Never returns members of another company.
public static class TeamDirectory
{
    public sealed record Member(string UserId, string DisplayName, string? Email, string? Role, bool IsActive, DateTime CreatedAt, DateTime? DeactivatedAt);

    public static async Task<List<Member>> ListAsync(MasterCrmDbContext db, int companyId, CancellationToken ct = default)
    {
        var rows = await (from m in db.CompanyUsers.AsNoTracking()
                          join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                          where m.CompanyId == companyId
                          select new
                          {
                              m.UserId, m.DisplayName, u.Email, m.IsActive, m.CreatedAt, m.DeactivatedAt,
                              Roles = (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id
                                       where ur.UserId == m.UserId select r.Name).ToList()
                          }).ToListAsync(ct);
        return rows.Select(r =>
        {
            var tenantRoles = r.Roles.Where(x => x is not null && AppRoles.TenantRoles.Contains(x)).ToList();
            var role = r.Roles.Contains(AppRoles.SuperAdmin) || tenantRoles.Count != 1 ? null : tenantRoles[0];
            return new Member(r.UserId, r.DisplayName, r.Email, role, r.IsActive, r.CreatedAt, r.DeactivatedAt);
        }).OrderBy(m => m.DisplayName).ToList();
    }

    // An active member of the company with exactly one tenant role, or null.
    public static async Task<Member?> FindAssignableAsync(MasterCrmDbContext db, int companyId, string? userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userId)) return null;
        var member = (await ListAsync(db, companyId, ct)).FirstOrDefault(m => m.UserId == userId);
        return member is { IsActive: true, Role: not null } ? member : null;
    }
}

// Whitelisted store settings ("Manage Business Settings", "Store Settings and Data Privacy").
public static class BusinessSettingsCatalog
{
    public const string StaffCustomerAccess = "StaffCustomerAccess";
    public const string AssignedOnly = "AssignedOnly";
    public const string AllCustomers = "AllCustomers";
    public const string RepeatCustomerMinOrders = "RepeatCustomerMinOrders";
    public const string LapsedCustomerDays = "LapsedCustomerDays";

    public sealed record Definition(string Key, string Label, string Default, string Description, Func<string, string?> Validate);

    private static Func<string, string?> Text(int max, bool required = false) => v =>
        required && string.IsNullOrWhiteSpace(v) ? "is required" : v.Length > max ? $"must be at most {max} characters" :
        v.Any(c => char.IsControl(c) && c is not '\r' and not '\n') ? "contains control characters" : null;

    private static Func<string, string?> Integer(int min, int max) => v =>
        int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max ? null : $"must be a whole number from {min} to {max}";

    public static readonly IReadOnlyList<Definition> All =
    [
        new("StoreDisplayName", "Store display name", "", "Name shown on store documents.", Text(150)),
        new("ContactEmail", "Contact email", "", "Public contact email for customers.",
            v => v.Length == 0 ? null : v.Length <= 150 && MailAddress.TryCreate(v, out var a) && a.Address == v ? null : "must be a valid email address"),
        new("ContactPhone", "Contact phone", "", "Public contact phone number.", Text(50)),
        new("StoreAddress", "Store address", "", "Main store address.", Text(300)),
        new("CurrencyCode", "Currency", "PHP", "ISO currency code used on reports.",
            v => v.Length == 3 && v.All(char.IsAsciiLetterUpper) ? null : "must be a 3-letter uppercase code such as PHP"),
        new("TaxRatePercent", "Tax rate (%)", "12", "Informational tax rate; order totals are not recalculated.",
            v => decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d >= 0 && d <= 100 ? null : "must be a number from 0 to 100"),
        new("PrivacyNotice", "Privacy notice", "", "Data privacy notice staff read to customers.", Text(2000)),
        new("CustomerDataRetentionMonths", "Customer data retention (months)", "60", "Retention period recorded for privacy compliance (not automatically enforced).", Integer(1, 600)),
        new(RepeatCustomerMinOrders, "Repeat customer: minimum orders", "2", "Customers with at least this many completed orders are repeat clients.", Integer(2, 100)),
        new(LapsedCustomerDays, "Lapsed customer after (days)", "90", "Customers with no order for this many days are lapsed.", Integer(7, 3650)),
        new(StaffCustomerAccess, "Staff customer access", AssignedOnly,
            "AssignedOnly: Staff see only assigned customers. AllCustomers: transition mode, Staff see every customer.",
            v => v is AssignedOnly or AllCustomers ? null : $"must be {AssignedOnly} or {AllCustomers}"),
    ];

    public static Definition? Find(string key) => All.FirstOrDefault(d => d.Key == key);

    public static async Task<string> GetAsync(TenantCrmDbContext db, string key, CancellationToken ct = default) =>
        await db.BusinessSettings.AsNoTracking().Where(s => s.SettingKey == key).Select(s => s.SettingValue).FirstOrDefaultAsync(ct)
        ?? Find(key)?.Default ?? "";

    public static async Task<int> GetIntAsync(TenantCrmDbContext db, string key, CancellationToken ct = default) =>
        int.TryParse(await GetAsync(db, key, ct), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n : int.Parse(Find(key)!.Default, CultureInfo.InvariantCulture);
}
