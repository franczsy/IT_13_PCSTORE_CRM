using System.Collections;
using System.Reflection;
using System.Windows.Forms;
using PrintConnect.WinForms;

// Phase 8C UI logic check for the Sales Orders product picker. The form is constructed but never shown,
// so no API call is made (data loads only on Form.Shown). Private members are reached by reflection.
internal static class Program
{
    private static readonly List<(bool Ok, string Name, string Detail)> Results = new();
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic;

    [STAThread]
    private static int Main()
    {
        Application.EnableVisualStyles();
        using var form = new OrderForm();
        _ = form.Handle; // create handles without showing the window

        T Field<T>(string name) => (T)typeof(OrderForm).GetField(name, F)!.GetValue(form)!;
        void SetField(string name, object? value) => typeof(OrderForm).GetField(name, F)!.SetValue(form, value);
        void Call(string name, params object?[] args) => typeof(OrderForm).GetMethod(name, F)!.Invoke(form, args);

        var branchPicker = Field<ComboBox>("branchPicker");
        var productPicker = Field<ComboBox>("productPicker");
        var search = Field<TextBox>("productSearch");
        var createButton = Field<Button>("createButton");
        var pricePreview = Field<Label>("pricePreview");
        var branchProducts = Field<IList>("branchProducts");
        var customers = Field<IList>("customers");
        var branchCodes = Field<IDictionary>("branchCodes");

        var choiceType = typeof(OrderForm).GetNestedType("Choice", BindingFlags.NonPublic)!;
        var optionType = typeof(OrderForm).GetNestedType("ProductOption", BindingFlags.NonPublic)!;
        object Choice(int id, string label) => Activator.CreateInstance(choiceType, id, label, 0m)!;
        object Option(int id, string code, string name, decimal price, decimal qty) => Activator.CreateInstance(optionType, id, code, name, price, qty)!;
        int SelectedId() => productPicker.SelectedItem is { } o ? (int)optionType.GetProperty("ProductId")!.GetValue(o)! : -1;

        // Branches MAIN (1) and TEST (2); a customer so only the product selection gates the button.
        var main = Choice(1, "MAIN  •  Main Branch"); var test = Choice(2, "TEST  •  Test Branch");
        branchCodes[1] = "MAIN"; branchCodes[2] = "TEST";
        SetField("loadingBranches", true);
        branchPicker.DataSource = Array.CreateInstance(choiceType, 2);
        var arr = (Array)branchPicker.DataSource; arr.SetValue(main, 0); arr.SetValue(test, 1);
        branchPicker.DataSource = null; branchPicker.DataSource = arr;
        branchPicker.SelectedItem = main;
        SetField("loadingBranches", false);
        customers.Add(Choice(7, "Customer 7"));

        void LoadBranch(object branch, int branchId, params object[] options)
        {
            // Mirrors the end of LoadBranchStockAsync after a successful response for 'branch'.
            SetField("loadingBranches", true); branchPicker.SelectedItem = branch; SetField("loadingBranches", false);
            var keep = SelectedId() is var k && k > 0 ? (int?)k : null;
            branchProducts.Clear();
            foreach (var o in options) branchProducts.Add(o);
            SetField("stockLoadedForBranchId", (int?)branchId);
            SetField("loadingStock", false);
            Call("ApplyProductFilter", keep);
        }

        var rtx = Option(101, "GPU-RTX4060", "RTX 4060", 18999m, 10m);
        var ryzen = Option(102, "CPU-R5-5600G", "Ryzen 5 5600G", 7999m, 5m);
        var ssd = Option(103, "SSD-NVME-1TB", "Samsung 980 NVMe 1TB", 4500m, 3m);

        // 1. MAIN list shows only what was loaded for MAIN; nothing preselected; Create disabled.
        LoadBranch(main, 1, rtx, ryzen, ssd);
        Check("MAIN shows exactly its 3 in-stock products", productPicker.Items.Count == 3, $"items={productPicker.Items.Count}");
        Check("no product preselected, Create disabled until one is chosen", productPicker.SelectedIndex == -1 && !createButton.Enabled);
        Check("label shows name and branch quantity", rtx.ToString()!.StartsWith("RTX 4060 — Available: 10"), rtx.ToString()!);

        // 2. Search by name and by code.
        search.Text = "ryzen";
        Check("search by name narrows to 1 and selects it", productPicker.Items.Count == 1 && SelectedId() == 102);
        Check("Create enabled for a valid selection", createButton.Enabled);
        Check("estimated total uses the internal ProductId's price", pricePreview.Text.Contains("7,999.00") && pricePreview.Text.Contains("Available at MAIN: 5"), pricePreview.Text);
        search.Text = "gpu-rtx";
        Check("search by product code / SKU", productPicker.Items.Count == 1 && SelectedId() == 101);
        search.Text = "e";   // matches "Ryzen 5 5600G" and "Samsung 980 NVMe 1TB", not the selected RTX
        Check("ambiguous search: hidden selection is cleared, nothing auto-picked", productPicker.Items.Count == 2 && SelectedId() == -1 && !createButton.Enabled, $"items={productPicker.Items.Count} sel={SelectedId()}");
        search.Text = "zzz";
        Check("no matches: empty list, Create disabled, message", productPicker.Items.Count == 0 && !createButton.Enabled && pricePreview.Text.Contains("No products match"), pricePreview.Text);
        search.Text = "";
        productPicker.SelectedItem = productPicker.Items.Cast<object>().First(o => o.Equals(ssd));
        Check("clearing the search keeps the chosen product", SelectedId() == 103 && createButton.Enabled);

        // 3. Switch to TEST: product list replaced; selection not available at TEST is cleared.
        var rtxTest = Option(101, "GPU-RTX4060", "RTX 4060", 18999m, 2m);
        LoadBranch(test, 2, rtxTest);
        Check("TEST shows only TEST's in-stock products", productPicker.Items.Count == 1 && productPicker.Items[0]!.Equals(rtxTest));
        Check("previous selection (SSD, not at TEST) cleared; Create disabled", SelectedId() == -1 && !createButton.Enabled);
        productPicker.SelectedIndex = 0;
        Check("quantity shown is TEST's (2), not MAIN's (10)", pricePreview.Text.Contains("Available at TEST: 2"), pricePreview.Text);
        // Switching back keeps a product that also exists at the new branch, with the new branch's quantity.
        LoadBranch(main, 1, rtx, ryzen, ssd);
        Check("product available at both branches stays selected with MAIN's quantity", SelectedId() == 101 && pricePreview.Text.Contains("Available at MAIN: 10"), pricePreview.Text);

        // 4. Stale-selection guard: list belongs to another branch / still loading => cannot submit.
        SetField("stockLoadedForBranchId", (int?)2); Call("UpdateCreateEnabled");
        Check("list loaded for another branch => Create disabled", !createButton.Enabled);
        SetField("stockLoadedForBranchId", (int?)1); SetField("loadingStock", true); Call("UpdateCreateEnabled");
        Check("list still loading => Create disabled", !createButton.Enabled);
        SetField("loadingStock", false); Call("UpdateCreateEnabled");
        Check("list current for selected branch => Create enabled", createButton.Enabled);

        // 5. Empty branch.
        LoadBranch(test, 2);
        Check("empty branch: message and Create disabled", productPicker.Items.Count == 0 && !createButton.Enabled &&
              pricePreview.Text == "No products currently available at this branch.", pricePreview.Text);

        // 6. After a sale the reload shows the new quantity; a sold-out product disappears.
        LoadBranch(main, 1, rtx, ryzen, ssd);
        productPicker.SelectedItem = ryzen;
        LoadBranch(main, 1, rtx, Option(102, "CPU-R5-5600G", "Ryzen 5 5600G", 7999m, 2m), ssd);
        Check("refreshed quantity shown after a sale (5 -> 2)", SelectedId() == 102 && pricePreview.Text.Contains("Available at MAIN: 2"), pricePreview.Text);
        LoadBranch(main, 1, rtx, ssd);
        Check("sold-out product removed and deselected", SelectedId() == -1 && productPicker.Items.Count == 2 && !createButton.Enabled);

        // ---------------- Phase 8D: ReturnsForm construction and action states (no API) ----------------
        ReturnsFormChecks();
        StockAdjustmentChecks();
        PlatformNavigationChecks();
        Phase10Checks.Run(Check);
        ReturnsGuidanceChecks.Run(Check);

        foreach (var (ok, name, detail) in Results)
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(ok || detail.Length == 0 ? "" : "  -> " + detail)}");
        var failed = Results.Count(r => !r.Ok);
        Console.WriteLine($"TOTAL: {Results.Count}  PASSED: {Results.Count - failed}  FAILED: {failed}");
        return failed == 0 ? 0 : 1;
    }

    private static void Check(string name, bool ok, string detail = "") => Results.Add((ok, name, detail));

    private static void ReturnsFormChecks()
    {
        void SetRole(string role) => typeof(ApiClient).GetProperty("TenantRole")!.SetValue(null, role);
        using var form = new ReturnsForm();
        _ = form.Handle;
        Check("D: ReturnsForm constructs and lays out without an API", true);
        var viewport = form.Controls[0].Controls.OfType<Panel>().Single(panel => panel.AutoScroll);
        var board = (TableLayoutPanel)viewport.Controls[0];
        form.ClientSize = new System.Drawing.Size(1280, 850);
        Check("D: wide Returns window uses two columns", board.ColumnCount == 2 && board.RowCount == 2);
        form.ClientSize = new System.Drawing.Size(760, 600);
        Check("D: narrow Returns window stacks four cards in a scrollable view", board.ColumnCount == 1 &&
            board.RowCount == 4 && board.Height > viewport.ClientSize.Height);
        T Fld<T>(string name) => (T)typeof(ReturnsForm).GetField(name, F)!.GetValue(form)!;
        void Set(string name, object? v) => typeof(ReturnsForm).GetField(name, F)!.SetValue(form, v);
        void Invoke(string name) => typeof(ReturnsForm).GetMethod(name, F)!.Invoke(form, null);

        // Order flags drive the lifecycle buttons; Cancel Order also needs Manager/Admin.
        var order = System.Text.Json.JsonDocument.Parse("""
            {"orderId":213,"status":"Paid","stockTracked":false,"canCancel":true,"canDispatch":true,"canDeliver":true,"canReturn":false,"canReject":false}
            """).RootElement.Clone();
        Set("currentOrder", (System.Text.Json.JsonElement?)order);
        SetRole("Staff"); Invoke("UpdateOrderButtons");
        Check("D: Staff on a Paid order: Deliver/Dispatch on, Cancel off (Manager only), Return/Reject off",
            Fld<Button>("deliverButton").Enabled && Fld<Button>("dispatchButton").Enabled && !Fld<Button>("cancelOrderButton").Enabled &&
            !Fld<Button>("returnButton").Enabled && !Fld<Button>("rejectButton").Enabled);
        SetRole("Manager"); Invoke("UpdateOrderButtons");
        Check("D: Manager on a Paid order: Cancel Order enabled", Fld<Button>("cancelOrderButton").Enabled);

        // Return states drive receive / inspect / decide / cancel.
        var json = """
            [{"salesReturnId":5,"returnNumber":"RET-000005","orderId":220,"returnType":"DeliveryRejection","status":"AwaitingReceipt","reason":"refused",
              "items":[{"salesReturnItemId":9,"productCode":"GPU-1","productName":"RTX","quantity":2,"inspections":[]}]},
             {"salesReturnId":6,"returnNumber":"RET-000006","orderId":221,"returnType":"CustomerReturn","status":"Inspected","reason":"faulty",
              "receivingBranchCode":"MAIN","receivedByName":"Staff","receivedAt":"2026-11-27T10:00:00",
              "items":[{"salesReturnItemId":10,"productCode":"CPU-1","productName":"Ryzen","quantity":3,
                "inspections":[{"returnInspectionId":31,"quantity":1,"condition":"Resellable","disposition":"AwaitingDecision"},
                               {"returnInspectionId":32,"quantity":2,"condition":"Defective","disposition":"Quarantined"}]}]}]
            """;
        var arr = System.Text.Json.JsonDocument.Parse(json).RootElement.EnumerateArray().Select(e => e.Clone()).ToArray();
        Set("returns", arr);
        var grid = Fld<DataGridView>("returnGrid");
        var table = new System.Data.DataTable(); table.Columns.Add("ID"); table.Columns.Add("Return #");
        table.Rows.Add(5, "RET-000005"); table.Rows.Add(6, "RET-000006");
        grid.DataSource = table;
        grid.CurrentCell = grid.Rows[0].Cells["Return #"];
        Invoke("ShowReturnDetail");
        Check("D: rejection awaiting receipt: Receive on, Inspect/Decide off, Cancel off (rejections cannot be withdrawn)",
            Fld<Button>("receiveButton").Enabled && !Fld<Button>("inspectButton").Enabled && !Fld<Button>("decideButton").Enabled && !Fld<Button>("cancelReturnButton").Enabled);
        var detail = Fld<DataGridView>("detailGrid");
        Check("D: uninspected item shown as AwaitingReceipt", detail.Rows.Count == 1 && detail.Rows[0].Cells["Disposition"].Value?.ToString() == "AwaitingReceipt");
        grid.CurrentCell = grid.Rows[1].Cells["Return #"];
        Invoke("ShowReturnDetail");
        Check("D: inspected return lists one row per inspection line with its disposition",
            detail.Rows.Count == 2 && detail.Rows[0].Cells["Disposition"].Value?.ToString() == "AwaitingDecision" &&
            detail.Rows[1].Cells["Disposition"].Value?.ToString() == "Quarantined" && detail.Rows[1].Cells["InspectionId"].Value?.ToString() == "32");
        detail.CurrentCell = detail.Rows[0].Cells["Product"];
        Check("D: Manager can decide an inspected return; Receive/Inspect off", Fld<Button>("decideButton").Enabled && !Fld<Button>("receiveButton").Enabled && !Fld<Button>("inspectButton").Enabled);
        SetRole("Staff"); Invoke("UpdateReturnButtons");
        Check("D: Staff cannot decide (button disabled; API also returns 403)", !Fld<Button>("decideButton").Enabled);
        SetRole("");
    }

private static void StockAdjustmentChecks()
    {
        var winForms = typeof(OrderForm).Assembly;
        var dialogType = winForms.GetType("PrintConnect.WinForms.StockAdjustDialog")!;
        var branchType = dialogType.GetNestedType("BranchItem", BindingFlags.NonPublic)!;
        using var form = (Form)Activator.CreateInstance(dialogType, "tenant/1/", null, null)!;
        T Field<T>(string name) => (T)dialogType.GetField(name, F)!.GetValue(form)!;
        object? Invoke(string name, params object?[] args) => dialogType.GetMethod(name, F)!.Invoke(form, args);

        var catalog = Field<List<(int, string, string)>>("Catalog");
        catalog.Add((101, "CPU-1", "Ryzen"));
        catalog.Add((102, "SSD-1", "NVMe drive"));
        var branches = Array.CreateInstance(branchType, 2);
        branches.SetValue(Activator.CreateInstance(branchType, 1, "MAIN", "Main branch"), 0);
        branches.SetValue(Activator.CreateInstance(branchType, 2, "NORTH", "North branch"), 1);
        var pending = new TaskCompletionSource<Dictionary<int, decimal>>();
        dialogType.GetField("BranchStockLoader", F)!.SetValue(form, new Func<int, Task<Dictionary<int, decimal>>>(
            id => id == 1 ? Task.FromResult(new Dictionary<int, decimal> { [101] = 5m }) : pending.Task));
        Invoke("SetBranches", branches, 1);
        var picker = Field<ComboBox>("productCombo");
        var search = Field<TextBox>("search");
        var branch = Field<ComboBox>("branchCombo");
        var quantity = Field<NumericUpDown>("newQty");
        var reason = Field<TextBox>("reason");
        var save = Field<Button>("saveButton");
        var difference = dialogType.GetProperty("Difference", F)!;

        Check("D: stock adjustment lists both stocked and zero-stock products", picker.Items.Count == 2);
        search.Text = "unknown-sku";
        Check("D: no matching stock items clears selection and disables saving",
            picker.Items.Count == 0 && picker.SelectedItem is null && !save.Enabled);
        search.Text = "ssd-1";
        Check("D: SKU search finds zero-stock products", picker.Items.Count == 1 && picker.SelectedItem?.ToString()?.Contains("out of stock") == true);
        search.Text = "ryzen";
        Check("D: product name search loads branch quantity", picker.Items.Count == 1 && quantity.Value == 5m);
        quantity.Value = 10m;
        Check("D: an absolute stock change previews the difference", (decimal)difference.GetValue(form)! == 5m);
        Check("D: a quantity change needs a reason", Invoke("ValidateAdjustment")?.ToString()?.Contains("reason", StringComparison.OrdinalIgnoreCase) == true);
        reason.Text = "Cycle count";
        Check("D: explained adjustment is valid", Invoke("ValidateAdjustment") is null);
        branch.SelectedIndex = 1;
        Check("D: changing branches immediately clears stale quantities and disables saving", picker.Items.Count == 0 && !save.Enabled);
        pending.SetResult(new Dictionary<int, decimal> { [101] = 2m });
        Application.DoEvents();
        Check("D: selected SKU reloads with the new branch quantity", picker.Items.Count == 1 && quantity.Value == 2m);
    }

    private static void PlatformNavigationChecks()
    {
        using var login = new LoginForm();
        var platformType = typeof(OrderForm).Assembly.GetType("PrintConnect.WinForms.PlatformAdminForm")!;
        using (var platform = (Form)Activator.CreateInstance(platformType, BindingFlags.Instance | BindingFlags.NonPublic,
            null, [login], null)!)
        {
            _ = platform.Handle;
            var tabs = (TabControl)platformType.GetField("tabs", F)!.GetValue(platform)!;
            // Phase 9 adds Subscriptions and Terms & conditions after the Stage E tabs.
            Check("E/9: Super Admin window has Companies, administrators, audit, subscriptions and terms",
                tabs.TabPages.Cast<TabPage>().Select(page => page.Text).SequenceEqual(new[]
                    { "Companies", "Company administrators", "Audit log", "Subscriptions", "Terms & conditions" }));
        }
        var roleProperty = typeof(ApiClient).GetProperty("TenantRole")!;
        foreach (var role in new[] { "Admin", "Manager", "Staff" })
        {
            roleProperty.SetValue(null, role);
            using var dashboard = new DashboardForm(login);
            var buttons = (Dictionary<string, Button>)typeof(DashboardForm).GetField("navButtons", F)!.GetValue(dashboard)!;
            // Phase 9: Managers get Reports (not the Admin Dashboard); Team for Manager/Admin; Business Settings for Admin.
            Check($"E/9: {role} navigation matches role permissions", buttons.ContainsKey("Dashboard") == (role == "Admin") &&
                buttons.ContainsKey("Reports") == (role != "Staff") &&
                buttons.ContainsKey("Stock Transfers") == (role != "Staff") &&
                buttons.ContainsKey("Team") == (role != "Staff") &&
                buttons.ContainsKey("Business Settings") == (role == "Admin") &&
                buttons.ContainsKey("Leads & Follow-ups") && buttons.ContainsKey("Promotions") && buttons.ContainsKey("Customers") &&
                buttons.ContainsKey("Returns & Rejections") && !buttons.ContainsKey("Super Admin"));
        }
        Phase9ScreenChecks(roleProperty);
        ApiClient.Logout();
    }

    // Phase 9: the new screens construct without an API (data loads on Shown) and gate actions by role.
    // These are UI hints only; the LocalDB harness proves the API rejects the same actions.
    private static void Phase9ScreenChecks(PropertyInfo roleProperty)
    {
        var asm = typeof(OrderForm).Assembly;
        Form Make(string name) => (Form)Activator.CreateInstance(asm.GetType("PrintConnect.WinForms." + name)!, true)!;
        bool Enabled(Form form, string field) => ((Button)form.GetType().GetField(field, F)!.GetValue(form)!).Enabled;
        object? Value(Form form, string field) => form.GetType().GetField(field, F)!.GetValue(form);

        foreach (var role in new[] { "Admin", "Manager", "Staff" })
        {
            roleProperty.SetValue(null, role);
            bool manager = role != "Staff", admin = role == "Admin";

            using (var customers = new CustomersForm())
            {
                _ = customers.Handle;
                Check($"9: {role} Customers: New always on; Edit and Staff Access only for Manager/Admin",
                    Enabled(customers, "newButton") && Enabled(customers, "editButton") == manager && Enabled(customers, "accessButton") == manager);
            }
            using (var leads = Make("LeadsForm"))
            {
                _ = leads.Handle;
                Check($"9: {role} Leads: create/assign/reassign only for Manager/Admin; stage, schedule and complete for everyone",
                    Enabled(leads, "newLeadButton") == manager && Enabled(leads, "editLeadButton") == manager && Enabled(leads, "editFollowUpButton") == manager &&
                    Enabled(leads, "stageButton") && Enabled(leads, "newFollowUpButton") && Enabled(leads, "progressButton"));
            }
            using (var promotions = Make("PromotionsForm"))
            {
                _ = promotions.Handle;
                Check($"9: {role} Promotions: manage for Manager/Admin; retention workflow only for Admin",
                    Enabled(promotions, "newButton") == manager && Enabled(promotions, "activateButton") == manager &&
                    (Value(promotions, "outreachButton") is not null) == admin && (Value(promotions, "retentionGrid") is not null) == admin);
            }
            if (manager)
                using (var team = Make("TeamForm"))
                {
                    _ = team.Handle;
                    Check($"9: {role} Team: add enabled; role/deactivate wait for a manageable selection",
                        Enabled(team, "addButton") && !Enabled(team, "roleButton") && !Enabled(team, "statusButton"));
                }
            if (admin)
                using (var settings = Make("BusinessSettingsForm"))
                {
                    _ = settings.Handle;
                    Check("9: Admin Business Settings: edit and terms review enabled", Enabled(settings, "editButton") && Enabled(settings, "termsButton"));
                }
            if (manager)
                using (var reports = new ReportsForm())
                {
                    _ = reports.Handle;
                    var types = ((ComboBox)typeof(ReportsForm).GetField("reportType", F)!.GetValue(reports)!).Items.Cast<object>().Select(o => o.ToString()).ToList();
                    Check($"9: {role} Reports: Staff Performance only for Admin", types.Contains("Staff Performance") == admin && types.Contains("Sales"));
                }
        }
        roleProperty.SetValue(null, "");
    }
}
