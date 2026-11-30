using PrintConnect.domain.entities;

namespace PrintConnect.domain.Entities
{
    // Phase 9 (Master DB): Super Admin "Manage Subscription" and "Terms and Conditions".
    // Master-level facts only; nothing here references tenant operational data.

    public class SubscriptionPlan
    {
        public int PlanId { get; set; }
        public string PlanCode { get; set; } = string.Empty;
        public string PlanName { get; set; } = string.Empty;
        public decimal MonthlyPrice { get; set; }
        public int MaxUsers { get; set; }
        public int MaxBranches { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    // History of a company's subscriptions. At most one row per company is current
    // (Trial / Active / PastDue); a filtered unique index enforces it.
    public class CompanySubscription
    {
        public int CompanySubscriptionId { get; set; }
        public int CompanyId { get; set; }
        public int PlanId { get; set; }
        public string Status { get; set; } = SubscriptionStatuses.Trial;
        public DateTime StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public string? Notes { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string? CreatedByUserId { get; set; }
        public DateTime? SupersededAt { get; set; }

        public Company? Company { get; set; }
        public SubscriptionPlan? Plan { get; set; }
    }

    public static class SubscriptionStatuses
    {
        public const string Trial = "Trial";
        public const string Active = "Active";
        public const string PastDue = "PastDue";
        public const string Cancelled = "Cancelled";
        public const string Expired = "Expired";
        public const string Superseded = "Superseded";
        public static readonly string[] Current = [Trial, Active, PastDue];
        public static readonly string[] Settable = [Trial, Active, PastDue, Cancelled, Expired];
    }

    // Versioned platform terms. Only Draft versions are editable; at most one version is Published.
    public class TermsVersion
    {
        public int TermsVersionId { get; set; }
        public string VersionLabel { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string Status { get; set; } = TermsStatuses.Draft;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string? CreatedByUserId { get; set; }
        public DateTime? PublishedAt { get; set; }
        public string? PublishedByUserId { get; set; }
        public DateTime? RetiredAt { get; set; }
    }

    public static class TermsStatuses
    {
        public const string Draft = "Draft";
        public const string Published = "Published";
        public const string Retired = "Retired";
    }

    // A company Admin accepted a terms version on behalf of the company.
    public class CompanyTermsAcceptance
    {
        public int CompanyTermsAcceptanceId { get; set; }
        public int CompanyId { get; set; }
        public int TermsVersionId { get; set; }
        public string AcceptedByUserId { get; set; } = string.Empty;
        public string AcceptedByName { get; set; } = string.Empty;
        public DateTime AcceptedAt { get; set; } = DateTime.UtcNow;

        public Company? Company { get; set; }
        public TermsVersion? TermsVersion { get; set; }
    }
}
