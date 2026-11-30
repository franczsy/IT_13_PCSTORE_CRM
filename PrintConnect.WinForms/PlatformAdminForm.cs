using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using static PrintConnect.WinForms.Phase8Ui;

namespace PrintConnect.WinForms;

internal sealed class PlatformAdminForm : Form
{
    private readonly LoginForm login;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private readonly DataGridView companies;
    private readonly DataGridView admins;
    private readonly DataGridView audit;
    private readonly Label companyState;
    private readonly Label adminState;
    private readonly Label auditState;
    private readonly ComboBox adminCompany = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 265 };
    private readonly ComboBox auditCompany = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 265 };
    private readonly Label message = new() { AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(0, 8, 0, 0) };
    private readonly Button addCompany = CrmTheme.Button("Register company", true);
    private readonly Button renameCompany = CrmTheme.Button("Rename");
    private readonly Button companyStatus = CrmTheme.Button("Suspend");
    private readonly Button addAdmin = CrmTheme.Button("Add administrator", true);
    private readonly Button adminStatus = CrmTheme.Button("Deactivate");
    private readonly Button refresh = CrmTheme.Button("Refresh");
    // Phase 9: subscriptions and terms and conditions.
    private readonly DataGridView subscriptions;
    private readonly DataGridView terms;
    private readonly Label subscriptionState;
    private readonly Label termsState;
    // Phase 10: plans have their own card (separate from company subscription changes).
    private readonly DataGridView plansGrid;
    private readonly Label plansState;
    private readonly Button addPlan = CrmTheme.Button("New plan", true);
    private readonly Button editPlan = CrmTheme.Button("Edit plan");
    // Phase 10: app-style navigation rail instead of the default tab strip (tabs keep hosting the five sections).
    private readonly Panel rail = new() { Dock = DockStyle.Left, BackColor = CrmTheme.Sidebar };
    private readonly List<NavButton> railButtons = new();
    private readonly Panel tabHost = new() { Dock = DockStyle.Fill, BackColor = CrmTheme.Background };
    private readonly Button changeSubscription = CrmTheme.Button("Change subscription", true);
    private readonly Button addTerms = CrmTheme.Button("New version", true);
    private readonly Button editTerms = CrmTheme.Button("Edit draft");
    private readonly Button publishTerms = CrmTheme.Button("Publish");
    private readonly Button viewAcceptances = CrmTheme.Button("Acceptances");
    private PlanRow[] plans = [];
    private bool busy;
    private bool loggingOut;

    internal PlatformAdminForm(LoginForm loginForm)
    {
        login = loginForm;
        Text = "PC Store CRM | Super Admin";
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = CrmTheme.Background;
        Font = new Font("Segoe UI", 10);
        var area = Screen.FromControl(login).WorkingArea;
        Size = new Size(Math.Min(1260, area.Width), Math.Min(840, area.Height));
        // Phase 10: rail + two subscription cards need a little more room than the old tab layout.
        MinimumSize = new Size(Math.Min(900, area.Width), Math.Min(620, area.Height));

        int S(int v) => CrmTheme.Px(this, v);
        var main = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(22), S(16), S(22), S(12)), BackColor = CrmTheme.Background };
        var header = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(78), ColumnCount = 2, BackColor = CrmTheme.Background };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var titles = PageHeader(this, "Super Admin", "Companies, administrator accounts, subscriptions and terms. No store operational data is shown here.");
        titles.Dock = DockStyle.Fill;
        titles.Margin = Padding.Empty;
        refresh.Text = "↻  Refresh";
        refresh.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        refresh.Margin = new Padding(0, S(6), 0, 0);
        header.Controls.Add(titles, 0, 0);
        header.Controls.Add(refresh, 1, 0);
        var logout = new NavButton { Text = "Sign out", Glyph = "" };

        CrmTheme.StyleDropDown(adminCompany, "Choose a company");
        CrmTheme.StyleDropDown(auditCompany, "Filter by company");
        adminCompany.Margin = auditCompany.Margin = new Padding(5, 9, 8, 4);

        (companies, companyState) = AddTab("Companies", "Registered companies",
            [addCompany, renameCompany, companyStatus], "Code", "Company", "Status", "Database mapping", "Members");
        (admins, adminState) = AddTab("Company administrators", "Company administrators",
            [adminCompany, addAdmin, adminStatus], "Name", "Email", "Status", "Created", "Deactivated");
        (audit, auditState) = AddTab("Audit log", "Latest platform activity",
            [auditCompany], "Time", "Action", "Company", "Actor", "Result", "Details");
        (plansGrid, plansState, subscriptions, subscriptionState) = AddSubscriptionsTab();
        (terms, termsState) = AddTab("Terms & conditions", "Terms and conditions versions",
            [addTerms, editTerms, publishTerms, viewAcceptances], "Version", "Title", "Status", "Published", "Accepted by");

        StatusPills(companies, "Status", s => s == "Active" ? CrmTheme.Success : CrmTheme.Danger);
        StatusPills(admins, "Status", s => s == "Active" ? CrmTheme.Success : CrmTheme.Muted);
        StatusPills(subscriptions, "Status", s => s switch { "Active" => CrmTheme.Success, "Trial" => CrmTheme.Secondary, "PastDue" => CrmTheme.Warning, "None" => CrmTheme.Muted, _ => CrmTheme.Danger });
        StatusPills(terms, "Status", s => s switch { "Published" => CrmTheme.Success, "Draft" => CrmTheme.Warning, _ => CrmTheme.Muted });
        StatusPills(plansGrid, "Availability", s => s == "Available" ? CrmTheme.Success : CrmTheme.Muted);
        subscriptions.CurrentCellChanged += (_, _) => SyncButtons();
        terms.CurrentCellChanged += (_, _) => SyncButtons();
        plansGrid.CurrentCellChanged += (_, _) => SyncButtons();
        plansGrid.CellDoubleClick += async (_, e) => { if (e.RowIndex >= 0 && SelectedPlan is { } plan) await EditPlanAsync(plan); };
        addPlan.Click += async (_, _) => await EditPlanAsync(null);
        editPlan.Click += async (_, _) => { if (SelectedPlan is { } plan) await EditPlanAsync(plan); };
        changeSubscription.Click += async (_, _) => await ChangeSubscriptionAsync();
        addTerms.Click += async (_, _) => await EditTermsAsync(null);
        editTerms.Click += async (_, _) => { if (SelectedTerms is { } t) await EditTermsAsync(t); };
        publishTerms.Click += async (_, _) => await PublishTermsAsync();
        viewAcceptances.Click += async (_, _) => await ShowAcceptancesAsync();

        BuildRail(logout);
        // Tab headers hidden; the TabControl is clipped inside tabHost so no default tab chrome is visible.
        tabs.Appearance = TabAppearance.FlatButtons;
        tabs.ItemSize = new Size(0, 1);
        tabs.SizeMode = TabSizeMode.Fixed;
        tabs.Dock = DockStyle.None;
        tabHost.Controls.Add(tabs);
        tabHost.Resize += (_, _) => FitTabs();
        tabs.SelectedIndexChanged += (_, _) => HighlightRail();
        message.ForeColor = CrmTheme.Success;

        main.Controls.Add(tabHost);
        main.Controls.Add(message);
        main.Controls.Add(header);
        Controls.Add(main);
        Controls.Add(rail);
        HighlightRail();
        Shown += async (_, _) => await RunAsync(RefreshAsync);
        refresh.Click += async (_, _) => await RunAsync(RefreshAsync);
        companies.CurrentCellChanged += (_, _) => SyncButtons();
        admins.CurrentCellChanged += (_, _) => SyncButtons();
        tabs.SelectedIndexChanged += async (_, _) => await RunAsync(LoadSelectedTabAsync);
        adminCompany.SelectedIndexChanged += async (_, _) => await RunAsync(LoadAdminsAsync);
        auditCompany.SelectedIndexChanged += async (_, _) => await RunAsync(LoadAuditAsync);
        addCompany.Click += async (_, _) => await RegisterCompanyAsync();
        renameCompany.Click += async (_, _) => await RenameCompanyAsync();
        companyStatus.Click += async (_, _) => await ChangeCompanyStatusAsync();
        addAdmin.Click += async (_, _) => await CreateAdminAsync();
        adminStatus.Click += async (_, _) => await ChangeAdminStatusAsync();
        logout.Click += (_, _) => { loggingOut = true; Close(); };
        FormClosed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
            ApiClient.Logout();
            if (loggingOut) login.Show();
            else login.Close();
        };
        SyncButtons();
    }

    // Left navigation rail styled like the tenant sidebar: brand, PLATFORM sections, Sign out at the bottom.
    private void BuildRail(NavButton logout)
    {
        int S(int v) => CrmTheme.Px(this, v);
        rail.Width = S(232);
        rail.Paint += (_, e) => { using var pen = new Pen(CrmTheme.Border); e.Graphics.DrawLine(pen, rail.Width - 1, 0, rail.Width - 1, rail.Height); };
        rail.Controls.Add(new IconBadge("PC", CrmTheme.Accent, false) { Size = new Size(S(40), S(40)), Location = new Point(S(16), S(20)) });
        rail.Controls.Add(new Label { Text = "PC STORE CRM", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 13, FontStyle.Bold), Location = new Point(S(64), S(20)), BackColor = Color.Transparent });
        rail.Controls.Add(new Label { Text = "Platform administration", AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 8.5f), Location = new Point(S(66), S(45)), BackColor = Color.Transparent });
        rail.Controls.Add(new Label { Text = "PLATFORM", AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 8, FontStyle.Bold), Location = new Point(S(18), S(88)), BackColor = Color.Transparent });
        var glyphs = new[] { "", "", "", "", "" };   // companies, admins, history, payment, document
        int y = S(112);
        for (int i = 0; i < tabs.TabPages.Count; i++)
        {
            int index = i;
            var button = new NavButton { Text = tabs.TabPages[i].Text, Glyph = glyphs[Math.Min(i, glyphs.Length - 1)], Location = new Point(S(10), y), Size = new Size(rail.Width - S(20), S(42)) };
            button.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            button.Click += (_, _) => { if (!busy) tabs.SelectedIndex = index; };
            railButtons.Add(button);
            rail.Controls.Add(button);
            y += S(46);
        }
        logout.Size = new Size(rail.Width - S(20), S(42));
        logout.Location = new Point(S(10), y + S(14));
        logout.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        rail.Controls.Add(logout);
    }

    private void HighlightRail()
    {
        for (int i = 0; i < railButtons.Count; i++) railButtons[i].Active = i == tabs.SelectedIndex;
    }

    // Positions the TabControl so only its page area shows inside tabHost (no tab strip, no 3D border).
    private void FitTabs()
    {
        if (tabHost.Width <= 0 || tabHost.Height <= 0) return;
        tabs.Bounds = new Rectangle(0, 0, tabHost.Width, tabHost.Height);
        var page = tabs.DisplayRectangle;
        int extraW = tabs.Width - page.Width, extraH = tabs.Height - page.Height;
        tabs.Bounds = new Rectangle(-page.X, -page.Y, tabHost.Width + extraW, tabHost.Height + extraH);
    }

    // Subscriptions: two clearly separate cards. Top: the plan catalogue (New plan / Edit plan).
    // Bottom: each company's current subscription (Change subscription…).
    private (DataGridView Plans, Label PlansState, DataGridView Subs, Label SubsState) AddSubscriptionsTab()
    {
        int S(int v) => CrmTheme.Px(this, v);
        var page = new TabPage("Subscriptions") { BackColor = CrmTheme.Background, Padding = Padding.Empty };
        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = CrmTheme.Background };
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 58));

        Control Section(string heading, string note, Control[] actions, string[] columns, out DataGridView grid, out Label state)
        {
            var (card, g, st) = GridCard(this, heading);
            g.ScrollBars = ScrollBars.Horizontal;
            foreach (var column in columns)
                g.Columns.Add(new DataGridViewTextBoxColumn { Name = column, HeaderText = column, Width = 100, MinimumWidth = 90 });
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, BackColor = CrmTheme.Panel, Padding = new Padding(0, 0, 0, S(6)) };
            bar.Controls.Add(new Label { Text = note, AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f), Margin = new Padding(0, S(12), S(12), 0), BackColor = Color.Transparent });
            bar.Controls.AddRange(actions);
            card.Controls.Add(bar);
            bar.BringToFront();
            card.Controls.SetChildIndex(bar, card.Controls.Count - 2);   // below the card heading, above the grid
            grid = g; state = st;
            return card;
        }
        var plansCard = Section("Subscription plans", "Plan catalogue: prices and limits.", [addPlan, editPlan],
            ["Code", "Plan", "Monthly (PHP)", "Max users", "Max branches", "Availability", "Current companies"], out var plans, out var plansStateLabel);
        var subsCard = Section("Company subscriptions", "Each company's current plan and status.", [changeSubscription],
            ["Code", "Company", "Plan", "Status", "Starts", "Ends", "Monthly (PHP)", "Notes"], out var subs, out var subsStateLabel);
        plansCard.Margin = new Padding(0, 0, 0, S(8));
        subsCard.Margin = new Padding(0, S(8), 0, 0);
        split.Controls.Add(plansCard, 0, 0);
        split.Controls.Add(subsCard, 0, 1);
        // Below this size the page scrolls instead of squeezing the tables out of view.
        var scroller = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = CrmTheme.Background, AutoScrollMinSize = new Size(S(560), S(560)) };
        scroller.Controls.Add(split);
        page.Controls.Add(scroller);
        tabs.TabPages.Add(page);
        return (plans, plansStateLabel, subs, subsStateLabel);
    }

    private PlanRow? SelectedPlan => plansGrid.CurrentRow?.Tag as PlanRow;

    private (DataGridView Grid, Label State) AddTab(string name, string heading, Control[] actions, params string[] columns)
    {
        var page = new TabPage(name) { BackColor = CrmTheme.Background, Padding = Padding.Empty };
        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true, Padding = new Padding(0, 0, 0, 8), BackColor = CrmTheme.Background
        };
        toolbar.Controls.AddRange(actions);
        var (card, grid, state) = GridCard(this, heading);
        grid.ScrollBars = ScrollBars.Horizontal;
        foreach (var column in columns)
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = column, HeaderText = column, Width = 100, MinimumWidth = 90 });
        page.Controls.Add(card);
        page.Controls.Add(toolbar);
        tabs.TabPages.Add(page);
        return (grid, state);
    }

    private CompanyRow? SelectedCompany => companies.CurrentRow?.Tag as CompanyRow;
    private AdminRow? SelectedAdmin => admins.CurrentRow?.Tag as AdminRow;
    private CompanyChoice? AdminCompany => adminCompany.SelectedItem as CompanyChoice;

    private void SyncButtons()
    {
        refresh.Enabled = tabs.Enabled = !busy;
        renameCompany.Enabled = companyStatus.Enabled = !busy && SelectedCompany is not null;
        companyStatus.Text = SelectedCompany?.IsActive == false ? "Activate" : "Suspend";
        addAdmin.Enabled = !busy && AdminCompany?.IsActive == true;
        adminStatus.Enabled = !busy && SelectedAdmin is not null &&
            (SelectedAdmin.IsActive || AdminCompany?.IsActive == true);
        adminStatus.Text = SelectedAdmin?.IsActive == false ? "Reactivate" : "Deactivate";
        addPlan.Enabled = !busy;
        editPlan.Enabled = !busy && SelectedPlan is not null;
        changeSubscription.Enabled = !busy && SelectedSubscription is not null && plans.Any(p => p.IsActive);
        addTerms.Enabled = !busy;
        editTerms.Enabled = publishTerms.Enabled = !busy && SelectedTerms?.Status == "Draft";
        viewAcceptances.Enabled = !busy && SelectedTerms is not null;
    }

    private SubscriptionRow? SelectedSubscription => subscriptions.CurrentRow?.Tag as SubscriptionRow;
    private TermsRow? SelectedTerms => terms.CurrentRow?.Tag as TermsRow;

    private async Task RunAsync(Func<Task> action)
    {
        if (busy || IsDisposed) return;
        busy = true;
        SyncButtons();
        try
        {
            SetMessage("");
            await action();
        }
        catch (OperationCanceledException) when (IsDisposed || Disposing) { }
        catch (Exception ex) when (!IsDisposed && !Disposing) { SetMessage(ApiClient.Describe(ex), true); }
        finally
        {
            busy = false;
            if (!IsDisposed && !Disposing) SyncButtons();
        }
    }

    private async Task RefreshAsync()
    {
        var rows = await GetAsync<CompanyRow>("companies");
        var selected = SelectedCompany?.CompanyId;
        var adminId = AdminCompany?.Id;
        var auditId = (auditCompany.SelectedItem as CompanyChoice)?.Id;
        companies.Rows.Clear();
        foreach (var company in rows)
        {
            var index = companies.Rows.Add(company.CompanyCode, company.CompanyName, company.IsActive ? "Active" : "Suspended",
                company.DatabaseReady ? "Mapped" : "Missing", company.MemberCount);
            var row = companies.Rows[index];
            row.Tag = company;
            if (company.CompanyId == selected) companies.CurrentCell = row.Cells[0];
        }
        SetState(companyState, rows.Length == 0 ? "No companies registered." : null);

        var choices = rows.Select(c => new CompanyChoice(c.CompanyId, c.CompanyName, c.IsActive)).ToArray();
        adminCompany.Items.Clear();
        adminCompany.Items.AddRange(choices);
        adminCompany.SelectedItem = choices.FirstOrDefault(c => c.Id == adminId) ?? choices.FirstOrDefault();
        auditCompany.Items.Clear();
        auditCompany.Items.Add(new CompanyChoice(null, "All companies", false));
        auditCompany.Items.AddRange(choices);
        auditCompany.SelectedItem = choices.FirstOrDefault(c => c.Id == auditId) ?? auditCompany.Items[0];
        await LoadSelectedTabAsync();
    }

    private Task LoadSelectedTabAsync() => tabs.SelectedIndex switch
    {
        1 => LoadAdminsAsync(),
        2 => LoadAuditAsync(),
        3 => LoadSubscriptionsAsync(),
        4 => LoadTermsAsync(),
        _ => Task.CompletedTask
    };

    // ---------------- Phase 9: subscriptions ----------------

    private async Task LoadSubscriptionsAsync()
    {
        var keepPlan = SelectedPlan?.PlanId;
        var keepCompany = SelectedSubscription?.CompanyId;
        plans = await GetAsync<PlanRow>("plans");
        plansGrid.Rows.Clear();
        foreach (var plan in plans)
        {
            int index = plansGrid.Rows.Add(plan.PlanCode, plan.PlanName, plan.MonthlyPrice.ToString("N2"), plan.MaxUsers, plan.MaxBranches,
                plan.IsActive ? "Available" : "Retired", plan.CurrentSubscribers);
            plansGrid.Rows[index].Tag = plan;
            if (plan.PlanId == keepPlan) plansGrid.CurrentCell = plansGrid.Rows[index].Cells[0];
        }
        SetState(plansState, plans.Length == 0 ? "No plans yet. Use New plan to create the first one." : null);
        subscriptions.Rows.Clear();
        SetState(subscriptionState, "Loading subscriptions…");
        var rows = await GetAsync<SubscriptionRow>("subscriptions");
        foreach (var s in rows)
        {
            int index = subscriptions.Rows.Add(s.CompanyCode, s.CompanyName, s.PlanName ?? "—", s.Status, DateOnlyText(s.StartDate), DateOnlyText(s.EndDate),
                s.MonthlyPrice?.ToString("N2") ?? "—", s.Notes ?? "");
            subscriptions.Rows[index].Tag = s;
            if (s.CompanyId == keepCompany) subscriptions.CurrentCell = subscriptions.Rows[index].Cells[0];
        }
        SetState(subscriptionState, rows.Length == 0 ? "No companies registered." : null);
        if (plans.Length == 0) SetMessage("Create a subscription plan first (New plan).");
    }

    private async Task EditPlanAsync(PlanRow? existing)
    {
        var code = new TextBox { MaxLength = 30, CharacterCasing = CharacterCasing.Upper, Text = existing?.PlanCode ?? "", ReadOnly = existing is not null };
        var name = new TextBox { MaxLength = 100, Text = existing?.PlanName ?? "" };
        var price = new NumericUpDown { Maximum = 10_000_000, DecimalPlaces = 2, ThousandsSeparator = true, Value = existing?.MonthlyPrice ?? 0 };
        var users = new NumericUpDown { Minimum = 1, Maximum = 100_000, Value = existing?.MaxUsers ?? 5 };
        var branches = new NumericUpDown { Minimum = 1, Maximum = 10_000, Value = existing?.MaxBranches ?? 1 };
        var active = new ComboBox();
        CrmTheme.StyleDropDown(active);
        active.Items.AddRange(new object[] { "Available for new subscriptions", "Retired" });
        active.SelectedIndex = existing?.IsActive == false ? 1 : 0;
        var note = new Label { AutoSize = true, ForeColor = CrmTheme.Muted, Text = "Limits are recorded for each plan; they are not yet enforced on companies." };
        if (!ShowEditor(this, existing is null ? "New subscription plan" : $"Edit plan {existing.PlanCode}", () => Required(code, name),
            ("Plan code", code), ("Plan name", name), ("Monthly price (PHP)", price), ("Max users", users), ("Max branches", branches),
            ("Availability", active), ("Limits", note))) return;
        var body = new { planCode = code.Text.Trim(), planName = name.Text.Trim(), monthlyPrice = price.Value, maxUsers = (int)users.Value,
            maxBranches = (int)branches.Value, isActive = active.SelectedIndex == 0 };
        await MutateAsync(existing is null ? HttpMethod.Post : HttpMethod.Put, existing is null ? "plans" : $"plans/{existing.PlanId}", body,
            existing is null ? "Plan created." : "Plan updated.", LoadSubscriptionsAsync);
    }

    private async Task ChangeSubscriptionAsync()
    {
        if (SelectedSubscription is not { } company) return;
        var plan = new ComboBox();
        CrmTheme.StyleDropDown(plan);
        plan.Items.AddRange(plans.Where(p => p.IsActive).ToArray());
        plan.SelectedItem = plans.FirstOrDefault(p => p.PlanId == company.PlanId && p.IsActive) ?? (plan.Items.Count > 0 ? plan.Items[0] : null);
        var status = new ComboBox();
        CrmTheme.StyleDropDown(status);
        status.Items.AddRange(new object[] { "Trial", "Active", "PastDue", "Cancelled", "Expired" });
        status.SelectedItem = company.Status is "Trial" or "Active" or "PastDue" ? company.Status : "Active";
        var start = new DateTimePicker { Format = DateTimePickerFormat.Short, Value = DateTime.Today };
        var hasEnd = new CheckBox { Text = "Has an end date", AutoSize = true, ForeColor = CrmTheme.Text, Checked = false };
        var end = new DateTimePicker { Format = DateTimePickerFormat.Short, Value = DateTime.Today.AddMonths(1) };
        var notes = new TextBox { MaxLength = 500 };
        var note = new Label { AutoSize = true, ForeColor = CrmTheme.Muted, Text = "The current subscription is kept as history (Superseded). No payment is processed." };
        if (!ShowEditor(this, $"Subscription: {company.CompanyName}", () => plan.SelectedItem is null ? "Choose a plan." :
                hasEnd.Checked && end.Value.Date < start.Value.Date ? "The end date must be on or after the start date." : null,
            ("Plan", plan), ("Status", status), ("Starts", start), ("End", hasEnd), ("End date", end), ("Notes", notes), ("History", note))) return;
        var body = new { planId = ((PlanRow)plan.SelectedItem!).PlanId, status = status.SelectedItem?.ToString(), startDate = start.Value.Date,
            endDate = hasEnd.Checked ? end.Value.Date : (DateTime?)null, notes = notes.Text.Trim() };
        await MutateAsync(HttpMethod.Put, $"companies/{company.CompanyId}/subscription", body, "Subscription saved.", LoadSubscriptionsAsync);
    }

    // ---------------- Phase 9: terms and conditions ----------------

    private async Task LoadTermsAsync()
    {
        var keep = SelectedTerms?.TermsVersionId;
        terms.Rows.Clear();
        SetState(termsState, "Loading terms…");
        var rows = await GetAsync<TermsRow>("terms");
        foreach (var t in rows)
        {
            int index = terms.Rows.Add(t.VersionLabel, t.Title, t.Status, DateText(t.PublishedAt), $"{t.AcceptedCompanies} of {t.ActiveCompanies} active companies");
            terms.Rows[index].Tag = t;
            if (t.TermsVersionId == keep) terms.CurrentCell = terms.Rows[index].Cells[0];
        }
        SetState(termsState, rows.Length == 0 ? "No terms and conditions yet. Create the first version." : null);
    }

    private async Task EditTermsAsync(TermsRow? existing)
    {
        var label = new TextBox { MaxLength = 30, Text = existing?.VersionLabel ?? "", PlaceholderText = "e.g. 2026.1" };
        var title = new TextBox { MaxLength = 200, Text = existing?.Title ?? "PC Store CRM Terms of Service" };
        var content = new TextBox { Multiline = true, Height = 260, ScrollBars = ScrollBars.Vertical, MaxLength = 100_000, Text = existing?.Content ?? "" };
        if (!ShowEditor(this, existing is null ? "New terms version (draft)" : $"Edit draft {existing.VersionLabel}", () => Required(label, title, content),
            ("Version", label), ("Title", title), ("Terms text", content))) return;
        var body = new { versionLabel = label.Text.Trim(), title = title.Text.Trim(), content = content.Text.Trim() };
        await MutateAsync(existing is null ? HttpMethod.Post : HttpMethod.Put, existing is null ? "terms" : $"terms/{existing.TermsVersionId}", body,
            "Draft saved. Publish it when ready.", LoadTermsAsync);
    }

    private async Task PublishTermsAsync()
    {
        if (SelectedTerms is not { Status: "Draft" } t) return;
        if (MessageBox.Show(this, $"Publish terms {t.VersionLabel}? The currently published version will be retired and every company Admin will be asked to accept the new one.",
                "Publish terms", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        await MutateAsync(HttpMethod.Post, $"terms/{t.TermsVersionId}/publish", new { }, $"Terms {t.VersionLabel} published.", LoadTermsAsync);
    }

    private Task ShowAcceptancesAsync() => RunAsync(async () =>
    {
        if (SelectedTerms is not { } t) return;
        var rows = await GetAsync<AcceptanceRow>($"terms/{t.TermsVersionId}/acceptances");
        var text = string.Join(Environment.NewLine, rows.Select(r =>
            $"{r.CompanyCode,-12} {r.CompanyName,-32} {(r.Accepted ? $"Accepted {DateText(r.AcceptedAt)} by {r.AcceptedByName}" : "Not accepted")}{(r.CompanyActive ? "" : "  (suspended)")}"));
        var box = new TextBox { Multiline = true, ReadOnly = true, Height = 240, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9.5f),
            Text = rows.Length == 0 ? "No companies registered." : text };
        ShowEditor(this, $"Acceptances: terms {t.VersionLabel}", () => null, ("Companies", box));
    });

    private static string DateOnlyText(DateTime? date) => date is DateTime d ? d.ToString("MMM d, yyyy") : "—";

    private async Task LoadAdminsAsync()
    {
        var previous = SelectedAdmin?.UserId;
        admins.Rows.Clear();
        if (AdminCompany?.Id is not int companyId)
        {
            SetState(adminState, "Register a company to manage its administrators.");
            return;
        }
        SetState(adminState, "Loading administrators…");
        var rows = await GetAsync<AdminRow>($"companies/{companyId}/admins");
        foreach (var admin in rows)
        {
            var index = admins.Rows.Add(admin.DisplayName, admin.Email, admin.IsActive ? "Active" : "Inactive",
                DateText(admin.CreatedAt), DateText(admin.DeactivatedAt));
            var row = admins.Rows[index];
            row.Tag = admin;
            if (admin.UserId == previous) admins.CurrentCell = row.Cells[0];
        }
        SetState(adminState, rows.Length == 0 ? "No administrators for this company." : null);
    }

    private async Task LoadAuditAsync()
    {
        audit.Rows.Clear();
        SetState(auditState, "Loading platform activity…");
        var filter = auditCompany.SelectedItem is CompanyChoice { Id: int id } ? $"&companyId={id}" : "";
        var rows = await GetAsync<AuditRow>("audit-logs?take=200" + filter);
        var names = adminCompany.Items.Cast<CompanyChoice>().Where(c => c.Id.HasValue).ToDictionary(c => c.Id!.Value, c => c.Name);
        foreach (var entry in rows)
        {
            var name = entry.CompanyId is int key ? names.GetValueOrDefault(key) ?? key.ToString() : "—";
            int index = audit.Rows.Add(DateText(entry.OccurredAt), entry.Action, name, entry.ActorEmail ?? "—",
                entry.Succeeded ? "Success" : "Failed", entry.DetailsJson ?? "—");
            audit.Rows[index].Cells["Details"].ToolTipText = entry.DetailsJson;
        }
        SetState(auditState, rows.Length == 0 ? "No audit events match." : null);
    }

    private async Task RegisterCompanyAsync()
    {
        var code = new TextBox { MaxLength = 50 };
        var name = new TextBox { MaxLength = 200 };
        var server = new TextBox { MaxLength = 255, PlaceholderText = @"(localdb)\MSSQLLocalDB" };
        var database = new TextBox { MaxLength = 128 };
        var key = new TextBox { MaxLength = 128 };
        var note = new Label { AutoSize = true, ForeColor = CrmTheme.Muted, Text = "Enter the SQL Server and database your operator already provisioned." };
        if (!ShowEditor(this, "Register company", () => Required(code, name, server, database),
            ("Company code", code), ("Company name", name), ("SQL Server", server), ("Tenant database", database),
            ("Credential key (optional)", key), ("Database", note))) return;
        await MutateAsync(HttpMethod.Post, "companies", new
        {
            company = new { companyCode = code.Text.Trim(), companyName = name.Text.Trim() },
            companyDb = new { serverName = server.Text.Trim(), databaseName = database.Text.Trim(), credentialKey = key.Text.Trim() }
        }, "Company registered.", RefreshAsync);
    }

    private async Task RenameCompanyAsync()
    {
        if (SelectedCompany is not { } company) return;
        var name = new TextBox { MaxLength = 200, Text = company.CompanyName };
        if (!ShowEditor(this, "Rename company", () => Required(name), ("Company name", name))) return;
        await MutateAsync(HttpMethod.Put, $"companies/{company.CompanyId}", new { companyName = name.Text.Trim() },
            "Company name saved.", RefreshAsync);
    }

    private async Task ChangeCompanyStatusAsync()
    {
        if (SelectedCompany is not { } company) return;
        var action = company.IsActive ? "Suspend" : "Activate";
        var reason = AskReason($"{action} {company.CompanyName}", company.IsActive
            ? "All members will lose access to this company's CRM until it is activated again."
            : "Active members will be able to use the CRM again.");
        if (reason is null) return;
        await MutateAsync(HttpMethod.Post, $"companies/{company.CompanyId}/{action.ToLowerInvariant()}", new { reason },
            company.IsActive ? "Company suspended." : "Company activated.", RefreshAsync);
    }

    private async Task CreateAdminAsync()
    {
        if (AdminCompany is not { Id: int companyId, IsActive: true }) return;
        var name = new TextBox { MaxLength = 150 };
        var email = new TextBox { MaxLength = 256 };
        var password = new TextBox { MaxLength = 256, UseSystemPasswordChar = true };
        var confirm = new TextBox { MaxLength = 256, UseSystemPasswordChar = true };
        if (!ShowEditor(this, "Create company administrator", () => Required(name, email, password) ??
            (password.Text == confirm.Text ? null : "Passwords must match."),
            ("Display name", name), ("Email", email), ("Password", password), ("Confirm password", confirm))) return;
        var body = new { displayName = name.Text.Trim(), email = email.Text.Trim(), password = password.Text };
        password.Clear();
        confirm.Clear();
        await MutateAsync(HttpMethod.Post, $"companies/{companyId}/admins", body, "Administrator created.", LoadAdminsAsync);
    }

    private async Task ChangeAdminStatusAsync()
    {
        if (SelectedAdmin is not { } admin) return;
        var reason = AskReason($"{(admin.IsActive ? "Deactivate" : "Reactivate")} {admin.DisplayName}", admin.IsActive
            ? "Existing sessions will lose access and this administrator will be unable to sign in."
            : "This administrator can sign in again.");
        if (reason is null) return;
        await MutateAsync(HttpMethod.Post, $"admins/{Uri.EscapeDataString(admin.UserId)}/{(admin.IsActive ? "deactivate" : "activate")}",
            new { reason }, admin.IsActive ? "Administrator deactivated." : "Administrator reactivated.", LoadAdminsAsync);
    }

    private string? AskReason(string title, string description)
    {
        var reason = new TextBox { MaxLength = 500 };
        var note = new Label { AutoSize = true, ForeColor = CrmTheme.Muted, Text = description };
        return ShowEditor(this, title, () => Required(reason), ("Effect", note), ("Audit reason", reason))
            ? reason.Text.Trim() : null;
    }

    private Task MutateAsync(HttpMethod method, string path, object body, string confirmation, Func<Task> reload) =>
        RunAsync(async () =>
        {
            using var request = new HttpRequestMessage(method, "platform/" + path) { Content = JsonContent.Create(body) };
            using var response = await ApiClient.Http.SendAsync(request, lifetime.Token);
            await RequireSuccessAsync(response);
            await reload();
            SetMessage(confirmation);
        });

    private async Task<T[]> GetAsync<T>(string path)
    {
        using var response = await ApiClient.Http.GetAsync("platform/" + path, lifetime.Token);
        await RequireSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<T[]>(lifetime.Token) ?? Array.Empty<T>();
    }

    private static async Task RequireSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var status = response.StatusCode;
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidOperationException("Your Super Admin session no longer has access. Sign out and sign in again.");
        string? details = null;
        if (status is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
        {
            try
            {
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                details = Str(doc.RootElement, "message");
            }
            catch (JsonException) { }
        }
        throw new InvalidOperationException(string.IsNullOrWhiteSpace(details)
            ? $"Request failed (HTTP {(int)status}). Refresh and try again." : details);
    }

    private void SetMessage(string text, bool error = false)
    {
        message.Text = text;
        message.ForeColor = error ? CrmTheme.Danger : CrmTheme.Success;
    }

    private static string? Required(params TextBox[] fields) =>
        fields.Any(f => string.IsNullOrWhiteSpace(f.Text)) ? "Complete the required fields." : null;

    private static string DateText(DateTime? utc) =>
        utc is DateTime date ? DateTime.SpecifyKind(date, DateTimeKind.Utc).ToLocalTime().ToString("MMM d, yyyy HH:mm") : "—";

    private sealed record CompanyRow(int CompanyId, string CompanyCode, string CompanyName, bool IsActive, bool DatabaseReady, int MemberCount);
    private sealed record AdminRow(string UserId, string DisplayName, string Email, bool IsActive, DateTime CreatedAt, DateTime? DeactivatedAt);
    private sealed record AuditRow(DateTime OccurredAt, string Action, bool Succeeded, string? ActorEmail, int? CompanyId, string? DetailsJson);
    private sealed record CompanyChoice(int? Id, string Name, bool IsActive)
    {
        public override string ToString() => Name;
    }
    private sealed record PlanRow(int PlanId, string PlanCode, string PlanName, decimal MonthlyPrice, int MaxUsers, int MaxBranches, bool IsActive, int CurrentSubscribers)
    {
        public override string ToString() => $"{PlanCode}  •  {PlanName}  •  ₱{MonthlyPrice:N0}/mo{(IsActive ? "" : "  (retired)")}  •  {CurrentSubscribers} current";
    }
    private sealed record SubscriptionRow(int CompanyId, string CompanyCode, string CompanyName, int? PlanId, string? PlanName, decimal? MonthlyPrice,
        string Status, DateTime? StartDate, DateTime? EndDate, string? Notes);
    private sealed record TermsRow(int TermsVersionId, string VersionLabel, string Title, string Content, string Status, DateTime? PublishedAt,
        int AcceptedCompanies, int ActiveCompanies);
    private sealed record AcceptanceRow(int CompanyId, string CompanyCode, string CompanyName, bool CompanyActive, bool Accepted, DateTime? AcceptedAt, string? AcceptedByName);
}
