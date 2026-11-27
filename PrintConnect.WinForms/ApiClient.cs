using System;
using System.Net.Http;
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

        public static void Logout() => Http.DefaultRequestHeaders.Authorization = null;
        public const int CompanyId = 1; // Development tenant; configure per company before deployment.
    }
}
