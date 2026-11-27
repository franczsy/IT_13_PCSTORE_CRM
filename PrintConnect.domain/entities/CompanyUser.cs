using PrintConnect.domain.entities;

namespace PrintConnect.domain.Entities
{
    // Phase 8: scopes one Identity user to exactly one company (tenant).
    // The user's role (Admin / Manager / Staff) is stored in ASP.NET Core Identity roles.
    // Super Admin accounts never have a CompanyUser row, so they cannot reach tenant data.
    public class CompanyUser
    {
        public int CompanyUserId { get; set; }
        public string UserId { get; set; } = string.Empty;
        public int CompanyId { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public string? CreatedByUserId { get; set; }
        public DateTime? DeactivatedAt { get; set; }
        public string? DeactivatedByUserId { get; set; }
        public byte[] RowVersion { get; set; } = Array.Empty<byte>();

        public Company? Company { get; set; }
    }
}
