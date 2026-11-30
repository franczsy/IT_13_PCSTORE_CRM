using System.Net.Mail;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PrintConnect.infrastructure.Data;
using Printcconnect.api.Security;

namespace Printcconnect.api.Crm;

// Phase 10: complaint review.
//   GET /complaints/{id}  any tenant role (review the full complaint)
//   PUT /complaints/{id}  Manager/Admin: correct customer, email, subject and message (validated)
// Status changes keep using PUT /complaints/{id}/status (any tenant role). Super Admin and other
// companies are refused by the /tenant group policy before these handlers run.
internal static class ComplaintEndpoints
{
    internal static void MapComplaintReview(this RouteGroupBuilder tenant)
    {
        tenant.MapGet("/complaints/{id:int}", async (int companyId, int id, ITenantCrmDbContextFactory factory, CancellationToken ct) =>
        {
            await using var db = await factory.CreateAsync(companyId);
            var complaint = await db.Complaints.AsNoTracking().FirstOrDefaultAsync(c => c.ComplaintId == id, ct);
            return complaint is null ? NotFound() : Results.Ok(complaint);
        });

        tenant.MapPut("/complaints/{id:int}", async (int companyId, int id, ComplaintEdit input, ITenantCrmDbContextFactory factory,
            AccessResolver resolver, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var customer = input.CustomerName?.Trim() ?? "";
            var email = input.EmailAddress?.Trim() ?? "";
            var subject = input.Subject?.Trim() ?? "";
            var message = input.Message?.Trim() ?? "";
            if (customer.Length is 0 or > 100) return Bad("Customer name is required (max 100 characters).");
            if (subject.Length is 0 or > 200) return Bad("Subject is required (max 200 characters).");
            if (message.Length > 4000) return Bad("The message may be at most 4,000 characters.");
            if (email.Length > 0 && (email.Length > 150 || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email))
                return Bad("Enter a valid email address (max 150 characters) or leave it blank.");
            if (new[] { customer, subject, email }.Any(v => v.Any(char.IsControl))) return Bad("The complaint details contain invalid characters.");

            await using var db = await factory.CreateAsync(companyId);
            var complaint = await db.Complaints.FirstOrDefaultAsync(c => c.ComplaintId == id, ct);
            if (complaint is null) return NotFound();
            // Optimistic check: refuse to overwrite changes saved by someone else after the reviewer opened it.
            // Stored times are UTC without a kind; only an explicitly local value needs converting.
            if (input.ExpectedUpdatedAt is DateTime expected && complaint.UpdatedAt is DateTime actual &&
                Math.Abs((actual - (expected.Kind == DateTimeKind.Local ? expected.ToUniversalTime() : expected)).TotalMilliseconds) > 1)
                return Results.Conflict(new { message = $"{complaint.UpdatedByName ?? "Someone"} changed this complaint while you were reviewing it. Close and reopen it to see the latest version." });

            var me = await resolver.ResolveAsync(user);
            complaint.CustomerName = customer;
            complaint.EmailAddress = email;
            complaint.Subject = subject;
            complaint.Message = message;
            complaint.UpdatedAt = DateTime.UtcNow;
            complaint.UpdatedByName = me.DisplayName ?? me.Email;
            await db.SaveChangesAsync(ct);
            return Results.Ok(complaint);
        }).RequireAuthorization(Policies.TenantManagerOrAdmin);
    }

    private static IResult Bad(string message) => Results.BadRequest(new { message });
    private static IResult NotFound() => Results.NotFound(new { message = "Complaint not found. It may have been removed; refresh the list." });

    internal sealed record ComplaintEdit(string? CustomerName, string? EmailAddress, string? Subject, string? Message, DateTime? ExpectedUpdatedAt = null);
}
