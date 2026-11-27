using System;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Windows.Forms;

namespace PrintConnect.WinForms
{
    public partial class LoginForm : Form
    {
        private static readonly HttpClient client = ApiClient.Http;

        public LoginForm()
        {
            InitializeComponent();
            textBox2.UseSystemPasswordChar = true;
        }

        private async void button1_Click(object sender, EventArgs e)
        {
            try
            {
                // 1. Get the email and password from the textboxes
                var loginData = new
                {
                    email = textBox1.Text,    // Assuming textBox1 is Email
                    password = textBox2.Text  // Assuming textBox2 is Password
                };

                // 2. Send it to the API's login endpoint
                var response = await client.PostAsJsonAsync("login?useCookies=false", loginData);

                if (response.IsSuccessStatusCode)
                {
                    using (var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
                    {
                        if (!payload.RootElement.TryGetProperty("accessToken", out var tokenElement))
                            throw new InvalidOperationException("Login did not return an access token.");
                        var token = tokenElement.GetString();
                        if (string.IsNullOrWhiteSpace(token))
                            throw new InvalidOperationException("The API returned an empty access token.");
                        ApiClient.Http.DefaultRequestHeaders.Authorization =
                            new AuthenticationHeaderValue("Bearer", token);
                    }
                    await ApiClient.EnsureLoggedInAsync();
                    // Phase 8A: resolve company and role from the server.
                    await ApiClient.LoadSessionAsync();
                    if (ApiClient.IsSuperAdmin)
                    {
                        // Super Admin has no tenant access by design. The platform console arrives in Stage E.
                        ApiClient.Logout();
                        MessageBox.Show("This is a platform Super Admin account. It cannot open business (tenant) screens.\n" +
                                        "The Super Admin console will be available in a later update.",
                                        "Super Admin", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    MessageBox.Show($"Login Successful! Welcome to PC Store CRM.\n{ApiClient.CompanyName} • {ApiClient.TenantRole}", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);

                    // 3. Open the main dashboard (Form1) and hide the login screen
                    DashboardForm mainForm = new DashboardForm(this);
                    mainForm.Show();
                    this.Hide();
                }
                else
                {
                    MessageBox.Show("Invalid email or password.", "Login Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            catch (Exception ex)
            {
                ApiClient.Logout();
                MessageBox.Show("Login failed: " + ex.Message, "Login Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // This empty method fixes the error you just got!
        private void label2_Click(object sender, EventArgs e)
        {
        }
    }
}