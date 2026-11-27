using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace PrintConnect.WinForms
{
    // Local development API. Authentication comes from the user's login, not embedded credentials.
    public static class ApiClient
    {
        public static readonly HttpClient Http = new HttpClient
        {
            BaseAddress = new Uri("https://localhost:7296/")
        };
        public static async Task EnsureLoggedInAsync()
        {
            if (Http.DefaultRequestHeaders.Authorization?.Scheme != "Bearer" ||
                string.IsNullOrWhiteSpace(Http.DefaultRequestHeaders.Authorization.Parameter))
                throw new InvalidOperationException("No bearer token is available. Please log in again.");

            using var response = await Http.GetAsync("auth/check");
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
                throw new UnauthorizedAccessException("Your login token was rejected. Please log in again.");
            response.EnsureSuccessStatusCode();
        }

        // Phase 8A: the company and role come from the server (/auth/me) after login,
        // instead of a hard-coded company ID. The API enforces access regardless of these values.
        public static int CompanyId { get; private set; }
        public static string CompanyName { get; private set; } = string.Empty;
        public static string TenantRole { get; private set; } = string.Empty;
        public static string UserEmail { get; private set; } = string.Empty;
        public static bool IsSuperAdmin { get; private set; }

        public static async Task LoadSessionAsync()
        {
            using var response = await Http.GetAsync("auth/me");
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;

            static string Str(JsonElement e, string name) =>
                e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

            UserEmail = Str(root, "email");
            IsSuperAdmin = root.TryGetProperty("isSuperAdmin", out var sa) && sa.ValueKind == JsonValueKind.True;
            if (IsSuperAdmin)
            {
                CompanyId = 0; CompanyName = string.Empty; TenantRole = string.Empty;
                return;
            }

            var canAccess = root.TryGetProperty("canAccessTenant", out var ca) && ca.ValueKind == JsonValueKind.True;
            if (!canAccess)
            {
                var reason = Str(root, "tenantAccessDeniedReason");
                throw new UnauthorizedAccessException(
                    "This account is not assigned to an active company" + (reason.Length > 0 ? $" ({reason})." : ".") +
                    " Ask your administrator to provision access.");
            }

            CompanyId = root.GetProperty("companyId").GetInt32();
            CompanyName = Str(root, "companyName");
            TenantRole = Str(root, "tenantRole");
        }

        public static void Logout()
        {
            Http.DefaultRequestHeaders.Authorization = null;
            CompanyId = 0; CompanyName = string.Empty; TenantRole = string.Empty;
            UserEmail = string.Empty; IsSuperAdmin = false;
        }
    }
}
