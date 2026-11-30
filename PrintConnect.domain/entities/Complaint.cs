using System;

namespace PrintConnect.domain.Entities;

// Separate tenant complaint lifecycle; legacy inquiry ID retained for safe migration auditing.
public class Complaint
{
    public int ComplaintId { get; set; }
    public int? LegacyInquiryId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string EmailAddress { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public string Status { get; set; } = "Open";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // Phase 10: last review change (status or details). NULL for complaints never edited.
    public DateTime? UpdatedAt { get; set; }
    public string? UpdatedByName { get; set; }
}
