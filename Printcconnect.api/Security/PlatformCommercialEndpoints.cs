using System.Data;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;

namespace Printcconnect.api.Security;

// Phase 9 (Super Admin, /platform): "Manage Subscription" and "Terms and Conditions".
// Master DB only. Every change is audited in the same transaction. No tenant data is read or written.
// Subscriptions are recorded and tracked; there is no payment gateway and plan limits are not enforced yet.
internal static class PlatformCommercialEndpoints
{
    private static readonly Regex CodePattern = new("^[A-Z0-9][A-Z0-9_-]{1,29}$");

    internal static void MapPlatformCommercial(this RouteGroupBuilder platform)
    {
        platform.MapGet("/plans", ListPlansAsync);
        platform.MapPost("/plans", CreatePlanAsync);
        platform.MapPut("/plans/{planId:int}", UpdatePlanAsync);
        platform.MapGet("/subscriptions", ListSubscriptionsAsync);
        platform.MapGet("/companies/{companyId:int}/subscriptions", CompanyHistoryAsync);
        platform.MapPut("/companies/{companyId:int}/subscription", SetSubscriptionAsync);

        platform.MapGet("/terms", ListTermsAsync);
        platform.MapPost("/terms", CreateTermsAsync);
        platform.MapPut("/terms/{termsVersionId:int}", UpdateTermsAsync);
        platform.MapPost("/terms/{termsVersionId:int}/publish", PublishTermsAsync);
        platform.MapGet("/terms/{termsVersionId:int}/acceptances", AcceptancesAsync);
    }

    // ---------------- Plans ----------------

    private static async Task<IResult> ListPlansAsync(MasterCrmDbContext db, CancellationToken ct) =>
        Results.Ok(await db.SubscriptionPlans.AsNoTracking().OrderBy(p => p.MonthlyPrice).ThenBy(p => p.PlanCode)
            .Select(p => new
            {
                p.PlanId, p.PlanCode, p.PlanName, p.MonthlyPrice, p.MaxUsers, p.MaxBranches, p.IsActive, p.CreatedAt,
                CurrentSubscribers = db.CompanySubscriptions.Count(s => s.PlanId == p.PlanId &&
                    (s.Status == SubscriptionStatuses.Trial || s.Status == SubscriptionStatuses.Active || s.Status == SubscriptionStatuses.PastDue))
            }).ToListAsync(ct));

    private static async Task<IResult> CreatePlanAsync(PlanInput input, MasterCrmDbContext db, HttpContext http, CancellationToken ct)
    {
        var plan = new SubscriptionPlan { CreatedAt = DateTime.UtcNow };
        if (ApplyPlan(plan, input) is { } error) return Invalid(error);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (await db.SubscriptionPlans.AnyAsync(p => p.PlanCode == plan.PlanCode, ct)) return Conflict($"Plan code {plan.PlanCode} already exists.");
        db.SubscriptionPlans.Add(plan);
        await db.SaveChangesAsync(ct);
        Audit(db, http, "Plan.Created", "SubscriptionPlan", plan.PlanId.ToString(), null, new { plan.PlanCode, plan.MonthlyPrice, plan.MaxUsers, plan.MaxBranches });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { plan.PlanId, message = "Plan created." });
    }

    private static async Task<IResult> UpdatePlanAsync(int planId, PlanInput input, MasterCrmDbContext db, HttpContext http, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var plan = await db.SubscriptionPlans.FirstOrDefaultAsync(p => p.PlanId == planId, ct);
        if (plan is null) return Results.NotFound();
        var before = new { plan.PlanName, plan.MonthlyPrice, plan.MaxUsers, plan.MaxBranches, plan.IsActive };
        var code = plan.PlanCode;
        if (ApplyPlan(plan, input with { PlanCode = code }) is { } error) return Invalid(error);
        Audit(db, http, "Plan.Updated", "SubscriptionPlan", planId.ToString(), null,
            new { plan.PlanCode, before, after = new { plan.PlanName, plan.MonthlyPrice, plan.MaxUsers, plan.MaxBranches, plan.IsActive } });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { message = "Plan updated." });
    }

    private static string? ApplyPlan(SubscriptionPlan plan, PlanInput input)
    {
        var code = input.PlanCode?.Trim().ToUpperInvariant() ?? "";
        var name = input.PlanName?.Trim() ?? "";
        if (!CodePattern.IsMatch(code)) return "Plan code must be 2-30 characters: letters, digits, '-' or '_'.";
        if (name.Length is 0 or > 100 || name.Any(char.IsControl)) return "Plan name is required (max 100 characters).";
        if (input.MonthlyPrice is not decimal price || price < 0 || price > 10_000_000) return "Monthly price must be from 0 to 10,000,000.";
        if (input.MaxUsers is not int users || users is < 1 or > 100_000) return "Max users must be from 1 to 100,000.";
        if (input.MaxBranches is not int branches || branches is < 1 or > 10_000) return "Max branches must be from 1 to 10,000.";
        plan.PlanCode = code; plan.PlanName = name; plan.MonthlyPrice = decimal.Round(price, 2);
        plan.MaxUsers = users; plan.MaxBranches = branches; plan.IsActive = input.IsActive ?? plan.IsActive;
        return null;
    }

    // ---------------- Company subscriptions ----------------

    private static async Task<IResult> ListSubscriptionsAsync(MasterCrmDbContext db, CancellationToken ct)
    {
        var latest = await db.CompanySubscriptions.AsNoTracking()
            .GroupBy(s => s.CompanyId).Select(g => g.Max(s => s.CompanySubscriptionId)).ToListAsync(ct);
        var subs = await db.CompanySubscriptions.AsNoTracking().Where(s => latest.Contains(s.CompanySubscriptionId))
            .Select(s => new { s.CompanyId, s.CompanySubscriptionId, s.PlanId, s.Plan!.PlanCode, s.Plan.PlanName, s.Plan.MonthlyPrice, s.Status, s.StartDate, s.EndDate, s.Notes })
            .ToDictionaryAsync(s => s.CompanyId, ct);
        var companies = await db.Companies.AsNoTracking().OrderBy(c => c.CompanyName).Select(c => new { c.CompanyId, c.CompanyCode, c.CompanyName, c.IsActive }).ToListAsync(ct);
        return Results.Ok(companies.Select(c =>
        {
            var s = subs.GetValueOrDefault(c.CompanyId);
            return new
            {
                c.CompanyId, c.CompanyCode, c.CompanyName, CompanyActive = c.IsActive,
                s?.CompanySubscriptionId, s?.PlanId, s?.PlanCode, s?.PlanName, s?.MonthlyPrice,
                Status = s?.Status ?? "None", s?.StartDate, s?.EndDate, s?.Notes
            };
        }));
    }

    private static async Task<IResult> CompanyHistoryAsync(int companyId, MasterCrmDbContext db, CancellationToken ct)
    {
        if (!await db.Companies.AnyAsync(c => c.CompanyId == companyId, ct)) return Results.NotFound();
        return Results.Ok(await db.CompanySubscriptions.AsNoTracking().Where(s => s.CompanyId == companyId)
            .OrderByDescending(s => s.CompanySubscriptionId)
            .Select(s => new { s.CompanySubscriptionId, s.Plan!.PlanCode, s.Plan.PlanName, s.Status, s.StartDate, s.EndDate, s.Notes, s.CreatedAt, s.SupersededAt })
            .ToListAsync(ct));
    }

    // Records a new subscription state for the company. The previous current subscription (if any) is kept
    // as history with status Superseded, in the same serializable transaction as the new row and its audit entry.
    private static async Task<IResult> SetSubscriptionAsync(int companyId, SubscriptionInput input, MasterCrmDbContext db, HttpContext http, CancellationToken ct)
    {
        var status = SubscriptionStatuses.Settable.FirstOrDefault(s => string.Equals(s, input.Status?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (status is null) return Invalid($"Status must be one of: {string.Join(", ", SubscriptionStatuses.Settable)}.");
        if (input.StartDate is not DateTime start) return Invalid("Choose a start date.");
        if (input.EndDate is DateTime end && end.Date < start.Date) return Invalid("The end date must be on or after the start date.");
        var notes = input.Notes?.Trim();
        if (notes is { Length: > 500 } || notes?.Any(char.IsControl) == true) return Invalid("Notes may be at most 500 characters.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (!await db.Companies.AnyAsync(c => c.CompanyId == companyId, ct)) return Results.NotFound();
        var plan = await db.SubscriptionPlans.AsNoTracking().FirstOrDefaultAsync(p => p.PlanId == input.PlanId, ct);
        if (plan is null) return Invalid("Choose an existing plan.");
        if (!plan.IsActive) return Invalid("This plan is retired. Choose an active plan.");
        var current = await db.CompanySubscriptions.Where(s => s.CompanyId == companyId && SubscriptionStatuses.Current.Contains(s.Status)).ToListAsync(ct);
        foreach (var old in current) { old.Status = SubscriptionStatuses.Superseded; old.SupersededAt = DateTime.UtcNow; }
        await db.SaveChangesAsync(ct); // release the "one current subscription" slot before inserting
        var subscription = new CompanySubscription
        {
            CompanyId = companyId, PlanId = plan.PlanId, Status = status, StartDate = start.Date, EndDate = input.EndDate?.Date,
            Notes = string.IsNullOrEmpty(notes) ? null : notes, CreatedAt = DateTime.UtcNow, CreatedByUserId = http.User.FindFirstValue(ClaimTypes.NameIdentifier)
        };
        db.CompanySubscriptions.Add(subscription);
        await db.SaveChangesAsync(ct);
        Audit(db, http, "Subscription.Changed", "CompanySubscription", subscription.CompanySubscriptionId.ToString(), companyId,
            new { plan.PlanCode, status, startDate = start.Date, endDate = input.EndDate?.Date, superseded = current.Select(c => c.CompanySubscriptionId) });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { subscription.CompanySubscriptionId, message = $"Subscription set to {plan.PlanName} ({status})." });
    }

    // ---------------- Terms and conditions ----------------

    private static async Task<IResult> ListTermsAsync(MasterCrmDbContext db, CancellationToken ct)
    {
        var activeCompanies = await db.Companies.CountAsync(c => c.IsActive, ct);
        return Results.Ok(await db.TermsVersions.AsNoTracking().OrderByDescending(t => t.TermsVersionId).Select(t => new
        {
            t.TermsVersionId, t.VersionLabel, t.Title, t.Content, t.Status, t.CreatedAt, t.PublishedAt, t.RetiredAt,
            AcceptedCompanies = db.CompanyTermsAcceptances.Count(a => a.TermsVersionId == t.TermsVersionId),
            ActiveCompanies = activeCompanies
        }).ToListAsync(ct));
    }

    private static async Task<IResult> CreateTermsAsync(TermsInput input, MasterCrmDbContext db, HttpContext http, CancellationToken ct)
    {
        var terms = new TermsVersion { Status = TermsStatuses.Draft, CreatedAt = DateTime.UtcNow, CreatedByUserId = http.User.FindFirstValue(ClaimTypes.NameIdentifier) };
        if (ApplyTerms(terms, input) is { } error) return Invalid(error);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (await db.TermsVersions.AnyAsync(t => t.VersionLabel == terms.VersionLabel, ct)) return Conflict($"Version {terms.VersionLabel} already exists.");
        db.TermsVersions.Add(terms);
        await db.SaveChangesAsync(ct);
        Audit(db, http, "Terms.DraftCreated", "TermsVersion", terms.TermsVersionId.ToString(), null, new { terms.VersionLabel, terms.Title });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { terms.TermsVersionId, message = "Draft saved." });
    }

    private static async Task<IResult> UpdateTermsAsync(int termsVersionId, TermsInput input, MasterCrmDbContext db, HttpContext http, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var terms = await db.TermsVersions.FirstOrDefaultAsync(t => t.TermsVersionId == termsVersionId, ct);
        if (terms is null) return Results.NotFound();
        if (terms.Status != TermsStatuses.Draft) return Conflict("Published or retired terms cannot be edited. Create a new version instead.");
        if (ApplyTerms(terms, input) is { } error) return Invalid(error);
        if (await db.TermsVersions.AnyAsync(t => t.VersionLabel == terms.VersionLabel && t.TermsVersionId != termsVersionId, ct))
            return Conflict($"Version {terms.VersionLabel} already exists.");
        Audit(db, http, "Terms.DraftUpdated", "TermsVersion", termsVersionId.ToString(), null, new { terms.VersionLabel, terms.Title });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { message = "Draft updated." });
    }

    // Publishing retires the previously published version in the same transaction (at most one Published row).
    private static async Task<IResult> PublishTermsAsync(int termsVersionId, MasterCrmDbContext db, HttpContext http, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var terms = await db.TermsVersions.FirstOrDefaultAsync(t => t.TermsVersionId == termsVersionId, ct);
        if (terms is null) return Results.NotFound();
        if (terms.Status == TermsStatuses.Published) return Results.Ok(new { message = "Already published." });
        if (terms.Status != TermsStatuses.Draft) return Conflict("Retired terms cannot be published again. Create a new version.");
        var previous = await db.TermsVersions.Where(t => t.Status == TermsStatuses.Published).ToListAsync(ct);
        foreach (var old in previous) { old.Status = TermsStatuses.Retired; old.RetiredAt = DateTime.UtcNow; }
        await db.SaveChangesAsync(ct);
        terms.Status = TermsStatuses.Published;
        terms.PublishedAt = DateTime.UtcNow;
        terms.PublishedByUserId = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        Audit(db, http, "Terms.Published", "TermsVersion", termsVersionId.ToString(), null,
            new { terms.VersionLabel, retired = previous.Select(p => p.VersionLabel) });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { message = $"Terms {terms.VersionLabel} published." });
    }

    private static async Task<IResult> AcceptancesAsync(int termsVersionId, MasterCrmDbContext db, CancellationToken ct)
    {
        if (!await db.TermsVersions.AnyAsync(t => t.TermsVersionId == termsVersionId, ct)) return Results.NotFound();
        var accepted = await db.CompanyTermsAcceptances.AsNoTracking().Where(a => a.TermsVersionId == termsVersionId)
            .ToDictionaryAsync(a => a.CompanyId, ct);
        var companies = await db.Companies.AsNoTracking().OrderBy(c => c.CompanyName).Select(c => new { c.CompanyId, c.CompanyCode, c.CompanyName, c.IsActive }).ToListAsync(ct);
        return Results.Ok(companies.Select(c => new
        {
            c.CompanyId, c.CompanyCode, c.CompanyName, CompanyActive = c.IsActive,
            Accepted = accepted.ContainsKey(c.CompanyId),
            AcceptedAt = accepted.TryGetValue(c.CompanyId, out var a) ? a.AcceptedAt : (DateTime?)null,
            AcceptedByName = accepted.TryGetValue(c.CompanyId, out var b) ? b.AcceptedByName : null
        }));
    }

    private static string? ApplyTerms(TermsVersion terms, TermsInput input)
    {
        var label = input.VersionLabel?.Trim() ?? "";
        var title = input.Title?.Trim() ?? "";
        var content = input.Content?.Trim() ?? "";
        if (label.Length is 0 or > 30 || label.Any(char.IsControl)) return "Version label is required (max 30 characters), e.g. 2026.1.";
        if (title.Length is 0 or > 200 || title.Any(char.IsControl)) return "Title is required (max 200 characters).";
        if (content.Length is 0 or > 100_000) return "Terms text is required (max 100,000 characters).";
        terms.VersionLabel = label; terms.Title = title; terms.Content = content;
        return null;
    }

    private static void Audit(MasterCrmDbContext db, HttpContext http, string action, string type, string id, int? companyId, object details) =>
        PlatformAudit.Add(db, action, true, http.User.FindFirstValue(ClaimTypes.NameIdentifier), http.User.Identity?.Name,
            type, id, companyId, details, http.Connection.RemoteIpAddress?.ToString());

    private static IResult Invalid(string message) => Results.BadRequest(new { message });
    private static IResult Conflict(string message) => Results.Conflict(new { message });

    internal sealed record PlanInput(string? PlanCode, string? PlanName, decimal? MonthlyPrice, int? MaxUsers, int? MaxBranches, bool? IsActive);
    internal sealed record SubscriptionInput(int PlanId, string? Status, DateTime? StartDate, DateTime? EndDate, string? Notes);
    internal sealed record TermsInput(string? VersionLabel, string? Title, string? Content);
}
