using System.Globalization;
using System.Net.Mail;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;
using Printcconnect.api.Security;

namespace Printcconnect.api.Crm;

// Phase 9: CRM workflows from the use-case diagram, all under /tenant/{companyId} (TenantAnyRole at group level).
//   Customers           read: any role (Staff: authorized customers only) | create: any role (Staff: auto-assigned) | edit/assign: Manager, Admin
//   Leads / follow-ups  create/assign/edit: Manager, Admin | Staff: view and update their own assignments
//   Promotions          read: any role | manage: Manager, Admin
//   Retention           Admin ("promotion and retention")
//   Business settings   read: any role | change: Admin
//   Staff performance   Admin ("oversee staff performance")
//   Terms acceptance    Admin, on behalf of the company
internal static class CrmEndpoints
{
    private static readonly Regex CodePattern = new("^[A-Z0-9][A-Z0-9_-]{1,29}$");

    internal static void MapCrmWorkflows(this RouteGroupBuilder tenant)
    {
        // Unique-index races become a clean 409 instead of a 500.
        tenant.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
            { return Conflict("Another user just saved the same record. Refresh and try again."); }
        });

        tenant.MapGet("/customers", ListCustomersAsync);
        tenant.MapGet("/customers/{customerId:int}", GetCustomerAsync);
        tenant.MapPost("/customers", CreateCustomerAsync);
        tenant.MapPut("/customers/{customerId:int}", UpdateCustomerAsync).RequireAuthorization(Policies.TenantManagerOrAdmin);
        tenant.MapGet("/customers/{customerId:int}/assignments", ListAssignmentsAsync).RequireAuthorization(Policies.TenantManagerOrAdmin);
        tenant.MapPost("/customers/{customerId:int}/assignments", AssignCustomerAsync).RequireAuthorization(Policies.TenantManagerOrAdmin);
        tenant.MapDelete("/customers/{customerId:int}/assignments/{userId}", RevokeAssignmentAsync).RequireAuthorization(Policies.TenantManagerOrAdmin);

        tenant.MapGet("/leads", ListLeadsAsync);
        tenant.MapPost("/leads", CreateLeadAsync).RequireAuthorization(Policies.TenantManagerOrAdmin);
        tenant.MapPut("/leads/{leadId:int}", UpdateLeadAsync).RequireAuthorization(Policies.TenantManagerOrAdmin);
        tenant.MapPost("/leads/{leadId:int}/progress", ProgressLeadAsync);

        tenant.MapGet("/follow-ups", ListFollowUpsAsync);
        tenant.MapPost("/follow-ups", CreateFollowUpAsync);
        tenant.MapPut("/follow-ups/{followUpId:int}", UpdateFollowUpAsync).RequireAuthorization(Policies.TenantManagerOrAdmin);
        tenant.MapPost("/follow-ups/{followUpId:int}/progress", ProgressFollowUpAsync);

        tenant.MapGet("/promotions", ListPromotionsAsync);
        tenant.MapPost("/promotions", CreatePromotionAsync).RequireAuthorization(Policies.TenantManagerOrAdmin);
        tenant.MapPut("/promotions/{promotionId:int}", UpdatePromotionAsync).RequireAuthorization(Policies.TenantManagerOrAdmin);
        tenant.MapPost("/promotions/{promotionId:int}/status", SetPromotionStatusAsync).RequireAuthorization(Policies.TenantManagerOrAdmin);

        tenant.MapGet("/retention/candidates", RetentionCandidatesAsync).RequireAuthorization(Policies.TenantAdmin);
        tenant.MapPost("/retention/campaigns", CreateRetentionCampaignAsync).RequireAuthorization(Policies.TenantAdmin);

        tenant.MapGet("/settings", ListSettingsAsync);
        tenant.MapPut("/settings", SaveSettingsAsync).RequireAuthorization(Policies.TenantAdmin);

        tenant.MapGet("/reports/staff-performance", StaffPerformanceAsync).RequireAuthorization(Policies.TenantAdmin);

        tenant.MapGet("/terms/current", CurrentTermsAsync).RequireAuthorization(Policies.TenantAdmin);
        tenant.MapPost("/terms/{termsVersionId:int}/accept", AcceptTermsAsync).RequireAuthorization(Policies.TenantAdmin);
    }

    // ======================= Customers =======================

    private static async Task<IResult> ListCustomersAsync(int companyId, ITenantCrmDbContextFactory factory, AccessResolver resolver,
        ClaimsPrincipal user, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var me = await resolver.ResolveAsync(user);
        var ids = await CustomerScope.AuthorizedIdsAsync(db, me, ct);
        var q = db.Customers.AsNoTracking();
        if (ids is not null) q = q.Where(c => ids.Contains(c.CustomerId));
        var rows = await q.OrderBy(c => c.CustomerId)
            .Select(c => new { c.CustomerId, c.CustomerName, c.EmailAddress, c.PhoneNumber, c.Address, c.CreatedAt }).ToListAsync(ct);
        var visible = rows.Select(r => r.CustomerId).ToHashSet();
        var assigned = (await db.CustomerAssignments.AsNoTracking().Where(a => a.IsActive)
                .Select(a => new { a.CustomerId, a.UserName }).ToListAsync(ct))
            .Where(a => visible.Contains(a.CustomerId))
            .GroupBy(a => a.CustomerId).ToDictionary(g => g.Key, g => string.Join(", ", g.Select(a => a.UserName).Order()));
        return Results.Ok(rows.Select(c => new
        {
            c.CustomerId, c.CustomerName, c.EmailAddress, c.PhoneNumber, c.Address, c.CreatedAt,
            AssignedTo = assigned.GetValueOrDefault(c.CustomerId, "")
        }));
    }

    private static async Task<IResult> GetCustomerAsync(int companyId, int customerId, ITenantCrmDbContextFactory factory,
        AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var me = await resolver.ResolveAsync(user);
        var customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.CustomerId == customerId, ct);
        if (customer is null) return NotFound("Customer not found.");
        if (!await CustomerScope.CanSeeCustomerAsync(db, me, customerId, ct)) return CustomerScope.NotAssigned();
        return Results.Ok(customer);
    }

    private static async Task<IResult> CreateCustomerAsync(int companyId, CustomerInput input, ITenantCrmDbContextFactory factory,
        AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        var (customer, error) = NormalizeCustomer(input);
        if (error is not null) return Bad(error);
        await using var db = await factory.CreateAsync(companyId);
        var me = await resolver.ResolveAsync(user);
        db.Customers.Add(customer!);
        // A Staff member registering a walk-in customer during a sale keeps access to that record.
        if (me.TenantRole == AppRoles.Staff)
            db.CustomerAssignments.Add(new CustomerAssignment
            {
                Customer = customer, UserId = me.UserId!, UserName = Name(me), Source = CustomerAssignmentSources.CreatedByStaff,
                AssignedByUserId = me.UserId, AssignedByName = Name(me), AssignedAt = DateTime.UtcNow
            });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { Message = "Customer added successfully!", customer!.CustomerId });
    }

    private static async Task<IResult> UpdateCustomerAsync(int companyId, int customerId, CustomerInput input,
        ITenantCrmDbContextFactory factory, CancellationToken ct)
    {
        var (normalized, error) = NormalizeCustomer(input);
        if (error is not null) return Bad(error);
        await using var db = await factory.CreateAsync(companyId);
        var customer = await db.Customers.FirstOrDefaultAsync(c => c.CustomerId == customerId, ct);
        if (customer is null) return NotFound("Customer not found.");
        customer.CustomerName = normalized!.CustomerName;
        customer.EmailAddress = normalized.EmailAddress;
        customer.PhoneNumber = normalized.PhoneNumber;
        customer.Address = normalized.Address;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { Message = "Customer updated.", customer.CustomerId });
    }

    private static (Customer? Customer, string? Error) NormalizeCustomer(CustomerInput input)
    {
        var name = input.CustomerName?.Trim() ?? "";
        var email = input.EmailAddress?.Trim() ?? "";
        var phone = input.PhoneNumber?.Trim() ?? "";
        var address = input.Address?.Trim() ?? "";
        if (name.Length is 0 or > 150) return (null, "Customer name is required (max 150 characters).");
        if (email.Length > 0 && (email.Length > 150 || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email))
            return (null, "Enter a valid email address (max 150 characters) or leave it blank.");
        if (phone.Length > 50) return (null, "Phone number may be at most 50 characters.");
        if (address.Length > 300) return (null, "Address may be at most 300 characters.");
        if (new[] { name, email, phone, address }.Any(v => v.Any(char.IsControl))) return (null, "Customer details contain invalid characters.");
        return (new Customer { CustomerName = name, EmailAddress = email, PhoneNumber = phone, Address = address, CreatedAt = DateTime.UtcNow }, null);
    }

    private static async Task<IResult> ListAssignmentsAsync(int companyId, int customerId, ITenantCrmDbContextFactory factory, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        if (!await db.Customers.AnyAsync(c => c.CustomerId == customerId, ct)) return NotFound("Customer not found.");
        return Results.Ok(await db.CustomerAssignments.AsNoTracking().Where(a => a.CustomerId == customerId && a.IsActive)
            .OrderBy(a => a.UserName)
            .Select(a => new { a.UserId, a.UserName, a.Source, a.AssignedAt, a.AssignedByName }).ToListAsync(ct));
    }

    private static async Task<IResult> AssignCustomerAsync(int companyId, int customerId, AssignInput input, ITenantCrmDbContextFactory factory,
        MasterCrmDbContext master, AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        var member = await TeamDirectory.FindAssignableAsync(master, companyId, input.UserId, ct);
        if (member is null) return Bad("Choose an active member of this company.");
        await using var db = await factory.CreateAsync(companyId);
        if (!await db.Customers.AnyAsync(c => c.CustomerId == customerId, ct)) return NotFound("Customer not found.");
        if (await db.CustomerAssignments.AnyAsync(a => a.CustomerId == customerId && a.UserId == member.UserId && a.IsActive, ct))
            return Results.Ok(new { message = $"{member.DisplayName} already has access to this customer." });
        var me = await resolver.ResolveAsync(user);
        db.CustomerAssignments.Add(new CustomerAssignment
        {
            CustomerId = customerId, UserId = member.UserId, UserName = member.DisplayName, Source = CustomerAssignmentSources.Manual,
            AssignedByUserId = me.UserId, AssignedByName = Name(me), AssignedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { message = $"Customer assigned to {member.DisplayName}." });
    }

    private static async Task<IResult> RevokeAssignmentAsync(int companyId, int customerId, string userId, ITenantCrmDbContextFactory factory,
        AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var row = await db.CustomerAssignments.FirstOrDefaultAsync(a => a.CustomerId == customerId && a.UserId == userId && a.IsActive, ct);
        if (row is null) return NotFound("That staff member is not assigned to this customer.");
        var me = await resolver.ResolveAsync(user);
        row.IsActive = false; row.RevokedAt = DateTime.UtcNow; row.RevokedByName = Name(me);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { message = $"Access removed for {row.UserName}." });
    }

    // ======================= Leads =======================

    private static async Task<IResult> ListLeadsAsync(int companyId, string? stage, bool? mine, ITenantCrmDbContextFactory factory,
        AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var me = await resolver.ResolveAsync(user);
        var q = db.Leads.AsNoTracking();
        if (me.TenantRole == AppRoles.Staff || mine == true) q = q.Where(l => l.AssignedToUserId == me.UserId);
        if (!string.IsNullOrWhiteSpace(stage)) q = q.Where(l => l.Stage == stage);
        return Results.Ok(await q.OrderByDescending(l => l.LeadId).Select(l => new
        {
            l.LeadId, l.ContactName, l.EmailAddress, l.PhoneNumber, l.Source, l.Interest, l.Stage, l.EstimatedValue, l.Notes,
            l.CustomerId, CustomerName = l.Customer == null ? null : l.Customer.CustomerName,
            l.AssignedToUserId, l.AssignedToName, l.CreatedAt, l.CreatedByName, l.UpdatedAt, l.UpdatedByName, l.ClosedAt,
            OpenFollowUps = db.FollowUps.Count(f => f.LeadId == l.LeadId && f.Status == FollowUpStatuses.Open)
        }).ToListAsync(ct));
    }

    private static async Task<IResult> CreateLeadAsync(int companyId, LeadInput input, ITenantCrmDbContextFactory factory,
        MasterCrmDbContext master, AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var me = await resolver.ResolveAsync(user);
        var lead = new Lead { CreatedAt = DateTime.UtcNow, CreatedByUserId = me.UserId, CreatedByName = Name(me) };
        var error = await ApplyLeadAsync(lead, input, db, master, companyId, ct);
        if (error is not null) return error;
        db.Leads.Add(lead);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { message = "Lead created.", lead.LeadId });
    }

    private static async Task<IResult> UpdateLeadAsync(int companyId, int leadId, LeadInput input, ITenantCrmDbContextFactory factory,
        MasterCrmDbContext master, AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var lead = await db.Leads.FirstOrDefaultAsync(l => l.LeadId == leadId, ct);
        if (lead is null) return NotFound("Lead not found.");
        var me = await resolver.ResolveAsync(user);
        var error = await ApplyLeadAsync(lead, input, db, master, companyId, ct);
        if (error is not null) return error;
        Touch(lead, me);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { message = "Lead updated.", lead.LeadId });
    }

    private static async Task<IResult?> ApplyLeadAsync(Lead lead, LeadInput input, TenantCrmDbContext db, MasterCrmDbContext master,
        int companyId, CancellationToken ct)
    {
        Customer? customer = null;
        if (input.CustomerId is int cid && (customer = await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.CustomerId == cid, ct)) is null)
            return Bad("The linked customer does not exist.");
        var contact = Clean(input.ContactName) ?? customer?.CustomerName ?? "";
        var interest = Clean(input.Interest) ?? "";
        var stage = Clean(input.Stage) ?? LeadStages.New;
        if (contact.Length is 0 or > 150) return Bad("Contact name is required (max 150 characters), or link a customer.");
        if (interest.Length is 0 or > 300) return Bad("Describe the customer's interest (max 300 characters).");
        if (!LeadStages.All.Contains(stage)) return Bad($"Stage must be one of: {string.Join(", ", LeadStages.All)}.");
        if (input.EstimatedValue is < 0) return Bad("Estimated value cannot be negative.");
        var email = Clean(input.EmailAddress) ?? customer?.EmailAddress;
        if (!string.IsNullOrEmpty(email) && (email.Length > 150 || !MailAddress.TryCreate(email, out _))) return Bad("Enter a valid email address.");
        var phone = Clean(input.PhoneNumber) ?? customer?.PhoneNumber;
        if (phone is { Length: > 50 }) return Bad("Phone number may be at most 50 characters.");
        var source = Clean(input.Source) ?? "Walk-in";
        if (source.Length > 50) return Bad("Source may be at most 50 characters.");
        if (Clean(input.Notes) is { Length: > 1000 }) return Bad("Notes may be at most 1000 characters.");

        TeamDirectory.Member? assignee = null;
        if (!string.IsNullOrWhiteSpace(input.AssignedToUserId) &&
            (assignee = await TeamDirectory.FindAssignableAsync(master, companyId, input.AssignedToUserId, ct)) is null)
            return Bad("Assign the lead to an active member of this company.");

        lead.CustomerId = customer?.CustomerId;
        lead.ContactName = contact; lead.EmailAddress = NullIfEmpty(email); lead.PhoneNumber = NullIfEmpty(phone);
        lead.Source = source; lead.Interest = interest; lead.EstimatedValue = input.EstimatedValue; lead.Notes = Clean(input.Notes);
        lead.AssignedToUserId = assignee?.UserId; lead.AssignedToName = assignee?.DisplayName;
        SetStage(lead, stage);
        return null;
    }

    private static async Task<IResult> ProgressLeadAsync(int companyId, int leadId, LeadProgressInput input, ITenantCrmDbContextFactory factory,
        AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var me = await resolver.ResolveAsync(user);
        var lead = await db.Leads.FirstOrDefaultAsync(l => l.LeadId == leadId, ct);
        if (lead is null) return NotFound("Lead not found.");
        if (me.TenantRole == AppRoles.Staff && lead.AssignedToUserId != me.UserId)
            return Forbidden("You can only update leads assigned to you.");
        var stage = Clean(input.Stage) ?? lead.Stage;
        if (!LeadStages.All.Contains(stage)) return Bad($"Stage must be one of: {string.Join(", ", LeadStages.All)}.");
        if (input.EstimatedValue is < 0) return Bad("Estimated value cannot be negative.");
        if (Clean(input.Notes) is { Length: > 1000 }) return Bad("Notes may be at most 1000 characters.");
        if (input.Notes is not null) lead.Notes = Clean(input.Notes);
        if (input.EstimatedValue is not null) lead.EstimatedValue = input.EstimatedValue;
        SetStage(lead, stage);
        Touch(lead, me);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { message = $"Lead moved to {lead.Stage}.", lead.LeadId, lead.Stage });
    }

    private static void SetStage(Lead lead, string stage)
    {
        if (LeadStages.IsClosed(stage) && (!LeadStages.IsClosed(lead.Stage) || lead.ClosedAt is null)) lead.ClosedAt = DateTime.UtcNow;
        if (!LeadStages.IsClosed(stage)) lead.ClosedAt = null;
        lead.Stage = stage;
    }

    private static void Touch(Lead lead, CallerAccess me)
    {
        lead.UpdatedAt = DateTime.UtcNow; lead.UpdatedByUserId = me.UserId; lead.UpdatedByName = Name(me);
    }

    // ======================= Follow-ups =======================

    private static async Task<IResult> ListFollowUpsAsync(int companyId, string? status, string? type, bool? mine, ITenantCrmDbContextFactory factory,
        AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var me = await resolver.ResolveAsync(user);
        var q = db.FollowUps.AsNoTracking();
        if (me.TenantRole == AppRoles.Staff || mine == true) q = q.Where(f => f.AssignedToUserId == me.UserId);
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(f => f.Status == status);
        if (!string.IsNullOrWhiteSpace(type)) q = q.Where(f => f.FollowUpType == type);
        var now = DateTime.UtcNow;
        return Results.Ok(await q.OrderBy(f => f.Status == FollowUpStatuses.Open ? 0 : 1).ThenBy(f => f.DueAt).Select(f => new
        {
            f.FollowUpId, f.FollowUpType, f.Subject, f.Notes, f.DueAt, f.Status, f.Outcome,
            f.LeadId, LeadContact = f.Lead == null ? null : f.Lead.ContactName,
            f.CustomerId, CustomerName = f.Customer == null ? null : f.Customer.CustomerName,
            CustomerPhone = f.Customer == null ? null : f.Customer.PhoneNumber,
            f.PromotionId, PromotionCode = f.Promotion == null ? null : f.Promotion.PromotionCode,
            f.AssignedToUserId, f.AssignedToName, f.CreatedAt, f.CreatedByName, f.CompletedAt, f.CompletedByName,
            Overdue = f.Status == FollowUpStatuses.Open && f.DueAt < now
        }).ToListAsync(ct));
    }

    private static async Task<IResult> CreateFollowUpAsync(int companyId, FollowUpInput input, ITenantCrmDbContextFactory factory,
        MasterCrmDbContext master, AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        var subject = Clean(input.Subject) ?? "";
        if (subject.Length is 0 or > 200) return Bad("Subject is required (max 200 characters).");
        if (Clean(input.Notes) is { Length: > 1000 }) return Bad("Notes may be at most 1000 characters.");
        if (input.DueAt is not DateTime due) return Bad("Choose a due date.");
        await using var db = await factory.CreateAsync(companyId);
        var me = await resolver.ResolveAsync(user);
        var isStaff = me.TenantRole == AppRoles.Staff;

        int? customerId = input.CustomerId;
        if (input.LeadId is int leadId)
        {
            var lead = await db.Leads.AsNoTracking().FirstOrDefaultAsync(l => l.LeadId == leadId, ct);
            if (lead is null) return Bad("The linked lead does not exist.");
            if (isStaff && lead.AssignedToUserId != me.UserId) return Forbidden("You can only schedule follow-ups for leads assigned to you.");
            customerId ??= lead.CustomerId;
        }
        if (customerId is int cid)
        {
            if (!await db.Customers.AnyAsync(c => c.CustomerId == cid, ct)) return Bad("The linked customer does not exist.");
            if (isStaff && input.CustomerId is not null && !await CustomerScope.CanSeeCustomerAsync(db, me, cid, ct)) return CustomerScope.NotAssigned();
        }

        string assigneeId, assigneeName;
        if (string.IsNullOrWhiteSpace(input.AssignedToUserId) || input.AssignedToUserId == me.UserId)
        {
            (assigneeId, assigneeName) = (me.UserId!, Name(me));
        }
        else
        {
            if (isStaff) return Forbidden("Staff can only schedule follow-ups for themselves. Ask a Manager to assign work to others.");
            var member = await TeamDirectory.FindAssignableAsync(master, companyId, input.AssignedToUserId, ct);
            if (member is null) return Bad("Assign the follow-up to an active member of this company.");
            (assigneeId, assigneeName) = (member.UserId, member.DisplayName);
        }

        var followUp = new FollowUp
        {
            LeadId = input.LeadId, CustomerId = customerId, Subject = subject, Notes = Clean(input.Notes), DueAt = Utc(due),
            AssignedToUserId = assigneeId, AssignedToName = assigneeName, FollowUpType = FollowUpTypes.General,
            CreatedAt = DateTime.UtcNow, CreatedByUserId = me.UserId, CreatedByName = Name(me)
        };
        db.FollowUps.Add(followUp);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { message = $"Follow-up scheduled for {assigneeName}.", followUp.FollowUpId });
    }

    private static async Task<IResult> UpdateFollowUpAsync(int companyId, int followUpId, FollowUpInput input, ITenantCrmDbContextFactory factory,
        MasterCrmDbContext master, CancellationToken ct)
    {
        var subject = Clean(input.Subject) ?? "";
        if (subject.Length is 0 or > 200) return Bad("Subject is required (max 200 characters).");
        if (Clean(input.Notes) is { Length: > 1000 }) return Bad("Notes may be at most 1000 characters.");
        if (input.DueAt is not DateTime due) return Bad("Choose a due date.");
        await using var db = await factory.CreateAsync(companyId);
        var followUp = await db.FollowUps.FirstOrDefaultAsync(f => f.FollowUpId == followUpId, ct);
        if (followUp is null) return NotFound("Follow-up not found.");
        if (!string.IsNullOrWhiteSpace(input.AssignedToUserId) && input.AssignedToUserId != followUp.AssignedToUserId)
        {
            var member = await TeamDirectory.FindAssignableAsync(master, companyId, input.AssignedToUserId, ct);
            if (member is null) return Bad("Assign the follow-up to an active member of this company.");
            (followUp.AssignedToUserId, followUp.AssignedToName) = (member.UserId, member.DisplayName);
        }
        followUp.Subject = subject; followUp.Notes = Clean(input.Notes); followUp.DueAt = Utc(due);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { message = "Follow-up updated.", followUp.FollowUpId });
    }

    private static async Task<IResult> ProgressFollowUpAsync(int companyId, int followUpId, FollowUpProgressInput input,
        ITenantCrmDbContextFactory factory, AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var me = await resolver.ResolveAsync(user);
        var followUp = await db.FollowUps.FirstOrDefaultAsync(f => f.FollowUpId == followUpId, ct);
        if (followUp is null) return NotFound("Follow-up not found.");
        var isStaff = me.TenantRole == AppRoles.Staff;
        if (isStaff && followUp.AssignedToUserId != me.UserId) return Forbidden("You can only update follow-ups assigned to you.");
        var status = Clean(input.Status) ?? followUp.Status;
        if (!FollowUpStatuses.All.Contains(status)) return Bad($"Status must be one of: {string.Join(", ", FollowUpStatuses.All)}.");
        if (isStaff && status == FollowUpStatuses.Cancelled) return Forbidden("Only a Manager or Admin can cancel a follow-up.");
        if (Clean(input.Outcome) is { Length: > 500 }) return Bad("Outcome may be at most 500 characters.");
        if (Clean(input.Notes) is { Length: > 1000 }) return Bad("Notes may be at most 1000 characters.");
        if (status == FollowUpStatuses.Completed && Clean(input.Outcome) is null && followUp.Outcome is null)
            return Bad("Record the outcome before completing the follow-up.");

        if (input.Outcome is not null) followUp.Outcome = Clean(input.Outcome);
        if (input.Notes is not null) followUp.Notes = Clean(input.Notes);
        if (input.DueAt is DateTime due) followUp.DueAt = Utc(due);
        if (status == FollowUpStatuses.Completed && followUp.Status != FollowUpStatuses.Completed)
            (followUp.CompletedAt, followUp.CompletedByUserId, followUp.CompletedByName) = (DateTime.UtcNow, me.UserId, Name(me));
        if (status == FollowUpStatuses.Open)
            (followUp.CompletedAt, followUp.CompletedByUserId, followUp.CompletedByName) = (null, null, null);
        followUp.Status = status;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { message = $"Follow-up {status.ToLowerInvariant()}.", followUp.FollowUpId, followUp.Status });
    }

    // ======================= Promotions =======================

    private static async Task<IResult> ListPromotionsAsync(int companyId, string? status, ITenantCrmDbContextFactory factory, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var q = db.Promotions.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.Status == status);
        return Results.Ok(await q.OrderByDescending(p => p.StartDate).ThenBy(p => p.PromotionCode).Select(p => new
        {
            p.PromotionId, p.PromotionCode, p.Name, p.PromotionType, p.Description, p.DiscountPercent, p.DiscountAmount,
            p.StartDate, p.EndDate, p.Status, p.CreatedByName, p.UpdatedAt, p.UpdatedByName,
            OutreachTotal = db.FollowUps.Count(f => f.PromotionId == p.PromotionId),
            OutreachCompleted = db.FollowUps.Count(f => f.PromotionId == p.PromotionId && f.Status == FollowUpStatuses.Completed)
        }).ToListAsync(ct));
    }

    private static async Task<IResult> CreatePromotionAsync(int companyId, PromotionInput input, ITenantCrmDbContextFactory factory,
        AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var me = await resolver.ResolveAsync(user);
        var promotion = new Promotion { CreatedAt = DateTime.UtcNow, CreatedByUserId = me.UserId, CreatedByName = Name(me) };
        if (ApplyPromotion(promotion, input) is { } error) return Bad(error);
        if (await db.Promotions.AnyAsync(p => p.PromotionCode == promotion.PromotionCode, ct))
            return Conflict($"Promotion code {promotion.PromotionCode} already exists.");
        db.Promotions.Add(promotion);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { message = "Promotion saved.", promotion.PromotionId, promotion.PromotionCode });
    }

    private static async Task<IResult> UpdatePromotionAsync(int companyId, int promotionId, PromotionInput input, ITenantCrmDbContextFactory factory,
        AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var promotion = await db.Promotions.FirstOrDefaultAsync(p => p.PromotionId == promotionId, ct);
        if (promotion is null) return NotFound("Promotion not found.");
        if (ApplyPromotion(promotion, input) is { } error) return Bad(error);
        if (await db.Promotions.AnyAsync(p => p.PromotionCode == promotion.PromotionCode && p.PromotionId != promotionId, ct))
            return Conflict($"Promotion code {promotion.PromotionCode} already exists.");
        var me = await resolver.ResolveAsync(user);
        promotion.UpdatedAt = DateTime.UtcNow; promotion.UpdatedByName = Name(me);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { message = "Promotion updated.", promotion.PromotionId });
    }

    private static async Task<IResult> SetPromotionStatusAsync(int companyId, int promotionId, StatusInput input, ITenantCrmDbContextFactory factory,
        AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var promotion = await db.Promotions.FirstOrDefaultAsync(p => p.PromotionId == promotionId, ct);
        if (promotion is null) return NotFound("Promotion not found.");
        var status = Clean(input.Status) ?? "";
        if (!PromotionStatuses.All.Contains(status)) return Bad($"Status must be one of: {string.Join(", ", PromotionStatuses.All)}.");
        if (status == PromotionStatuses.Active && promotion.EndDate.Date < DateTime.UtcNow.Date)
            return Bad("This promotion has already ended. Extend the end date before activating it.");
        var me = await resolver.ResolveAsync(user);
        promotion.Status = status; promotion.UpdatedAt = DateTime.UtcNow; promotion.UpdatedByName = Name(me);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { message = $"Promotion is now {status}.", promotion.PromotionId, promotion.Status });
    }

    private static string? ApplyPromotion(Promotion p, PromotionInput input)
    {
        var code = Clean(input.PromotionCode)?.ToUpperInvariant() ?? "";
        var name = Clean(input.Name) ?? "";
        var type = Clean(input.PromotionType) ?? "";
        var description = Clean(input.Description);
        var status = Clean(input.Status) ?? p.Status;
        if (!CodePattern.IsMatch(code)) return "Promotion code must be 2-30 characters: letters, digits, '-' or '_' (e.g. BUNDLE-DEC).";
        if (name.Length is 0 or > 150) return "Promotion name is required (max 150 characters).";
        if (!PromotionTypes.All.Contains(type)) return $"Promotion type must be one of: {string.Join(", ", PromotionTypes.All)}.";
        if (description is { Length: > 1000 }) return "Description may be at most 1000 characters.";
        if (input.StartDate is not DateTime start || input.EndDate is not DateTime end) return "Choose start and end dates.";
        if (end.Date < start.Date) return "The end date must be on or after the start date.";
        if (input.DiscountPercent is not null && input.DiscountAmount is not null) return "Use either a discount percent or a fixed amount, not both.";
        if (input.DiscountPercent is <= 0 or > 100) return "Discount percent must be greater than 0 and at most 100.";
        if (input.DiscountAmount is < 0) return "Discount amount cannot be negative.";
        switch (type)
        {
            case PromotionTypes.PcBundle when description is null:
                return "Describe the PC bundle contents.";
            case PromotionTypes.StudentDiscount or PromotionTypes.SeasonalSale when input.DiscountPercent is null && input.DiscountAmount is null:
                return "Enter the discount percent or amount for this promotion.";
            case PromotionTypes.FreeCheckupRepeatClient when input.DiscountPercent is not null || input.DiscountAmount is not null:
                return "A free PC check-up for repeat clients has no discount value.";
        }
        if (!PromotionStatuses.All.Contains(status)) return $"Status must be one of: {string.Join(", ", PromotionStatuses.All)}.";
        if (status == PromotionStatuses.Active && end.Date < DateTime.UtcNow.Date) return "An active promotion cannot end in the past.";
        p.PromotionCode = code; p.Name = name; p.PromotionType = type; p.Description = description;
        p.DiscountPercent = input.DiscountPercent; p.DiscountAmount = input.DiscountAmount;
        p.StartDate = start.Date; p.EndDate = end.Date; p.Status = status;
        return null;
    }

    // ======================= Retention (Admin) =======================

    private const string RepeatSegment = "Repeat";
    private const string LapsedSegment = "Lapsed";

    private static async Task<IResult> RetentionCandidatesAsync(int companyId, string? segment, ITenantCrmDbContextFactory factory, CancellationToken ct)
    {
        segment = string.IsNullOrWhiteSpace(segment) ? RepeatSegment : segment.Trim();
        if (segment is not (RepeatSegment or LapsedSegment)) return Bad("Segment must be Repeat or Lapsed.");
        await using var db = await factory.CreateAsync(companyId);
        var minOrders = await BusinessSettingsCatalog.GetIntAsync(db, BusinessSettingsCatalog.RepeatCustomerMinOrders, ct);
        var lapsedDays = await BusinessSettingsCatalog.GetIntAsync(db, BusinessSettingsCatalog.LapsedCustomerDays, ct);
        var cutoff = DateTime.UtcNow.AddDays(-lapsedDays);
        var stats = await db.Orders.AsNoTracking()
            .Where(o => o.Status != "Cancelled" && o.Status != "DeliveryRejected")
            .GroupBy(o => o.CustomerId)
            .Select(g => new { CustomerId = g.Key, Orders = g.Count(), LastOrderDate = g.Max(o => o.OrderDate), Total = g.Sum(o => o.TotalAmount) })
            .ToListAsync(ct);
        var selected = stats.Where(s => segment == RepeatSegment ? s.Orders >= minOrders : s.LastOrderDate < cutoff).ToList();
        var ids = selected.Select(s => s.CustomerId).ToArray();
        var customers = await db.Customers.AsNoTracking().Where(c => ids.Contains(c.CustomerId))
            .Select(c => new { c.CustomerId, c.CustomerName, c.EmailAddress, c.PhoneNumber }).ToDictionaryAsync(c => c.CustomerId, ct);
        var openOutreach = (await db.FollowUps.AsNoTracking()
            .Where(f => f.FollowUpType == FollowUpTypes.Retention && f.Status == FollowUpStatuses.Open && f.CustomerId != null)
            .Select(f => f.CustomerId!.Value).ToListAsync(ct)).ToHashSet();
        return Results.Ok(new
        {
            segment, minOrders, lapsedDays,
            customers = selected.Where(s => customers.ContainsKey(s.CustomerId))
                .OrderByDescending(s => s.Total)
                .Select(s => new
                {
                    s.CustomerId, customers[s.CustomerId].CustomerName, customers[s.CustomerId].EmailAddress, customers[s.CustomerId].PhoneNumber,
                    s.Orders, s.LastOrderDate, TotalSpent = s.Total, OpenRetentionFollowUp = openOutreach.Contains(s.CustomerId)
                })
        });
    }

    private static async Task<IResult> CreateRetentionCampaignAsync(int companyId, RetentionCampaignInput input, ITenantCrmDbContextFactory factory,
        MasterCrmDbContext master, AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        var customerIds = (input.CustomerIds ?? []).Distinct().ToArray();
        if (customerIds.Length is 0 or > 500) return Bad("Select between 1 and 500 customers.");
        if (input.DueAt is not DateTime due) return Bad("Choose a due date for the outreach.");
        if (Clean(input.Notes) is { Length: > 1000 }) return Bad("Notes may be at most 1000 characters.");
        var member = await TeamDirectory.FindAssignableAsync(master, companyId, input.AssignedToUserId, ct);
        if (member is null) return Bad("Assign the outreach to an active member of this company.");
        await using var db = await factory.CreateAsync(companyId);
        Promotion? promotion = null;
        if (input.PromotionId is int pid)
        {
            promotion = await db.Promotions.AsNoTracking().FirstOrDefaultAsync(p => p.PromotionId == pid, ct);
            if (promotion is null) return Bad("The selected promotion does not exist.");
            if (promotion.Status != PromotionStatuses.Active) return Bad("Activate the promotion before running a retention campaign with it.");
        }
        var subject = Clean(input.Subject) ?? (promotion is null ? "Customer retention check-in" : $"Retention offer: {promotion.Name}");
        if (subject.Length > 200) return Bad("Subject may be at most 200 characters.");
        var known = await db.Customers.AsNoTracking().Where(c => customerIds.Contains(c.CustomerId)).Select(c => c.CustomerId).ToListAsync(ct);
        if (known.Count != customerIds.Length) return Bad("One or more selected customers no longer exist. Refresh the list.");
        var already = (await db.FollowUps.AsNoTracking()
            .Where(f => f.FollowUpType == FollowUpTypes.Retention && f.Status == FollowUpStatuses.Open && f.CustomerId != null &&
                        customerIds.Contains(f.CustomerId.Value) && f.PromotionId == input.PromotionId)
            .Select(f => f.CustomerId!.Value).ToListAsync(ct)).ToHashSet();
        var me = await resolver.ResolveAsync(user);
        var created = new List<FollowUp>();
        foreach (var customerId in customerIds.Where(id => !already.Contains(id)))
            created.Add(new FollowUp
            {
                CustomerId = customerId, PromotionId = input.PromotionId, FollowUpType = FollowUpTypes.Retention, Subject = subject,
                Notes = Clean(input.Notes), DueAt = Utc(due), AssignedToUserId = member.UserId, AssignedToName = member.DisplayName,
                CreatedAt = DateTime.UtcNow, CreatedByUserId = me.UserId, CreatedByName = Name(me)
            });
        db.FollowUps.AddRange(created);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new
        {
            message = $"{created.Count} retention follow-up(s) assigned to {member.DisplayName}; {already.Count} customer(s) already had open outreach.",
            created = created.Count, skipped = already.Count, followUpIds = created.Select(f => f.FollowUpId)
        });
    }

    // ======================= Business settings =======================

    private static async Task<IResult> ListSettingsAsync(int companyId, ITenantCrmDbContextFactory factory, CancellationToken ct)
    {
        await using var db = await factory.CreateAsync(companyId);
        var stored = await db.BusinessSettings.AsNoTracking().ToDictionaryAsync(s => s.SettingKey, ct);
        return Results.Ok(BusinessSettingsCatalog.All.Select(d => new
        {
            d.Key, d.Label, d.Description, d.Default,
            Value = stored.TryGetValue(d.Key, out var s) ? s.SettingValue : d.Default,
            UpdatedAt = stored.TryGetValue(d.Key, out var s2) ? s2.UpdatedAt : (DateTime?)null,
            UpdatedByName = stored.TryGetValue(d.Key, out var s3) ? s3.UpdatedByName : null
        }));
    }

    private static async Task<IResult> SaveSettingsAsync(int companyId, SettingsInput input, ITenantCrmDbContextFactory factory,
        AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct)
    {
        if (input.Values is not { Count: > 0 }) return Bad("No settings were provided.");
        var errors = new List<string>();
        var values = new Dictionary<string, string>();
        foreach (var (key, raw) in input.Values)
        {
            var def = BusinessSettingsCatalog.Find(key);
            if (def is null) { errors.Add($"Unknown setting '{key}'."); continue; }
            var value = raw?.Trim() ?? "";
            if (def.Validate(value) is { } problem) errors.Add($"{def.Label} {problem}.");
            else values[key] = value;
        }
        if (errors.Count > 0) return Bad(string.Join(" ", errors));
        await using var db = await factory.CreateAsync(companyId);
        var me = await resolver.ResolveAsync(user);
        var existing = await db.BusinessSettings.Where(s => values.Keys.Contains(s.SettingKey)).ToDictionaryAsync(s => s.SettingKey, ct);
        foreach (var (key, value) in values)
        {
            if (!existing.TryGetValue(key, out var row)) db.BusinessSettings.Add(row = new BusinessSetting { SettingKey = key });
            row.SettingValue = value; row.UpdatedAt = DateTime.UtcNow; row.UpdatedByUserId = me.UserId; row.UpdatedByName = Name(me);
        }
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { message = $"{values.Count} setting(s) saved." });
    }

    // ======================= Staff performance (Admin) =======================
    // Built only from activity the system records with a user: sales (Sale ledger rows), leads, follow-ups,
    // returns received/inspected and customers registered by Staff. Orders recorded before stock tracking
    // carry no user and are not attributed to anyone.

    private static async Task<IResult> StaffPerformanceAsync(int companyId, DateTime? from, DateTime? to, ITenantCrmDbContextFactory factory,
        MasterCrmDbContext master, CancellationToken ct)
    {
        if (from > to) return Bad("The start date must be before the end date.");
        var start = from ?? DateTime.MinValue;
        var end = to ?? DateTime.MaxValue;
        bool InRange(DateTime? at) => at is DateTime d && d >= start && d <= end;
        var members = await TeamDirectory.ListAsync(master, companyId, ct);
        await using var db = await factory.CreateAsync(companyId);

        var sales = await (from m in db.StockMovements.AsNoTracking()
                           where m.MovementType == StockMovementTypes.Sale && m.OrderId != null && m.PerformedByUserId != null
                           join o in db.Orders.AsNoTracking() on m.OrderId equals o.OrderId
                           select new { m.PerformedByUserId, o.OrderId, o.OrderDate, o.TotalAmount, o.Status }).Distinct().ToListAsync(ct);
        var leads = await db.Leads.AsNoTracking().Select(l => new { l.AssignedToUserId, l.Stage, l.ClosedAt }).ToListAsync(ct);
        var followUps = await db.FollowUps.AsNoTracking()
            .Select(f => new { f.AssignedToUserId, f.Status, f.DueAt, f.CompletedByUserId, f.CompletedAt }).ToListAsync(ct);
        var received = await db.SalesReturns.AsNoTracking().Where(r => r.ReceivedByUserId != null)
            .Select(r => new { UserId = r.ReceivedByUserId, At = r.ReceivedAt }).ToListAsync(ct);
        var inspected = await db.ReturnInspections.AsNoTracking().Where(i => i.InspectedByUserId != null)
            .Select(i => new { UserId = i.InspectedByUserId, At = (DateTime?)i.InspectedAt }).ToListAsync(ct);
        var registered = await db.CustomerAssignments.AsNoTracking().Where(a => a.Source == CustomerAssignmentSources.CreatedByStaff)
            .Select(a => new { a.AssignedByUserId, a.AssignedAt }).ToListAsync(ct);
        var now = DateTime.UtcNow;

        return Results.Ok(members.Select(m =>
        {
            var mySales = sales.Where(s => s.PerformedByUserId == m.UserId && InRange(s.OrderDate)).DistinctBy(s => s.OrderId).ToList();
            var completedSales = mySales.Where(s => s.Status is not ("Cancelled" or "DeliveryRejected")).ToList();
            var myLeads = leads.Where(l => l.AssignedToUserId == m.UserId).ToList();
            var myFollowUps = followUps.Where(f => f.AssignedToUserId == m.UserId).ToList();
            return new
            {
                StaffName = m.DisplayName, m.Role, Status = m.IsActive ? "Active" : "Inactive",
                OrdersRecorded = completedSales.Count,
                SalesValue = completedSales.Sum(s => s.TotalAmount),
                OrdersCancelledOrRejected = mySales.Count - completedSales.Count,
                CustomersRegistered = registered.Count(r => r.AssignedByUserId == m.UserId && InRange(r.AssignedAt)),
                LeadsAssigned = myLeads.Count,
                LeadsOpen = myLeads.Count(l => !LeadStages.IsClosed(l.Stage)),
                LeadsWon = myLeads.Count(l => l.Stage == LeadStages.Won && InRange(l.ClosedAt)),
                LeadsLost = myLeads.Count(l => l.Stage == LeadStages.Lost && InRange(l.ClosedAt)),
                FollowUpsOpen = myFollowUps.Count(f => f.Status == FollowUpStatuses.Open),
                FollowUpsOverdue = myFollowUps.Count(f => f.Status == FollowUpStatuses.Open && f.DueAt < now),
                FollowUpsCompleted = followUps.Count(f => f.Status == FollowUpStatuses.Completed && f.CompletedByUserId == m.UserId && InRange(f.CompletedAt)),
                ReturnsHandled = received.Count(r => r.UserId == m.UserId && InRange(r.At)) + inspected.Count(i => i.UserId == m.UserId && InRange(i.At))
            };
        }).OrderByDescending(r => r.SalesValue).ThenBy(r => r.StaffName));
    }

    // ======================= Terms acceptance (company Admin) =======================

    private static async Task<IResult> CurrentTermsAsync(int companyId, MasterCrmDbContext master, CancellationToken ct)
    {
        var terms = await master.TermsVersions.AsNoTracking().FirstOrDefaultAsync(t => t.Status == TermsStatuses.Published, ct);
        if (terms is null) return Results.Ok(new { published = false });
        var acceptance = await master.CompanyTermsAcceptances.AsNoTracking()
            .FirstOrDefaultAsync(a => a.CompanyId == companyId && a.TermsVersionId == terms.TermsVersionId, ct);
        return Results.Ok(new
        {
            published = true, terms.TermsVersionId, terms.VersionLabel, terms.Title, terms.Content, terms.PublishedAt,
            accepted = acceptance is not null, acceptedAt = acceptance?.AcceptedAt, acceptedByName = acceptance?.AcceptedByName
        });
    }

    private static async Task<IResult> AcceptTermsAsync(int companyId, int termsVersionId, MasterCrmDbContext master, AccessResolver resolver,
        ClaimsPrincipal user, HttpContext http, CancellationToken ct)
    {
        var terms = await master.TermsVersions.AsNoTracking().FirstOrDefaultAsync(t => t.TermsVersionId == termsVersionId, ct);
        if (terms is null) return NotFound("Terms version not found.");
        if (terms.Status != TermsStatuses.Published) return Conflict("Only the currently published terms can be accepted.");
        if (await master.CompanyTermsAcceptances.AnyAsync(a => a.CompanyId == companyId && a.TermsVersionId == termsVersionId, ct))
            return Results.Ok(new { message = "These terms were already accepted for your company." });
        var me = await resolver.ResolveAsync(user);
        master.CompanyTermsAcceptances.Add(new CompanyTermsAcceptance
        {
            CompanyId = companyId, TermsVersionId = termsVersionId, AcceptedByUserId = me.UserId!, AcceptedByName = Name(me), AcceptedAt = DateTime.UtcNow
        });
        PlatformAudit.Add(master, "Terms.Accepted", true, me.UserId, me.Email, "TermsVersion", termsVersionId.ToString(), companyId,
            new { terms.VersionLabel }, http.Connection.RemoteIpAddress?.ToString());
        await master.SaveChangesAsync(ct);
        return Results.Ok(new { message = $"Terms {terms.VersionLabel} accepted for your company." });
    }

    // ======================= helpers =======================

    private static string Name(CallerAccess me) => me.DisplayName ?? me.Email ?? "user";
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
    private static DateTime Utc(DateTime value) => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    private static IResult Bad(string message) => Results.BadRequest(new { message });
    private static IResult NotFound(string message) => Results.NotFound(new { message });
    private static IResult Conflict(string message) => Results.Conflict(new { message });
    private static IResult Forbidden(string message) => Results.Json(new { message }, statusCode: StatusCodes.Status403Forbidden);

    internal sealed record CustomerInput(string? CustomerName, string? EmailAddress, string? PhoneNumber, string? Address);
    internal sealed record AssignInput(string? UserId);
    internal sealed record LeadInput(string? ContactName, string? EmailAddress, string? PhoneNumber, string? Source, string? Interest,
        decimal? EstimatedValue, string? Notes, int? CustomerId, string? AssignedToUserId, string? Stage);
    internal sealed record LeadProgressInput(string? Stage, string? Notes, decimal? EstimatedValue);
    internal sealed record FollowUpInput(string? Subject, string? Notes, DateTime? DueAt, int? LeadId, int? CustomerId, string? AssignedToUserId);
    internal sealed record FollowUpProgressInput(string? Status, string? Outcome, DateTime? DueAt, string? Notes);
    internal sealed record PromotionInput(string? PromotionCode, string? Name, string? PromotionType, string? Description,
        decimal? DiscountPercent, decimal? DiscountAmount, DateTime? StartDate, DateTime? EndDate, string? Status);
    internal sealed record StatusInput(string? Status);
    internal sealed record RetentionCampaignInput(int[]? CustomerIds, string? AssignedToUserId, DateTime? DueAt, string? Subject, int? PromotionId, string? Notes);
    internal sealed record SettingsInput(Dictionary<string, string?>? Values);
}
