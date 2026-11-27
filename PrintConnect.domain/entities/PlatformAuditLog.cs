namespace PrintConnect.domain.Entities
{
    // Phase 8: append-only platform audit trail (Master DB). A database trigger rejects UPDATE/DELETE.
    // DetailsJson holds Master-level facts only; never tenant operational data or passwords.
    public class PlatformAuditLog
    {
        public long PlatformAuditLogId { get; set; }
        public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
        public string? ActorUserId { get; set; }
        public string? ActorEmail { get; set; }
        public string Action { get; set; } = string.Empty;
        public string? TargetType { get; set; }
        public string? TargetId { get; set; }
        public int? CompanyId { get; set; }
        public bool Succeeded { get; set; }
        public string? DetailsJson { get; set; }
        public string? IpAddress { get; set; }
    }
}
