using System.Reflection;
using PrintConnect.WinForms;

// Phase 10 live tours: Sign in, Complaints review, Inventory (Stock watch) and Super Admin at normal and narrower widths.
internal sealed partial class LiveRun
{
    // True when the control and its whole rectangle are visible inside every parent (nothing clipped).
    private static bool FullyVisible(Control control)
    {
        if (!control.Visible) return false;
        var rect = control.RectangleToScreen(control.ClientRectangle);
        for (var parent = control.Parent; parent is not null; parent = parent.Parent)
            if (!parent.RectangleToScreen(parent.ClientRectangle).Contains(rect)) return false;
        return true;
    }

    private static IEnumerable<Control> Ancestors(Control c) { for (var p = c.Parent; p is not null; p = p.Parent) yield return p; }

    private static Form? OpenDialog(string typeName) =>
        Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.GetType().Name == typeName && f.Visible);

    private async Task SignInTourAsync(Seed seed)
    {
        ApiClient.Logout();
        using var login = new LoginForm();
        PlaceOffScreen(login);
        login.Show();
        await Task.Delay(700);
        Shot(login, "signin_normal");
        var email = Field<TextBox>(login, "textBox1");
        var password = Field<TextBox>(login, "textBox2");
        var signIn = Field<Button>(login, "button1");
        var error = Field<Label>(login, "errorLabel");
        Check("Sign in: split layout with brand panel, form and Show toggle fully visible",
            Field<TableLayoutPanel>(login, "split").ColumnCount == 2 && FullyVisible(signIn) && FullyVisible(Field<Button>(login, "togglePassword")));

        email.Text = seed.AdminAccount.Email;
        password.Text = "Wrong!Password9";
        signIn.PerformClick();
        await WaitForAsync(() => error.Visible, 15000);
        Check("Sign in: wrong password shows a readable inline error (no pop-up)", error.Visible && error.Text.Contains("Incorrect email or password") && FullyVisible(error), error.Text);
        Shot(login, "signin_error");

        login.ClientSize = new Size(560, 640);
        await Task.Delay(500);
        Shot(login, "signin_narrow");
        Check("Sign in (narrow): brand band above the form; fields and button not clipped",
            Field<TableLayoutPanel>(login, "split").ColumnCount == 1 && FullyVisible(signIn) && FullyVisible(email) &&
            FullyVisible(Field<Label>(login, "brandTagline")) && FullyVisible(Field<Label>(login, "brandTitle")));
        login.ClientSize = new Size(940, 580);

        password.Text = seed.AdminAccount.Password;   // typed into the form only; never printed
        signIn.PerformClick();
        await WaitForAsync(() => Application.OpenForms.OfType<DashboardForm>().Any(), 20000);
        var dashboard = Application.OpenForms.OfType<DashboardForm>().FirstOrDefault();
        Check("Sign in: correct credentials keep the existing routing (Admin -> business dashboard)",
            dashboard is not null && !login.Visible && ApiClient.TenantRole == "Admin");
        if (dashboard is not null) { await Task.Delay(1500); Shot(dashboard, "signin_routed_dashboard"); dashboard.Close(); }
        ApiClient.Logout();
    }

    private async Task ComplaintsTourAsync(LoginForm unused, Seed seed)
    {
        // ---- Staff: review and move the status ----
        using (var login = new LoginForm())
        using (var dashboard = await OpenDashboardAsync(login, seed.StaffA))
        {
            var page = await VisitAsync(dashboard, "Complaints", "staff_complaints", settleMs: 2000);
            var grid = Field<DataGridView>(page, "dataGridView1");
            var stats = Field<Dictionary<string, Label>>(page, "stats");
            var review = Field<Button>(page, "reviewButton");
            Check("Complaints: list and summary load", grid.Rows.Count == 2 && stats["open"].Text == "2", $"rows={grid.Rows.Count} open={stats["open"].Text}");
            Check("Complaints: 'Review complaint' action visible and not clipped", FullyVisible(review) && review.Enabled);
            SelectComplaint(grid, "Laptop");
            var task = (Task)page.GetType().GetMethod("ReviewSelectedAsync", F)!.Invoke(page, null)!;
            await WaitForAsync(() => OpenDialog("ComplaintReviewDialog") is not null);
            var dialog = OpenDialog("ComplaintReviewDialog")!;
            await Task.Delay(500);
            Shot(dialog, "staff_complaint_review");
            var subject = Field<TextBox>(dialog, "subject");
            var message = Field<TextBox>(dialog, "message");
            var status = Field<ComboBox>(dialog, "status");
            var texts = AllControls(dialog).OfType<Label>().Select(l => l.Text).ToList();
            Check("Review shows full message, customer, subject, date filed and current status",
                message.Text.Contains("3 cm scratch") && message.Text.Contains("replacement unit") && Field<TextBox>(dialog, "customer").Text == "Jose Reyes" &&
                subject.Text.StartsWith("Laptop") && (string?)status.SelectedItem == "Open" && texts.Any(t => t.StartsWith("Filed ")));
            Check("Staff review: details read-only, status can change", subject.ReadOnly && message.ReadOnly && status.Enabled);
            status.SelectedItem = "In Progress";
            Field<Button>(dialog, "save").PerformClick();
            await WaitForAsync(() => dialog.IsDisposed || !dialog.Visible, 15000);
            await task;
            await Task.Delay(300);
            var row = grid.CurrentRow?.DataBoundItem as ViewComplaintsForm.InquiryData;
            Check("After saving: row updated in place, selection kept, counts refreshed",
                row is { Subject: var s, Status: "In Progress" } && s.StartsWith("Laptop") && stats["open"].Text == "1" && stats["progress"].Text == "1",
                $"status={row?.Status} open={stats["open"].Text} progress={stats["progress"].Text}");
            Shot(dashboard, "staff_complaints_after_save");
            dashboard.Size = new Size(dashboard.MinimumSize.Width, dashboard.Height);
            await Task.Delay(600);
            Shot(dashboard, "staff_complaints_narrow");
            int visibleWidth = grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).Sum(c => c.Width);
            Check("Complaints (narrow): toolbar actions visible; no column cut off (low-priority columns hidden first)",
                FullyVisible(review) && FullyVisible(Field<Button>(page, "button1")) && grid.Columns["Status"]!.Visible &&
                grid.Columns["CreatedAt"]!.Visible && visibleWidth <= grid.ClientSize.Width + 1, $"columns={visibleWidth}px grid={grid.ClientSize.Width}px");
            dashboard.Close();
        }

        // ---- Manager: edit details; a server-side validation failure is shown, then a valid save ----
        using (var login = new LoginForm())
        using (var dashboard = await OpenDashboardAsync(login, seed.Manager))
        {
            var page = await VisitAsync(dashboard, "Complaints", "manager_complaints", settleMs: 2000);
            var grid = Field<DataGridView>(page, "dataGridView1");
            var stats = Field<Dictionary<string, Label>>(page, "stats");
            SelectComplaint(grid, "Laptop");
            // Enter opens the review (same handler as a key press; raised directly so focus on the desktop does not matter).
            grid.GetType().GetMethod("OnKeyDown", F)!.Invoke(grid, [new KeyEventArgs(Keys.Enter)]);
            await WaitForAsync(() => OpenDialog("ComplaintReviewDialog") is not null);
            var dialog = OpenDialog("ComplaintReviewDialog")!;
            await Task.Delay(400);
            var subject = Field<TextBox>(dialog, "subject");
            var email = Field<TextBox>(dialog, "email");
            var error = Field<Label>(dialog, "error");
            Check("Manager review: details editable", !subject.ReadOnly);
            subject.Text = "Laptop lid scratched on delivery";
            email.Text = "Jose <jose@example.invalid>";   // passes the local check, refused by the API's stricter rule
            Field<Button>(dialog, "save").PerformClick();
            await WaitForAsync(() => error.Visible, 15000);
            Shot(dialog, "manager_complaint_save_failed");
            Check("Failed save: dialog stays open with a clear reason", error.Visible && error.Text.Contains("Details not saved") && error.Text.Contains("valid email") && dialog.Visible, error.Text);
            email.Text = "jose@example.invalid";
            Field<ComboBox>(dialog, "status").SelectedItem = "Resolved";
            Field<Button>(dialog, "save").PerformClick();
            await WaitForAsync(() => dialog.IsDisposed || !dialog.Visible, 15000);
            await Task.Delay(500);
            var row = grid.CurrentRow?.DataBoundItem as ViewComplaintsForm.InquiryData;
            Check("Manager save: subject and status updated in the list and counts",
                row is { Subject: "Laptop lid scratched on delivery", Status: "Resolved" } && stats["resolved"].Text == "1" && stats["progress"].Text == "0",
                $"subject={row?.Subject} status={row?.Status}");
            Shot(dashboard, "manager_complaints_after_edit");
            dashboard.Close();
        }
    }

    private static void SelectComplaint(DataGridView grid, string subjectStart)
    {
        foreach (DataGridViewRow r in grid.Rows)
            if (r.DataBoundItem is ViewComplaintsForm.InquiryData d && d.Subject.StartsWith(subjectStart))
            { grid.CurrentCell = r.Cells.Cast<DataGridViewCell>().First(c => c.Visible); return; }
    }

    private static IEnumerable<Control> AllControls(Control root) => root.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(AllControls(c)));

    private async Task InventoryTourAsync(LoginForm unused, Seed seed)
    {
        using (var login = new LoginForm())
        using (var dashboard = await OpenDashboardAsync(login, seed.Manager))
        {
            var page = await VisitAsync(dashboard, "Inventory", "manager_inventory", settleMs: 2500);
            var title = Field<Label>(page, "watchTitle");
            var grid = Field<DataGridView>(page, "grid");
            var tiles = Field<System.Collections.IList>(page, "alertTiles");
            var update = Field<Button>(page, "updateButton");
            Check("Inventory: Stock watch lists products needing attention at Main", title.Text == "2 products need attention", title.Text);
            Check("Inventory: product list shows every active product with stock status", grid.Rows.Count == 5, $"rows={grid.Rows.Count}");
            var first = (Control)tiles[0]!;
            Check("Inventory: most urgent alert is the out-of-stock case, with North's stock",
                (string)first.GetType().GetProperty("Detail")!.GetValue(first)! == "Out of stock · 5 at North Branch",
                (string)first.GetType().GetProperty("Detail")!.GetValue(first)!);
            first.GetType().GetMethod("OnClick", F)!.Invoke(first, [EventArgs.Empty]);
            await Task.Delay(800);
            var transfer = Field<Button>(page, "transferButton");
            Check("Inventory: alert opens the product; transfer from North offered", grid.CurrentRow?.Cells["Product"].Value?.ToString() == "Cooler Master Q300L" &&
                FullyVisible(transfer) && transfer.Text.Contains("Transfer from North Branch"), transfer.Text);
            Shot(dashboard, "manager_inventory_alert_selected");

            // Transfer through the existing stock-transfers workflow.
            // The click opens a modal dialog, so queue it (PerformClick would block inside the dialog's loop)
            // and drive the dialog straight away.
            dashboard.BeginInvoke(() => transfer.PerformClick());
            await WaitForAsync(() => Application.OpenForms.Cast<Form>().Any(f => f.Visible && f.Text.StartsWith("Transfer ")));
            var editor = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Visible && f.Text.StartsWith("Transfer "));
            if (editor is not null) AllControls(editor).OfType<NumericUpDown>().First().Value = 3;
            Check("Inventory: Transfer opens the transfer dialog with a before/after preview", editor is not null &&
                AllControls(editor).OfType<Label>().Any(l => l.Text.Contains("North Branch: 5 → 2") && l.Text.Contains("Main Branch: 0 → 3")),
                editor is null ? "no dialog" : string.Join(" / ", AllControls(editor).OfType<Label>().Select(l => l.Text).Where(t => t.Contains('→'))));
            if (editor is null) { dashboard.Close(); return; }
            Shot(editor, "manager_inventory_transfer_dialog");
            AllControls(editor).OfType<Button>().First(b => b.Text == "Save").PerformClick();
            var status = Field<Label>(page, "status");
            await WaitForAsync(() => status.Text.Contains("transferred"), 15000);
            await Task.Delay(800);
            Check("Inventory: transfer saved through the API; stock and alerts refreshed",
                status.Text.Contains("3 units of Cooler Master Q300L transferred to Main Branch") && title.Text == "1 product needs attention", $"{status.Text} | {title.Text}");
            Shot(dashboard, "manager_inventory_after_transfer");

            // Update Stock opens the existing adjustment dialog for the selected product and branch.
            dashboard.BeginInvoke(() => update.PerformClick());   // modal: queue the click (see transfer above)
            await WaitForAsync(() => OpenDialog("StockAdjustDialog") is not null);
            var adjust = OpenDialog("StockAdjustDialog");
            Check("Inventory: Update Stock opens the existing stock adjustment dialog", adjust is not null);
            if (adjust is not null) { await Task.Delay(500); Shot(adjust, "manager_inventory_update_stock_dialog"); adjust.Close(); }
            await Task.Delay(400);

            dashboard.Size = new Size(dashboard.MinimumSize.Width, dashboard.Height);
            await Task.Delay(800);
            Shot(dashboard, "manager_inventory_narrow");
            var chain = string.Join(" < ", new[] { (Control)update }.Concat(Ancestors(update)).Take(5)
                .Select(c => $"{c.GetType().Name}{c.RectangleToScreen(c.ClientRectangle)}"));
            Check("Inventory (narrow): details stack below the list; actions not clipped",
                Field<TableLayoutPanel>(page, "main").ColumnCount == 1 && FullyVisible(update), chain);
            dashboard.Close();
        }
        using (var login = new LoginForm())
        using (var dashboard = await OpenDashboardAsync(login, seed.StaffA))
        {
            var page = await VisitAsync(dashboard, "Inventory", "staff_inventory", settleMs: 2500);
            Check("Inventory (Staff): availability visible; Update Stock and Transfer hidden",
                Field<DataGridView>(page, "grid").Rows.Count == 5 && !Field<Button>(page, "updateButton").Visible && !Field<Button>(page, "transferButton").Visible);
            dashboard.Close();
        }
    }

    // Called from SuperAdminTourAsync: rail navigation and narrower width.
    private async Task SuperAdminDesignChecksAsync(Form platform)
    {
        var rail = Field<System.Collections.IList>(platform, "railButtons");
        var tabs = Field<TabControl>(platform, "tabs");
        Check("Super Admin: app-style rail with five sections; default tab strip hidden",
            rail.Count == 5 && tabs.ItemSize.Height <= 1 && rail.Cast<Control>().All(FullyVisible));
        ((Button)rail[0]!).PerformClick();
        await Task.Delay(600);
        Shot(platform, "superadmin_companies");
        ((Button)rail[3]!).PerformClick();
        await Task.Delay(1200);
        var plans = Field<DataGridView>(platform, "plansGrid");
        Check("Super Admin subscriptions: plans card separate from company subscriptions", plans.Rows.Count == 2 &&
            Field<DataGridView>(platform, "subscriptions").Rows.Count == 1 && FullyVisible(Field<Button>(platform, "changeSubscription")) && FullyVisible(Field<Button>(platform, "addPlan")),
            $"plans={plans.Rows.Count}");
        Shot(platform, "superadmin_subscriptions_split");
        ((Button)rail[2]!).PerformClick();
        await Task.Delay(1000);
        Check("Super Admin: audit log still available", Field<DataGridView>(platform, "audit").Rows.Count > 0);
        Shot(platform, "superadmin_audit");
        ((Button)rail[3]!).PerformClick();
        platform.Size = new Size(platform.MinimumSize.Width, platform.MinimumSize.Height);
        await Task.Delay(800);
        Shot(platform, "superadmin_subscriptions_narrow");
        Check("Super Admin (narrow): rail, plan and subscription actions visible; both tables keep usable height",
            rail.Cast<Control>().All(FullyVisible) && FullyVisible(Field<Button>(platform, "changeSubscription")) &&
            Field<Button>(platform, "editPlan").Visible && plans.Height >= 80 && Field<DataGridView>(platform, "subscriptions").Height >= 80,
            $"size={platform.Size} plansHeight={plans.Height} subsHeight={Field<DataGridView>(platform, "subscriptions").Height}");
    }
}
