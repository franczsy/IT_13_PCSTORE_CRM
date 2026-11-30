using PrintConnect.WinForms;

// Role-by-role desktop navigation on the QA data (Manager and Staff signed in through the real LoginForm).
internal sealed partial class Qa
{
    private async Task RolesAsync()
    {
        LoadAccounts();
        string[] all = ["Customers", "Inventory", "Stock Transfers", "Team", "Business Settings", "Reports"];
        foreach (var (role, expectedNav) in new[] { ("manager", "Customers, Inventory, Stock Transfers, Team, Reports"), ("staff", "Customers, Inventory") })
        {
            var dash = await SignInThroughUiAsync(accounts[role], $"40_{role}_signed_in");
            var nav = All(dash).OfType<Button>().Where(b => b.Visible).Select(b => b.Text.Trim()).ToHashSet();
            Record("Roles", $"{role}: sidebar sections (of {string.Join("/", all)})", expectedNav, string.Join(", ", all.Where(nav.Contains)));
            if (role == "manager")
            {
                var team = await VisitAsync(dash, "Team", 2500);
                Shot(dash, "41_manager_team");
                Record("Roles", "manager: Team page lists the company members", ">= 3 rows", All(team).OfType<DataGridView>().First().Rows.Count >= 3 ? ">= 3 rows" : $"{All(team).OfType<DataGridView>().First().Rows.Count} rows");
                await VisitAsync(dash, "Reports", 3000);
                Shot(dash, "42_manager_reports");
                Record("Roles", "manager: Reports page opens without an error", "no error", Qa.UiErrors.Count == 0 ? "no error" : Qa.UiErrors[^1]);
            }
            else
            {
                var customers = await VisitAsync(dash, "Customers", 2500);
                Shot(dash, "43_staff_customers");
                Record("Roles", "staff: Customers page shows only the assigned customer", 1, All(customers).OfType<DataGridView>().First().Rows.Count);
                var inv = await VisitAsync(dash, "Inventory", 2500);
                Shot(dash, "44_staff_inventory");
                var update = Field<Button>(inv, "updateButton"); var transfer = Field<Button>(inv, "transferButton");
                Record("Roles", "staff: Inventory is view-only (Update Stock / Transfer hidden or disabled)", "not usable",
                    (update.Visible && update.Enabled) || (transfer.Visible && transfer.Enabled) ? "usable" : "not usable");
            }
            dash.Close();
            await Task.Delay(500);
        }
    }
}
