using System.Data;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PrintConnect.infrastructure.Data;
using PrintConnect.WinForms;

// Opens the real Phase 9 WinForms screens for each role against disposable SQL Server LocalDB data.
// Accounts are generated per run and never printed. Databases are dropped at the end.
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 3 || !File.Exists(args[0]) || !Directory.Exists(args[1]))
        {
            Console.Error.WriteLine("Pass the built Printcconnect.api.dll, an existing directory for disposable databases, and a screenshot directory.");
            return 2;
        }
        Application.EnableVisualStyles();
        // Surface UI-thread exceptions from async click handlers instead of the default crash dialog.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => LiveRun.UiErrors.Add($"{e.Exception.GetType().Name}: {e.Exception.Message} @ " +
            e.Exception.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("PrintConnect"))?.Trim());
        var run = new LiveRun(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
        var code = 1;
        using var driver = new Form { ShowInTaskbar = false, Opacity = 0, Size = new Size(1, 1), StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000) };
        driver.Load += async (_, _) =>
        {
            try { code = await run.RunAsync(); }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException { InnerException: { } e } ? e : ex;
                run.PrintResults();   // show what passed/failed before the abort
                Console.Error.WriteLine($"FAIL {inner.GetType().Name}: {inner.Message}");
                Console.Error.WriteLine(inner.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("PrintConnect") || l.Contains("LiveRun"))?.Trim());
                code = 1;
            }
            finally { await run.DisposeAsync(); driver.Close(); }
        };
        Application.Run(driver);
        return code;
    }
}

internal sealed partial class LiveRun(string apiDll, string dataParent, string shots) : IAsyncDisposable
{
    private const string Server = @"(localdb)\MSSQLLocalDB";
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly string suffix = Guid.NewGuid().ToString("N")[..12];
    private readonly List<string> created = [];
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly List<(bool Ok, string Name, string Detail)> results = [];
    private string Master => $"PcStoreUi_{suffix}_Master";
    private string Tenant => $"PcStoreUi_{suffix}_Tenant";
    private string DataPath => Path.Combine(dataParent, $"PcStoreUi_{suffix}");
    private Process? api;
    private int company;

    public async Task<int> RunAsync()
    {
        Directory.CreateDirectory(DataPath);
        Directory.CreateDirectory(shots);
        await CreateDatabaseAsync(Master);
        await CreateDatabaseAsync(Tenant);
        await using (var db = new MasterCrmDbContext(new DbContextOptionsBuilder<MasterCrmDbContext>().UseSqlServer(Connection(Master)).Options))
            await db.Database.MigrateAsync();
        await using (var db = new TenantCrmDbContext(new DbContextOptionsBuilder<TenantCrmDbContext>().UseSqlServer(Connection(Tenant)).Options))
            await db.Database.MigrateAsync();
        Console.WriteLine("Disposable LocalDB databases migrated (master + tenant).");

        var rootAccount = NewAccount();
        await ProvisionSuperAdminAsync(rootAccount);
        await StartApiAsync();
        var seed = await SeedAsync(rootAccount);
        Console.WriteLine("Seeded test company through the API (generated accounts only).");

        ApiClient.Http.BaseAddress = http.BaseAddress;   // the desktop client talks to the isolated API
        // Closing a dashboard closes its login window (app behaviour), so each tour gets its own.
        await SignInTourAsync(seed);                                                     // Phase 10
        using (var login = new LoginForm()) await StaffTourAsync(login, seed);
        using (var login = new LoginForm()) await ManagerTourAsync(login, seed);
        using (var login = new LoginForm()) await AdminTourAsync(login, seed);
        using (var login = new LoginForm()) await SuperAdminTourAsync(login, seed);
        using (var login = new LoginForm()) await ComplaintsTourAsync(login, seed);      // Phase 10
        using (var login = new LoginForm()) await InventoryTourAsync(login, seed);       // Phase 10

        PrintResults();
        Console.WriteLine($"Screenshots: {shots}");
        return results.Any(r => !r.Ok) ? 1 : 0;
    }

    internal static readonly List<string> UiErrors = new();

    internal void PrintResults()
    {
        foreach (var error in UiErrors) Console.WriteLine("UI-THREAD EXCEPTION  " + error);
        Check("No unhandled UI-thread exceptions during the tours", UiErrors.Count == 0, string.Join(" | ", UiErrors));
        foreach (var (ok, name, detail) in results)
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(ok || detail.Length == 0 ? "" : "  -> " + detail)}");
        var failed = results.Count(r => !r.Ok);
        Console.WriteLine($"TOTAL: {results.Count}  PASSED: {results.Count - failed}  FAILED: {failed}");
    }

    // ---------------- Seed data (through the API, as each role) ----------------

    private sealed record Seed(Session Super, Session Admin, Session Manager, Session StaffA, Session StaffB,
        int TotalCustomers, int StaffAVisibleCustomers, int TotalLeads, int Products)
    {
        public Account AdminAccount { get; init; } = null!;   // used only to type into the real sign-in form
    }

    private async Task<Seed> SeedAsync(Account rootAccount)
    {
        var super = await SignInAsync(rootAccount);
        company = (await PostAsync(super, "platform/companies", new
        {
            company = new { companyCode = "UITEST", companyName = "UI Test PC Store" },
            companyDb = new { serverName = Server, databaseName = Tenant }
        })).GetProperty("companyId").GetInt32();
        var p = $"tenant/{company}/";
        var adminAccount = NewAccount();
        await PostAsync(super, $"platform/companies/{company}/admins", new { adminAccount.Email, displayName = "Andrea Admin", adminAccount.Password });
        var admin = await SignInAsync(adminAccount);
        Account managerAccount = NewAccount(), staffAAccount = NewAccount(), staffBAccount = NewAccount();
        await PostAsync(admin, p + "team", new { managerAccount.Email, displayName = "Marco Manager", managerAccount.Password, role = "Manager" });
        var manager = await SignInAsync(managerAccount);
        var staffAId = (await PostAsync(manager, p + "team", new { staffAAccount.Email, displayName = "Ana Staff", staffAAccount.Password, role = "Staff" })).GetProperty("userId").GetString()!;
        var staffBId = (await PostAsync(manager, p + "team", new { staffBAccount.Email, displayName = "Ben Staff", staffBAccount.Password, role = "Staff" })).GetProperty("userId").GetString()!;
        var staffA = await SignInAsync(staffAAccount);
        var staffB = await SignInAsync(staffBAccount);

        var products = new[] { ("GPU-RTX4060", "RTX 4060 8GB", 18999m), ("CPU-R5-5600G", "Ryzen 5 5600G", 7999m), ("SSD-NVME-1TB", "NVMe SSD 1TB", 4500m) };
        var productIds = new List<int>();
        foreach (var (code, name, price) in products)
        {
            var id = (await PostAsync(manager, p + "products", new { productCode = code, productName = name, unitPrice = price, isActive = true })).GetProperty("productId").GetInt32();
            await SendAsync(manager, HttpMethod.Put, p + $"inventory/{id}?branchId=1", new { quantityOnHand = 25m, reorderLevel = 3m, expectedQuantity = 0m, reason = "Opening count" });
            productIds.Add(id);
        }
        // Phase 10 Stock watch data: a North branch, a low-stock PSU and a case that is out at Main but held at North.
        var north = (await PostAsync(admin, p + "branches", new { branchCode = "NORTH", branchName = "North Branch", address = "Davao City North" })).GetProperty("branchId").GetInt32();
        var psu = (await PostAsync(manager, p + "products", new { productCode = "PSU-650W", productName = "Corsair CX650 650W", unitPrice = 3290m, isActive = true })).GetProperty("productId").GetInt32();
        await SendAsync(manager, HttpMethod.Put, p + $"inventory/{psu}?branchId=1", new { quantityOnHand = 2m, reorderLevel = 3m, expectedQuantity = 0m, reason = "Opening count" });
        var pcCase = (await PostAsync(manager, p + "products", new { productCode = "CASE-MATX", productName = "Cooler Master Q300L", unitPrice = 2450m, isActive = true })).GetProperty("productId").GetInt32();
        await SendAsync(manager, HttpMethod.Put, p + $"inventory/{pcCase}?branchId={north}", new { quantityOnHand = 5m, reorderLevel = 2m, expectedQuantity = 0m, reason = "Opening count" });

        async Task<int> Customer(Session who, string name, string email, string phone) =>
            (await PostAsync(who, p + "customers", new { customerName = name, emailAddress = email, phoneNumber = phone, address = "Davao City" })).GetProperty("customerId").GetInt32();
        var maria = await Customer(manager, "Maria Santos", "maria@example.invalid", "0917-111-0001");
        var jose = await Customer(manager, "Jose Reyes", "jose@example.invalid", "0917-111-0002");
        var liza = await Customer(manager, "Liza Cruz", "liza@example.invalid", "0917-111-0003");
        var walkIn = await Customer(staffA, "Walk-in: Paolo Lim", "", "0917-111-0004");
        await PostAsync(manager, p + $"customers/{maria}/assignments", new { userId = staffAId });
        async Task Sell(Session who, int customerId, int productIndex) => await PostAsync(who, p + "orders",
            new { customerId, branchId = 1, clientRequestId = Guid.NewGuid(), items = new[] { new { productId = productIds[productIndex], quantity = 1 } } });
        await Sell(staffA, maria, 0);
        await Sell(staffA, maria, 2);
        await Sell(manager, jose, 1);
        await Sell(staffA, walkIn, 2);

        var leadLiza = (await PostAsync(manager, p + "leads", new { customerId = liza, interest = "Gaming PC build under ₱60,000", estimatedValue = 58000m, source = "Facebook", assignedToUserId = staffAId, stage = "Qualified" })).GetProperty("leadId").GetInt32();
        await PostAsync(manager, p + "leads", new { contactName = "Carlo (walk-in)", interest = "Laptop for school", estimatedValue = 35000m, source = "Walk-in", assignedToUserId = staffBId });
        var due = DateTime.UtcNow.AddDays(1);
        await PostAsync(manager, p + "follow-ups", new { subject = "Send build quotation to Liza", dueAt = due, leadId = leadLiza, assignedToUserId = staffAId });
        await PostAsync(manager, p + "follow-ups", new { subject = "Laptop options for Carlo", dueAt = due, assignedToUserId = staffBId });
        var done = (await PostAsync(staffA, p + "follow-ups", new { subject = "Confirm Maria's SSD install", dueAt = DateTime.UtcNow.AddHours(-2), customerId = maria })).GetProperty("followUpId").GetInt32();
        await PostAsync(staffA, p + $"follow-ups/{done}/progress", new { status = "Completed", outcome = "Installed; customer satisfied" });

        // Phase 10: customer feedback with and without star ratings, and complaints to review.
        foreach (var stars in new int?[] { 5, 4, null })
            await PostAsync(staffA, p + "inquiries", new { customerName = "Maria Santos", emailAddress = "maria@example.invalid", subject = "Store visit",
                message = "Quick, friendly service.", type = "Feedback", rating = stars });
        await PostAsync(staffA, p + "complaints", new { customerName = "Jose Reyes", emailAddress = "jose@example.invalid",
            subject = "Laptop arrived with a scratched lid", message = "The lid has a 3 cm scratch.\nCustomer asks for a replacement unit." });
        await PostAsync(staffA, p + "complaints", new { customerName = "Liza Cruz", emailAddress = "liza@example.invalid",
            subject = "Delivery was two days late", message = "Promised Monday, arrived Wednesday." });

        var today = DateTime.UtcNow.Date;
        await PostAsync(manager, p + "promotions", new { promotionCode = "BUNDLE-DEC", name = "Holiday Gaming Bundle", promotionType = "PcBundle", description = "Ryzen 5 + RTX 4060 + 1TB NVMe", startDate = today, endDate = today.AddDays(30), status = "Active" });
        var checkup = (await PostAsync(manager, p + "promotions", new { promotionCode = "CHECKUP-RC", name = "Free PC check-up for repeat clients", promotionType = "FreeCheckupRepeatClient", startDate = today, endDate = today.AddDays(60), status = "Active" })).GetProperty("promotionId").GetInt32();
        await PostAsync(manager, p + "promotions", new { promotionCode = "STUDENT-10", name = "Student discount", promotionType = "StudentDiscount", discountPercent = 10m, startDate = today, endDate = today.AddDays(90), status = "Active" });
        await PostAsync(manager, p + "promotions", new { promotionCode = "SEASON-500", name = "Christmas sale", promotionType = "SeasonalSale", discountAmount = 500m, startDate = today, endDate = today.AddDays(25), status = "Draft" });
        await PostAsync(admin, p + "retention/campaigns", new { customerIds = new[] { maria }, assignedToUserId = staffAId, dueAt = due.AddDays(1), promotionId = checkup });
        await SendAsync(admin, HttpMethod.Put, p + "settings", new { values = new Dictionary<string, string> { ["StoreDisplayName"] = "UI Test PC Store", ["PrivacyNotice"] = "Customer data is used only for store service and warranty." } });

        var starter = (await PostAsync(super, "platform/plans", new { planCode = "STARTER", planName = "Starter", monthlyPrice = 999m, maxUsers = 5, maxBranches = 1 })).GetProperty("planId").GetInt32();
        await PostAsync(super, "platform/plans", new { planCode = "GROWTH", planName = "Growth", monthlyPrice = 2499m, maxUsers = 25, maxBranches = 5 });
        await SendAsync(super, HttpMethod.Put, $"platform/companies/{company}/subscription", new { planId = starter, status = "Active", startDate = today, endDate = today.AddMonths(12) });
        var terms = (await PostAsync(super, "platform/terms", new { versionLabel = "2026.1", title = "PC Store CRM Terms of Service", content = "1. Use the platform lawfully.\n2. Keep customer data private." })).GetProperty("termsVersionId").GetInt32();
        await PostAsync(super, $"platform/terms/{terms}/publish", new { });

        // Staff A may see: Maria (assigned), Liza (via lead), the walk-in they registered. Not Jose.
        return new Seed(super, admin, manager, staffA, staffB, TotalCustomers: 4, StaffAVisibleCustomers: 3, TotalLeads: 2, Products: products.Length)
        { AdminAccount = adminAccount };
    }

    // ---------------- Role tours (real forms, real API, real SQL Server) ----------------

    private async Task StaffTourAsync(LoginForm login, Seed seed)
    {
        using var dashboard = await OpenDashboardAsync(login, seed.StaffA);
        var nav = NavButtons(dashboard);
        Check("Staff UI: no Dashboard, Reports, Team or Business Settings in the sidebar",
            !nav.Contains("Dashboard") && !nav.Contains("Reports") && !nav.Contains("Team") && !nav.Contains("Business Settings") && nav.Contains("Leads & Follow-ups"));

        var customers = await VisitAsync(dashboard, "Customers", "staff_customers");
        var grid = Grids(customers).First();
        Check("Staff UI: Customers shows only authorized customers", grid.Rows.Count == seed.StaffAVisibleCustomers, $"rows={grid.Rows.Count}");
        Check("Staff UI: Customers hides unassigned customer Jose", !CellTexts(grid).Any(t => t.Contains("Jose")));
        Check("Staff UI: Edit and Staff Access disabled, New Customer enabled",
            Btn(customers, "newButton").Enabled && !Btn(customers, "editButton").Enabled && !Btn(customers, "accessButton").Enabled);

        var inquiries = await VisitAsync(dashboard, "Customer Inquiries", "staff_inquiries");
        var inquiryGrid = Field<DataGridView>(inquiries, "recentGrid");
        var ratings = inquiryGrid.Rows.Cast<DataGridViewRow>()
            .Select(row => row.Cells["Rating"].Value?.ToString() ?? "").ToArray();
        Check("Staff UI: rated and unrated feedback load together",
            ratings.Length == 3 && ratings.Count(rating => rating.Length == 0) == 1 &&
            ratings.Count(rating => rating.Count(star => star == '\u2605') == 4) == 1 &&
            ratings.Count(rating => rating.Count(star => star == '\u2605') == 5) == 1);

        var leads = await VisitAsync(dashboard, "Leads & Follow-ups", "staff_leads");
        var leadGrid = Field<DataGridView>(leads, "leadGrid");
        var followGrid = Field<DataGridView>(leads, "followUpGrid");
        Check("Staff UI: Leads shows only the lead assigned to Ana", leadGrid.Rows.Count == 1 && CellTexts(leadGrid).Any(t => t.Contains("Liza")), $"rows={leadGrid.Rows.Count}");
        Check("Staff UI: Follow-ups shows only Ana's follow-ups (incl. retention outreach)",
            followGrid.Rows.Count == 3 && !CellTexts(followGrid).Any(t => t.Contains("Carlo")) && CellTexts(followGrid).Any(t => t == "Retention"), $"rows={followGrid.Rows.Count}");
        Check("Staff UI: New Lead / Edit disabled; Update Stage and scheduling enabled",
            !Btn(leads, "newLeadButton").Enabled && Btn(leads, "stageButton").Enabled && Btn(leads, "newFollowUpButton").Enabled);

        var orders = await VisitAsync(dashboard, "Sales Orders", "staff_sales_orders");
        var picker = Field<ComboBox>(orders, "customerPicker");
        Check("Staff UI: Sales Orders customer picker lists only authorized customers", picker.Items.Count == seed.StaffAVisibleCustomers, $"items={picker.Items.Count}");
        var salesGrid = Field<DataGridView>(orders, "salesGrid");
        int salesWidth = salesGrid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).Sum(c => c.Width);
        Check("Sales Orders: Amount column visible and no column cut off", salesGrid.Columns["Amount (PHP)"]!.Visible && salesWidth <= salesGrid.ClientSize.Width + 1,
            $"columns={salesWidth}px grid={salesGrid.ClientSize.Width}px");

        var promotions = await VisitAsync(dashboard, "Promotions", "staff_promotions");
        Check("Staff UI: Promotions are visible read-only", Grids(promotions).First().Rows.Count == 4 && !Btn(promotions, "newButton").Enabled);
        dashboard.Close();
    }

    private async Task ManagerTourAsync(LoginForm login, Seed seed)
    {
        using var dashboard = await OpenDashboardAsync(login, seed.Manager);
        var nav = NavButtons(dashboard);
        Check("Manager UI: Reports and Team available; Dashboard and Business Settings stay Admin-only",
            nav.Contains("Reports") && nav.Contains("Team") && !nav.Contains("Dashboard") && !nav.Contains("Business Settings"));
        var customers = await VisitAsync(dashboard, "Customers", "manager_customers");
        var grid = Grids(customers).First();
        Check("Manager UI: Customers shows every customer with Staff access column", grid.Rows.Count == seed.TotalCustomers &&
            CellTexts(grid).Any(t => t.Contains("Ana Staff")), $"rows={grid.Rows.Count}");
        Check("Manager UI: Edit and Staff Access enabled", Btn(customers, "editButton").Enabled && Btn(customers, "accessButton").Enabled);

        var leads = await VisitAsync(dashboard, "Leads & Follow-ups", "manager_leads");
        Check("Manager UI: Leads shows the whole pipeline", Field<DataGridView>(leads, "leadGrid").Rows.Count == seed.TotalLeads);
        var team = await VisitAsync(dashboard, "Team", "manager_team");
        var teamGrid = Grids(team).First();
        Check("Manager UI: Team lists the company's 4 members", teamGrid.Rows.Count == 4, $"rows={teamGrid.Rows.Count}");
        Check("Manager UI: Change Role is Admin-only", !Btn(team, "roleButton").Enabled);
        Check("Manager UI: the selected Staff member can be renamed or deactivated",
            Btn(team, "renameButton").Enabled && Btn(team, "statusButton").Enabled && CellTexts(teamGrid).First() == "Ana Staff");

        var reports = await VisitAsync(dashboard, "Reports", "manager_reports", settleMs: 3500);
        var kpis = Field<Dictionary<string, Label>>(reports, "kpis");
        Check("Manager UI: Reports load own-company KPIs", kpis["customers"].Text == seed.TotalCustomers.ToString() && kpis["orders"].Text == "4",
            $"customers={kpis["customers"].Text} orders={kpis["orders"].Text}");
        var types = Field<ComboBox>(reports, "reportType").Items.Cast<object>().Select(o => o.ToString()).ToList();
        Check("Manager UI: Staff Performance report not offered to Managers", !types.Contains("Staff Performance"));
        dashboard.Close();
    }

    private async Task AdminTourAsync(LoginForm login, Seed seed)
    {
        using var dashboard = await OpenDashboardAsync(login, seed.Admin);
        await Task.Delay(3000);
        Shot(dashboard, "admin_dashboard");
        var values = Field<Dictionary<string, Label>>(dashboard, "values");
        Check("Admin UI: business dashboard still loads", values["customers"].Text == seed.TotalCustomers.ToString(), $"customers={values["customers"].Text}");
        var ratingNote = Field<Label>(dashboard, "ratingDetail");
        Check("Admin UI: company rating = average of given ratings (5 and 4; unrated feedback ignored)",
            values["rating"].Text == "4.5 / 5" && ratingNote.Text.Contains("average of 2 customer ratings") && ratingNote.Height > 0 &&
            ratingNote.Bottom <= ratingNote.Parent!.ClientSize.Height, $"{values["rating"].Text} | {ratingNote.Text} | h={ratingNote.Height}");

        var reports = await VisitAsync(dashboard, "Reports", "admin_reports", settleMs: 3000);
        var reportType = Field<ComboBox>(reports, "reportType");
        reportType.SelectedItem = "Staff Performance";
        await Task.Delay(2500);
        Shot(dashboard, "admin_staff_performance");
        var perf = Field<DataGridView>(reports, "grid");
        var perfText = CellTexts(perf).ToList();
        Check("Admin UI: Staff Performance lists team members with recorded activity",
            perf.Rows.Count == 4 && perfText.Contains("Ana Staff") && perfText.Contains("Ben Staff"), $"rows={perf.Rows.Count}");

        var promotions = await VisitAsync(dashboard, "Promotions", "admin_promotions_retention", settleMs: 3000);
        var retention = Field<DataGridView>(promotions, "retentionGrid");
        Check("Admin UI: retention shows the repeat client with open outreach",
            retention.Rows.Count == 1 && CellTexts(retention).Contains("Maria Santos") && CellTexts(retention).Contains("Yes"), $"rows={retention.Rows.Count}");

        var settings = await VisitAsync(dashboard, "Business Settings", "admin_business_settings", settleMs: 2500);
        var settingsGrid = Grids(settings).First();
        var termsLabel = Field<Label>(settings, "termsStatus");
        Check("Admin UI: Business Settings lists every setting with the saved store name",
            settingsGrid.Rows.Count == 11 && CellTexts(settingsGrid).Contains("UI Test PC Store"), $"rows={settingsGrid.Rows.Count}");
        Check("Admin UI: published terms await acceptance", termsLabel.Text.Contains("2026.1") && termsLabel.Text.Contains("Not yet accepted"), termsLabel.Text);
        var team = await VisitAsync(dashboard, "Team", "admin_team");
        Check("Admin UI: Team page available to Admin", Grids(team).First().Rows.Count == 4);
        dashboard.Close();
    }

    private async Task SuperAdminTourAsync(LoginForm login, Seed seed)
    {
        Authorize(seed.Super);
        await ApiClient.LoadSessionAsync();
        var type = typeof(DashboardForm).Assembly.GetType("PrintConnect.WinForms.PlatformAdminForm")!;
        using var platform = (Form)Activator.CreateInstance(type, F, null, [login], null)!;
        PlaceOffScreen(platform);
        platform.Show();
        var companies = Field<DataGridView>(platform, "companies");
        await WaitForAsync(() => companies.Rows.Count > 0);
        var tabs = Field<TabControl>(platform, "tabs");
        tabs.SelectedIndex = 3;
        var subscriptions = Field<DataGridView>(platform, "subscriptions");
        await WaitForAsync(() => subscriptions.Rows.Count > 0);
        await Task.Delay(500);
        Shot(platform, "superadmin_subscriptions");
        Check("Super Admin UI: Subscriptions tab shows the company's Starter plan",
            subscriptions.Rows.Count == 1 && CellTexts(subscriptions).Contains("Starter") && CellTexts(subscriptions).Contains("Active"));
        tabs.SelectedIndex = 4;
        var terms = Field<DataGridView>(platform, "terms");
        await WaitForAsync(() => terms.Rows.Count > 0);
        await Task.Delay(500);
        Shot(platform, "superadmin_terms");
        Check("Super Admin UI: Terms tab shows the published version", terms.Rows.Count == 1 && CellTexts(terms).Contains("Published"));
        Check("Super Admin UI: platform window shows no tenant operational data",
            !CellTexts(companies).Concat(CellTexts(subscriptions)).Any(t => t.Contains("Maria") || t.Contains("RTX")));
        await SuperAdminDesignChecksAsync(platform);   // Phase 10
        platform.Close();
    }

    // ---------------- UI helpers ----------------

    private async Task<DashboardForm> OpenDashboardAsync(LoginForm login, Session session)
    {
        Authorize(session);
        await ApiClient.LoadSessionAsync();
        var dashboard = new DashboardForm(login) { WindowState = FormWindowState.Normal };
        PlaceOffScreen(dashboard);
        dashboard.Show();
        await Task.Delay(800);
        return dashboard;
    }

    // Real windows, but placed beyond the visible desktop so clicks/keys from someone using the computer
    // cannot change pages mid-check (screenshots use DrawToBitmap, which works off-screen). Dialogs centre on
    // their parent, so they open off-screen too.
    internal static void PlaceOffScreen(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(SystemInformation.VirtualScreen.Right + 200, SystemInformation.VirtualScreen.Top + 40);
    }

    private static void Authorize(Session session) =>
        ApiClient.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.Bearer);

    private async Task<Form> VisitAsync(DashboardForm dashboard, string section, string shot, int settleMs = 1500)
    {
        typeof(DashboardForm).GetMethod("NavigateTo", F)!.Invoke(dashboard, [section]);
        await WaitForAsync(() => Field<Form?>(dashboard, "activePage") is { } page && page.Text.Contains(section.Split(' ')[0], StringComparison.OrdinalIgnoreCase));
        await Task.Delay(settleMs);
        Shot(dashboard, shot);
        var active = Field<Form>(dashboard, "activePage");
        Console.WriteLine($"  visited {section} as {ApiClient.TenantRole}: {active.GetType().Name}");
        // The windows are real and visible; if anything else switched pages meanwhile, stop rather than misreport.
        if (!active.Text.Contains(section.Split(' ')[0], StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Expected the {section} page but {active.GetType().Name} is open. Avoid using the desktop while the check runs.");
        return active;
    }

    private void Shot(Form form, string name)
    {
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
        bitmap.Save(Path.Combine(shots, name + ".png"), ImageFormat.Png);
    }

    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 10000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.ElapsedMilliseconds < timeoutMs) await Task.Delay(100);
    }

    private static T Field<T>(object owner, string name)
    {
        for (var type = owner.GetType(); type is not null; type = type.BaseType)
            if (type.GetField(name, F) is { } field) return (T)field.GetValue(owner)!;
        throw new MissingFieldException(owner.GetType().Name, name);
    }

    private static Button Btn(Form form, string name) => Field<Button>(form, name);
    private static HashSet<string> NavButtons(DashboardForm dashboard) => Field<Dictionary<string, Button>>(dashboard, "navButtons").Keys.ToHashSet();

    private static IEnumerable<DataGridView> Grids(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (child is DataGridView grid) yield return grid;
            foreach (var nested in Grids(child)) yield return nested;
        }
    }

    private static IEnumerable<string> CellTexts(DataGridView grid) =>
        grid.Rows.Cast<DataGridViewRow>().SelectMany(r => r.Cells.Cast<DataGridViewCell>()).Select(c => c.FormattedValue?.ToString() ?? "");

    private void Check(string name, bool ok, string detail = "") => results.Add((ok, name, detail));

    // ---------------- API + database fixture (same approach as StageE_LocalDbCheck) ----------------

    private async Task<JsonElement> PostAsync(Session session, string path, object body) => await SendAsync(session, HttpMethod.Post, path, body);

    private async Task<JsonElement> SendAsync(Session session, HttpMethod method, string path, object body)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Bearer);
        using var response = await http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Seeding step {method} {path.Split('?')[0]} failed with HTTP {(int)response.StatusCode}.");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    private async Task<Session> SignInAsync(Account account)
    {
        using var response = await http.PostAsJsonAsync("login?useCookies=false", account);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Generated test account could not sign in (HTTP {(int)response.StatusCode}).");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return new Session(doc.RootElement.GetProperty("accessToken").GetString()!);
    }

    private static Account NewAccount() =>
        new($"ui-{Guid.NewGuid():N}@example.invalid", "Ui!7" + Convert.ToHexString(RandomNumberGenerator.GetBytes(18)));

    private ProcessStartInfo ApiProcess()
    {
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(apiDll)! };
        info.ArgumentList.Add(apiDll);
        info.Environment["ConnectionStrings__MasterCrm"] = Connection(Master);
        return info;
    }

    private async Task ProvisionSuperAdminAsync(Account account)
    {
        var info = ApiProcess();
        info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.Environment["PCSTORE_PROVISION_PASSWORD"] = account.Password;
        foreach (var argument in new[] { "provision", "create-super-admin", "--email", account.Email }) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var drain = Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        await process.WaitForExitAsync();
        await drain;
        if (process.ExitCode != 0) throw new InvalidOperationException("Super Admin provisioning failed.");
    }

    private async Task StartApiAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        http.BaseAddress = new Uri($"http://127.0.0.1:{port}/");
        var info = ApiProcess();
        info.Environment["ASPNETCORE_URLS"] = http.BaseAddress.ToString();
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        info.Environment["Logging__LogLevel__Default"] = "Critical";
        api = Process.Start(info);
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(20) && api is { HasExited: false })
        {
            try { using var r = await http.GetAsync(""); if (r.IsSuccessStatusCode) return; } catch (HttpRequestException) { }
            await Task.Delay(150);
        }
        throw new InvalidOperationException("The isolated test API could not start.");
    }

    private static string Connection(string database) => new SqlConnectionStringBuilder
    {
        DataSource = Server, InitialCatalog = database, IntegratedSecurity = true, TrustServerCertificate = true
    }.ConnectionString;

    private async Task CreateDatabaseAsync(string database)
    {
        string FileName(string file) => Path.Combine(DataPath, file).Replace("'", "''", StringComparison.Ordinal);
        await ExecuteMasterAsync($"CREATE DATABASE [{database}] ON PRIMARY (NAME=N'{database}', FILENAME=N'{FileName(database + ".mdf")}') " +
            $"LOG ON (NAME=N'{database}_log', FILENAME=N'{FileName(database + ".ldf")}')");
        created.Add(database);
    }

    private static async Task ExecuteMasterAsync(string sql)
    {
        await using var connection = new SqlConnection(Connection("master"));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        ApiClient.Logout();
        if (api is { HasExited: false }) { api.Kill(entireProcessTree: true); await api.WaitForExitAsync(); }
        api?.Dispose();
        http.Dispose();
        SqlConnection.ClearAllPools();
        foreach (var database in created)
            await ExecuteMasterAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
        if (Directory.Exists(DataPath) && !Directory.EnumerateFileSystemEntries(DataPath).Any()) Directory.Delete(DataPath);
    }

    private sealed record Account(string Email, string Password);
    private sealed record Session(string Bearer);
}
