namespace PrintConnect.domain.Entities
{
    // Phase 9 (tenant DB): CRM workflows from the use-case diagram. All tables are new; no existing
    // tenant table is altered. User IDs are Identity IDs from the Master DB (no cross-database FK);
    // display names are snapshots taken when the row is written.

    // A Staff member's access to one customer record ("View Authorized Customer Records").
    // A customer may be assigned to several staff members. Revoking keeps the row for history.
    public class CustomerAssignment
    {
        public int CustomerAssignmentId { get; set; }
        public int CustomerId { get; set; }
        public string UserId { get; set; } = string.Empty;
        public string UserName { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;
        public string Source { get; set; } = CustomerAssignmentSources.Manual;
        public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
        public string? AssignedByUserId { get; set; }
        public string? AssignedByName { get; set; }
        public DateTime? RevokedAt { get; set; }
        public string? RevokedByName { get; set; }

        public Customer? Customer { get; set; }
    }

    public static class CustomerAssignmentSources
    {
        public const string Manual = "Manual";             // Manager/Admin assigned the customer
        public const string CreatedByStaff = "CreatedByStaff"; // Staff registered the customer during a sale
        public static readonly string[] All = [Manual, CreatedByStaff];
    }

    // Sales pipeline entry ("Manage Leads" / "Manage Sales Pipeline" / "Update Assigned Leads").
    public class Lead
    {
        public int LeadId { get; set; }
        public int? CustomerId { get; set; }
        public string ContactName { get; set; } = string.Empty;
        public string? EmailAddress { get; set; }
        public string? PhoneNumber { get; set; }
        public string Source { get; set; } = "Walk-in";
        public string Interest { get; set; } = string.Empty;
        public string Stage { get; set; } = LeadStages.New;
        public decimal? EstimatedValue { get; set; }
        public string? Notes { get; set; }
        public string? AssignedToUserId { get; set; }
        public string? AssignedToName { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string? CreatedByUserId { get; set; }
        public string? CreatedByName { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public string? UpdatedByUserId { get; set; }
        public string? UpdatedByName { get; set; }
        public DateTime? ClosedAt { get; set; }

        public Customer? Customer { get; set; }
    }

    public static class LeadStages
    {
        public const string New = "New";
        public const string Contacted = "Contacted";
        public const string Qualified = "Qualified";
        public const string Proposal = "Proposal";
        public const string Won = "Won";
        public const string Lost = "Lost";
        public static readonly string[] All = [New, Contacted, Qualified, Proposal, Won, Lost];
        public static bool IsClosed(string stage) => stage is Won or Lost;
    }

    // Scheduled customer contact ("Manage Follow-ups" / "Manage Assigned Follow-ups"). Retention
    // outreach created by the Admin's promotion & retention workflow is a follow-up of type Retention.
    public class FollowUp
    {
        public int FollowUpId { get; set; }
        public int? LeadId { get; set; }
        public int? CustomerId { get; set; }
        public int? PromotionId { get; set; }
        public string FollowUpType { get; set; } = FollowUpTypes.General;
        public string Subject { get; set; } = string.Empty;
        public string? Notes { get; set; }
        public DateTime DueAt { get; set; }
        public string Status { get; set; } = FollowUpStatuses.Open;
        public string? Outcome { get; set; }
        public string AssignedToUserId { get; set; } = string.Empty;
        public string AssignedToName { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string? CreatedByUserId { get; set; }
        public string? CreatedByName { get; set; }
        public DateTime? CompletedAt { get; set; }
        public string? CompletedByUserId { get; set; }
        public string? CompletedByName { get; set; }

        public Lead? Lead { get; set; }
        public Customer? Customer { get; set; }
        public Promotion? Promotion { get; set; }
    }

    public static class FollowUpTypes
    {
        public const string General = "General";
        public const string Retention = "Retention";
        public static readonly string[] All = [General, Retention];
    }

    public static class FollowUpStatuses
    {
        public const string Open = "Open";
        public const string Completed = "Completed";
        public const string Cancelled = "Cancelled";
        public static readonly string[] All = [Open, Completed, Cancelled];
    }

    // Recorded and tracked only: the CRM never publishes promotions or changes order prices.
    public class Promotion
    {
        public int PromotionId { get; set; }
        public string PromotionCode { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string PromotionType { get; set; } = PromotionTypes.PcBundle;
        public string? Description { get; set; }
        public decimal? DiscountPercent { get; set; }
        public decimal? DiscountAmount { get; set; }
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public string Status { get; set; } = PromotionStatuses.Draft;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string? CreatedByUserId { get; set; }
        public string? CreatedByName { get; set; }
        public DateTime? UpdatedAt { get; set; }
        public string? UpdatedByName { get; set; }
    }

    // The four promotion kinds named on the use-case diagram.
    public static class PromotionTypes
    {
        public const string PcBundle = "PcBundle";
        public const string FreeCheckupRepeatClient = "FreeCheckupRepeatClient";
        public const string StudentDiscount = "StudentDiscount";
        public const string SeasonalSale = "SeasonalSale";
        public static readonly string[] All = [PcBundle, FreeCheckupRepeatClient, StudentDiscount, SeasonalSale];
    }

    public static class PromotionStatuses
    {
        public const string Draft = "Draft";
        public const string Active = "Active";
        public const string Paused = "Paused";
        public const string Ended = "Ended";
        public static readonly string[] All = [Draft, Active, Paused, Ended];
    }

    // Store-specific settings ("Manage Business Settings" / "Store Settings and Data Privacy").
    // Keys are whitelisted by the API; secrets are never stored here.
    public class BusinessSetting
    {
        public string SettingKey { get; set; } = string.Empty;
        public string SettingValue { get; set; } = string.Empty;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public string? UpdatedByUserId { get; set; }
        public string? UpdatedByName { get; set; }
    }
}
