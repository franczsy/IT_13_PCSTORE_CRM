using System.Collections;
using System.Drawing;
using System.Reflection;
using System.Text.Json;
using System.Windows.Forms;
using PrintConnect.WinForms;

// Phase 10 UI logic checks (no API, forms are constructed but not shown):
// theme readability, buttons, sign-in, complaint review, ratings, Stock watch inventory, Super Admin navigation.
internal static class Phase10Checks
{
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private const BindingFlags SF = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly Assembly App = typeof(OrderForm).Assembly;
    private static Type T(string name) => App.GetType("PrintConnect.WinForms." + name, throwOnError: true)!;
    private static object? Get(object o, string name) => o.GetType().GetField(name, F)?.GetValue(o) ?? o.GetType().GetProperty(name, F)?.GetValue(o);
    private static void Set(object o, string name, object? value) => o.GetType().GetField(name, F)!.SetValue(o, value);
    private static object? Call(object o, string name, params object?[] args) => o.GetType().GetMethod(name, F)!.Invoke(o, args);
    private static Color Theme(string name) => (Color)T("CrmTheme").GetField(name, SF)!.GetValue(null)!;
    // PerformClick is ignored on forms that are not shown, so raise Click directly.
    private static void Click(Button b) => typeof(Control).GetMethod("OnClick", F)!.Invoke(b, [EventArgs.Empty]);
    private static void Role(string role) => typeof(ApiClient).GetProperty("TenantRole")!.SetValue(null, role);

    internal static void Run(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("10: " + name, ok, detail);
        ThemeChecks(Check);
        SignInChecks(Check);
        ComplaintChecks(Check);
        RatingChecks(Check);
        InventoryChecks(Check);
        SuperAdminChecks(Check);
        Role("");
    }

    private static void ThemeChecks(Action<string, bool, string> Check)
    {
        double Ratio(string fore, string back) => (double)T("CrmTheme").GetMethod("Contrast", SF)!.Invoke(null, [Theme(fore), Theme(back)])!;
        Check("Theme uses light surfaces and the approved purple accent",
            Theme("Background").GetBrightness() > 0.9f && Theme("Panel") == Color.White && Theme("Accent") == Color.FromArgb(109, 40, 217) &&
            Theme("Tint") == Color.FromArgb(239, 231, 251) && Theme("Text") == Color.FromArgb(23, 35, 60), "");
        foreach (var (fore, back) in new[] { ("Text", "Background"), ("Text", "Panel"), ("Muted", "Panel"), ("OnAccent", "Accent"), ("Accent", "Tint"),
                                             ("Success", "SuccessBg"), ("Warning", "WarningBg"), ("Danger", "DangerBg"), ("DisabledText", "DisabledBack"), ("Text", "Tint") })
        {
            var ratio = Ratio(fore, back);
            Check($"Readable contrast: {fore} on {back} ≥ 4.5:1", ratio >= 4.5, $"ratio={ratio:0.00}");
        }
        var button = new Button();
        var kind = T("CrmTheme").GetNestedType("ButtonKind", BindingFlags.NonPublic)!;
        T("CrmTheme").GetMethod("StyleButton", SF)!.Invoke(null, [button, Enum.Parse(kind, "Primary")]);
        bool enabledOk = button.BackColor == Theme("Accent") && button.ForeColor == Color.White;
        button.Enabled = false;
        bool disabledOk = button.BackColor == Theme("DisabledBack") && button.ForeColor == Theme("DisabledText");
        button.Enabled = true;
        Check("Primary button: purple/white, readable grey when disabled, restored when re-enabled",
            enabledOk && disabledOk && button.BackColor == Theme("Accent"), "");
        using var grid = new DataGridView();
        T("CrmTheme").GetMethod("ModernGrid", SF)!.Invoke(null, [grid]);
        Check("Tables: white rows, pale purple selection with navy text",
            grid.DefaultCellStyle.BackColor == Color.White && grid.DefaultCellStyle.SelectionBackColor == Theme("Tint") &&
            grid.DefaultCellStyle.SelectionForeColor == Theme("Text"), "");
    }

    private static void SignInChecks(Action<string, bool, string> Check)
    {
        using var login = new LoginForm();
        _ = login.Handle;
        var password = (TextBox)Get(login, "textBox2")!;
        var toggle = (Button)Get(login, "togglePassword")!;
        var error = (Label)Get(login, "errorLabel")!;
        Check("Sign in: password hidden by default", password.UseSystemPasswordChar && toggle.Text == "Show", "");
        Call(login, "TogglePassword");
        bool shown = !password.UseSystemPasswordChar && toggle.Text == "Hide" && toggle.AccessibleName == "Hide password";
        Call(login, "TogglePassword");
        Check("Sign in: Show/Hide toggles the password and its accessible name", shown && password.UseSystemPasswordChar && toggle.Text == "Show", "");
        login.GetType().GetMethod("button1_Click", F)!.Invoke(login, [null, EventArgs.Empty]);
        Check("Sign in: empty email gives a readable inline error (no network call)", error.Text.Contains("Enter your email address"), error.Text);
        var split = (TableLayoutPanel)Get(login, "split")!;
        login.ClientSize = new Size(940, 580);
        bool wide = split.ColumnCount == 2;
        login.ClientSize = new Size(560, 620);
        Check("Sign in: split layout when wide, brand band above the form when narrow", wide && split.ColumnCount == 1 && split.RowCount == 2,
            $"cols={split.ColumnCount}");
    }

    private static object Complaint(int id, string status, string subject = "Subject") =>
        new ViewComplaintsForm.InquiryData
        {
            ComplaintId = id, CustomerName = $"Customer {id}", EmailAddress = $"c{id}@example.invalid", Subject = subject,
            Message = "Line one\nLine two", Status = status, CreatedAt = new DateTime(2026, 11, 20, 8, 0, 0)
        };

    private static void ComplaintChecks(Action<string, bool, string> Check)
    {
        var dialogType = T("ComplaintReviewDialog");
        Form Dialog(object complaint, bool canEdit) => (Form)Activator.CreateInstance(dialogType, F, null, [complaint, canEdit], null)!;

        // Staff: read-only details, status editable.
        using (var staff = Dialog(Complaint(7, "Open"), false))
        {
            _ = staff.Handle;
            var subject = (TextBox)Get(staff, "subject")!;
            var status = (ComboBox)Get(staff, "status")!;
            var save = (Button)Get(staff, "save")!;
            var message = (TextBox)Get(staff, "message")!;
            Check("Review: shows the full message with line breaks", message.Text.Contains("Line one\r\nLine two"), message.Text);
            Check("Review (Staff): details read-only, Save disabled until something changes", subject.ReadOnly && !save.Enabled, "");
            status.SelectedItem = "In Progress";
            Check("Review (Staff): changing the status enables Save without a details edit",
                save.Enabled && (bool)Get(staff, "StatusChanged")! && !(bool)Get(staff, "DetailsChanged")!, "");
            Check("Review offers exactly Open / In Progress / Resolved",
                status.Items.Cast<object>().Select(o => o.ToString()).SequenceEqual(new[] { "Open", "In Progress", "Resolved" }), "");
        }
        // Manager: details editable and validated before calling the API.
        using (var manager = Dialog(Complaint(8, "In Progress"), true))
        {
            _ = manager.Handle;
            var subject = (TextBox)Get(manager, "subject")!;
            var email = (TextBox)Get(manager, "email")!;
            Check("Review (Manager): details editable", !subject.ReadOnly, "");
            subject.Text = "  ";
            Check("Review: empty subject is caught", Call(manager, "ValidateDetails")?.ToString()?.Contains("subject") == true, "");
            subject.Text = "Updated subject";
            email.Text = "not-an-email";
            Check("Review: invalid email is caught", Call(manager, "ValidateDetails")?.ToString()?.Contains("email") == true, "");
            email.Text = "fixed@example.invalid";
            Check("Review: valid edit passes local checks and is detected as a change",
                Call(manager, "ValidateDetails") is null && (bool)Get(manager, "DetailsChanged")!, "");
        }

        // List: saving updates the row and counts in place and keeps filters and selection.
        Role("Manager");
        using var form = new ViewComplaintsForm();
        _ = form.Handle;
        form.ClientSize = new Size(1100, 700);
        var list = (IList)Get(form, "_allInquiries")!;
        list.Clear();
        foreach (var c in new[] { Complaint(1, "Open"), Complaint(2, "Open"), Complaint(3, "Resolved") }) list.Add(c);
        Set(form, "loadedOnce", true);
        var combo = (ComboBox)Get(form, "comboBox1")!;
        var grid = (DataGridView)Get(form, "dataGridView1")!;
        var stats = (Dictionary<string, Label>)Get(form, "stats")!;
        Call(form, "ApplyFilter");
        grid.CurrentCell = grid.Rows[1].Cells["CustomerName"];
        var edited = (ViewComplaintsForm.InquiryData)Complaint(2, "Open", "Edited subject");
        Call(form, "ApplySaved", edited, true);
        Check("Saved edit updates the row in place and keeps the selection",
            grid.CurrentRow?.DataBoundItem is ViewComplaintsForm.InquiryData d && d.ComplaintId == 2 && d.Subject == "Edited subject", "");
        combo.SelectedItem = "Open";
        grid.CurrentCell = grid.Rows[0].Cells["CustomerName"];
        Call(form, "ApplySaved", (ViewComplaintsForm.InquiryData)Complaint(1, "In Progress"), true);
        Check("Status change refreshes the summary counts", stats["open"].Text == "1" && stats["progress"].Text == "1" && stats["resolved"].Text == "1",
            $"open={stats["open"].Text} progress={stats["progress"].Text}");
        Check("Filter kept after saving; a complaint that no longer matches is hidden with a note",
            (string?)combo.SelectedItem == "Open" && grid.RowCount == 1 && ((Label)Get(form, "countLabel")!).Text.Contains("no longer matches"), "");
        Check("Review button enabled when a complaint is selected", ((Button)Get(form, "reviewButton")!).Enabled, "");
    }

    private static void RatingChecks(Action<string, bool, string> Check)
    {
        var describe = T("RatingSummary").GetMethod("Describe", SF)!;
        (string, string) Describe(string json) => ((string, string))describe.Invoke(null, [JsonDocument.Parse(json).RootElement])!;
        var none = Describe("""{"ratingAverage":null,"ratingCount":0}""");
        var older = Describe("""{"customers":3}""");
        var three = Describe("""{"ratingAverage":3.67,"ratingCount":3}""");
        var one = Describe("""{"ratingAverage":5,"ratingCount":1}""");
        Check("Dashboard rating: 'No ratings yet' when none (and for older API responses)", none.Item1 == "No ratings yet" && older.Item1 == "No ratings yet", none.Item1);
        Check("Dashboard rating: average and count", three.Item1 == "3.7 / 5" && three.Item2.Contains("average of 3 customer ratings"), $"{three.Item1} | {three.Item2}");
        Check("Dashboard rating: singular wording for one rating", one.Item1 == "5.0 / 5" && one.Item2.EndsWith("1 customer rating"), one.Item2);

        var stars = (Control)Activator.CreateInstance(T("StarRating"))!;
        var value = stars.GetType().GetProperty("Value")!;
        value.SetValue(stars, 4);
        bool four = (int?)value.GetValue(stars) == 4;
        value.SetValue(stars, 9);
        Check("Star input accepts 1-5 and ignores out-of-range values", four && value.GetValue(stars) is null, "");

        Role("Staff");
        using var feedback = new Form1();
        _ = feedback.Handle;
        var type = (ComboBox)Get(feedback, "comboBox1")!;
        var rating = (Control)Get(feedback, "rating")!;
        type.SelectedItem = "Feedback";
        value.GetType();
        rating.GetType().GetProperty("Value")!.SetValue(rating, 5);
        type.SelectedItem = "Inquiry";
        Check("Feedback form: switching away from Feedback clears the rating (unrated stays empty)",
            rating.GetType().GetProperty("Value")!.GetValue(rating) is null, "");
        Check("Only Feedback carries a rating", (bool)typeof(Form1).GetMethod("IsFeedback", SF)!.Invoke(null, ["feedback"])! &&
            !(bool)typeof(Form1).GetMethod("IsFeedback", SF)!.Invoke(null, ["Inquiry"])!, "");
    }

    private static void InventoryChecks(Action<string, bool, string> Check)
    {
        var form = T("InventoryForm");
        var branchType = form.GetNestedType("BranchInfo", BindingFlags.NonPublic)!;
        var productType = form.GetNestedType("ProductInfo", BindingFlags.NonPublic)!;
        object Branch(int id, string code, bool main) => Activator.CreateInstance(branchType, id, code, code + " Branch", true, main)!;
        object Product(int id, string code, decimal reorder) => Activator.CreateInstance(productType, id, code, "Product " + code, reorder)!;
        Array Arr(Type t, params object[] items) { var a = Array.CreateInstance(t, items.Length); for (int i = 0; i < items.Length; i++) a.SetValue(items[i], i); return a; }
        var branches = Arr(branchType, Branch(1, "MAIN", true), Branch(2, "NORTH", false));
        var products = Arr(productType, Product(10, "CPU", 5), Product(11, "SSD", 5), Product(12, "GPU", 2), Product(13, "RAM", 6));
        var stock = new Dictionary<(int Branch, int Product), decimal> { [(1, 10)] = 12, [(1, 11)] = 3, [(1, 12)] = 0, [(1, 13)] = 18, [(2, 12)] = 9, [(2, 11)] = 8 };

        foreach (var role in new[] { "Manager", "Staff" })
        {
            Role(role);
            using var inv = (Form)Activator.CreateInstance(form, true)!;
            _ = inv.Handle;
            inv.ClientSize = new Size(1180, 760);
            Call(inv, "SetData", branches, products, stock);
            var title = (Label)Get(inv, "watchTitle")!;
            var grid = (DataGridView)Get(inv, "grid")!;
            var chips = (Dictionary<string, Button>)Get(inv, "chipButtons")!;
            var update = (Button)Get(inv, "updateButton")!;
            var transfer = (Button)Get(inv, "transferButton")!;
            if (role == "Manager")
            {
                Check("Stock watch counts products needing attention at the branch", title.Text == "2 products need attention", title.Text);
                var tiles = (IList)Get(inv, "alertTiles")!;
                var first = tiles[0]!;
                Check("Most urgent alert first, with the other branch's stock", (string)first.GetType().GetProperty("Title")!.GetValue(first)! == "Product GPU" &&
                    ((string)first.GetType().GetProperty("Detail")!.GetValue(first)!).Contains("9 at NORTH Branch"), (string)first.GetType().GetProperty("Detail")!.GetValue(first)!);
                Check("Filter chips show live counts", chips["all"].Text.EndsWith("4") && chips["in"].Text.EndsWith("2") && chips["low"].Text.EndsWith("1") && chips["out"].Text.EndsWith("1"),
                    string.Join(", ", chips.Values.Select(c => c.Text)));
                Click(chips["low"]);
                Check("Low filter shows only low-stock products", grid.RowCount == 1 && grid.Rows[0].Cells["Product"].Value?.ToString() == "Product SSD", "");
                Click(chips["all"]);
                Call(inv, "SelectProduct", 12);   // GPU
                var header = grid.Columns["OnHand"]!;
                grid.GetType().GetMethod("OnColumnHeaderMouseClick", F)!.Invoke(grid, [new DataGridViewCellMouseEventArgs(header.Index, -1, 0, 0, new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0))]);
                Check("On hand sorts lowest first and keeps the selected product", grid.Rows[0].Cells["Product"].Value?.ToString() == "Product GPU" &&
                    grid.CurrentRow?.Cells["Product"].Value?.ToString() == "Product GPU" && header.HeaderText.Contains('↑'),
                    $"{header.HeaderText} | rows={string.Join(",", grid.Rows.Cast<DataGridViewRow>().Select(r => r.Cells["Product"].Value))} | current={grid.CurrentRow?.Cells["Product"].Value} | selectedId={Get(inv, "selectedId")}");
                // (Visible reads false while the form is not shown, so the role gate is checked through Enabled.)
                Check("Manager: Update Stock and Transfer from the other branch offered", update.Enabled && transfer.Enabled &&
                    transfer.Text.Contains("Transfer from NORTH Branch"), transfer.Text);
                inv.ClientSize = new Size(820, 760);
                var main = (TableLayoutPanel)Get(inv, "main")!;
                Check("Inventory stacks the details below the list at narrow widths", main.ColumnCount == 1 && main.RowCount == 2, $"cols={main.ColumnCount}");
            }
            else
                Check("Staff: availability only (no Update Stock / Transfer)", !update.Enabled && !transfer.Enabled && grid.RowCount == 4, "");
        }
    }

    private static void SuperAdminChecks(Action<string, bool, string> Check)
    {
        using var login = new LoginForm();
        using var platform = (Form)Activator.CreateInstance(T("PlatformAdminForm"), F, null, [login], null)!;
        _ = platform.Handle;
        var tabs = (TabControl)Get(platform, "tabs")!;
        var rail = (IList)Get(platform, "railButtons")!;
        Check("Super Admin: app-style rail lists all five sections; default tab strip hidden",
            rail.Count == 5 && tabs.ItemSize.Height <= 1 && rail.Cast<Button>().Select(b => b.Text).SequenceEqual(tabs.TabPages.Cast<TabPage>().Select(p => p.Text)), "");
        Click((Button)rail[3]!);
        Check("Super Admin: rail selects the section", tabs.SelectedIndex == 3 && (bool)rail[3]!.GetType().GetProperty("Active")!.GetValue(rail[3])!, "");
        var page = tabs.TabPages[3];
        IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => new[] { x }.Concat(All(x)));
        var titles = All(page).OfType<Label>().Select(l => l.Text).ToList();
        Check("Subscriptions: separate 'Subscription plans' and 'Company subscriptions' cards",
            titles.Contains("Subscription plans") && titles.Contains("Company subscriptions") && All(page).OfType<DataGridView>().Count() == 2, "");
    }
}
