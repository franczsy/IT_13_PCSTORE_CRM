using System.Text.Json;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;

namespace Printcconnect.api.Security;

public static class PlatformAudit
{
    // Adds an audit row to the context. The caller's SaveChanges/transaction commits it together
    // with the change being audited, so the audit trail and the change cannot diverge.
    public static void Add(MasterCrmDbContext db, string action, bool succeeded,
        string? actorUserId, string? actorEmail, string? targetType = null, string? targetId = null,
        int? companyId = null, object? details = null, string? ipAddress = null)
    {
        db.PlatformAuditLogs.Add(new PlatformAuditLog
        {
            OccurredAt = DateTime.UtcNow,
            Action = action,
            Succeeded = succeeded,
            ActorUserId = actorUserId,
            ActorEmail = actorEmail,
            TargetType = targetType,
            TargetId = targetId,
            CompanyId = companyId,
            DetailsJson = details is null ? null : JsonSerializer.Serialize(details),
            IpAddress = ipAddress
        });
    }
}
