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

        // Phase 9: turns an unsuccessful API response into a sentence for the user. Prefers the API's own
        // "message" (e.g. the 503 "database not available" text) and never shows raw response bodies.
        public static async Task<string> DescribeFailureAsync(HttpResponseMessage response, string? whenUnauthorized = null)
        {
            var code = (int)response.StatusCode;
            string? apiMessage = null;
            try
            {
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                    apiMessage = m.GetString();
            }
            catch (JsonException) { }
            return code switch
            {
                401 => whenUnauthorized ?? "Your session has expired. Please log in again.",
                403 => apiMessage ?? "Your account does not have access to this.",
                503 => apiMessage ?? "The CRM database is not available right now. Please try again later.",
                >= 500 => apiMessage ?? $"The server had a problem (HTTP {code}). Please try again later.",
                _ => apiMessage ?? $"The request failed (HTTP {code})."
            };
        }

        // Phase 9: a readable explanation for connection-level failures (API not running, timeouts).
        public static string Describe(Exception ex) => ex switch
        {
            HttpRequestException { StatusCode: null } =>
                $"Cannot reach the CRM server at {Http.BaseAddress}. Make sure the API is running, then try again.",
            HttpRequestException { StatusCode: { } status } =>
                (int)status >= 500 ? $"The server had a problem (HTTP {(int)status}). Please try again later." : ex.Message,
            TaskCanceledException => "The CRM server did not respond in time. Please try again.",
            _ => ex.Message
        };

        public static void Logout()
        {
            Http.DefaultRequestHeaders.Authorization = null;
            CompanyId = 0; CompanyName = string.Empty; TenantRole = string.Empty;
            UserEmail = string.Empty; IsSuperAdmin = false;
        }
    }
}
