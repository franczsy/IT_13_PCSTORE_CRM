using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PrintConnect.WinForms;

// Phase 7 advanced overview: all metrics and charts are based on tenant API responses.
// Charts deliberately display no trend percentages or invented product categories.
public sealed class DashboardForm : Form
{
    private const string RefreshText = "↻  Refresh overview";

    private readonly LoginForm login;
    private bool loggingOut;
    private bool showingHome;
    private bool loading;
    private Form? activePage;
    private readonly Dictionary<string, Button> navButtons = new();
    private string activeSection = "Dashboard";
    private readonly Panel pageHost = new() { Dock = DockStyle.Fill, BackColor = CrmTheme.Background };
    private readonly Panel content = new() { Dock = DockStyle.Fill, BackColor = CrmTheme.Background };
    private readonly Panel sidebar = new() { Dock = DockStyle.Left, BackColor = CrmTheme.Sidebar, AutoScroll = true };
    private readonly Dictionary<string, Label> values = new();
    private Label? ratingDetail;   // Phase 10: "Average of N customer ratings"
    private readonly Label footer = TextLabel("Waiting for API data", 9, CrmTheme.Muted);
    private readonly Button refresh = MakeButton(RefreshText, true);
    private readonly ComboBox period = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 155 };
    // Scrollable host of the dashboard board (minimum size keeps the layout readable when the window is small).
    private readonly Panel body = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = CrmTheme.Background };
    private TableLayoutPanel? board;
    private DarkScrollBar? activityBar;
    private readonly SparkChart salesChart = new() { Dock = DockStyle.Fill, Mode = ChartMode.Line };
    private readonly SparkChart orderChart = new() { Dock = DockStyle.Fill, Mode = ChartMode.Donut };
    private readonly SparkChart inventoryChart = new() { Dock = DockStyle.Fill, Mode = ChartMode.Bars };
    private readonly DataGridView recent = new();
    private readonly DataGridView lowStock = new();
    private readonly Label recentEmpty = CrmTheme.EmptyState("No sales orders yet.");
    private readonly Label lowStockEmpty = CrmTheme.EmptyState("No stock alerts.");
    private readonly Label activityEmpty = CrmTheme.EmptyState("No recent orders or complaints.");
    // ThemedListBox = ListBox without the native white scrollbar (a DarkScrollBar drives it).
    private readonly ListBox activity = new ThemedListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = CrmTheme.Panel, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 10), IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed };
    private readonly Font statusFont = new("Segoe UI", 9.5f, FontStyle.Bold);

    private static readonly Color White = CrmTheme.Text;
    private static readonly Color Muted = CrmTheme.Muted;
    private static readonly Color Blue = CrmTheme.Accent;

    private int S(int value) => CrmTheme.Px(this, value);

    public DashboardForm(LoginForm loginForm)
    {
        login = loginForm;
        Text = "PC Store CRM | Advanced Business Dashboard";
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = CrmTheme.Background;
        Font = new Font("Segoe UI", 10);

        // DPI-aware sizing, clamped to the visible work area so small screens still fit.
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize = new Size(Math.Min(S(1120), area.Width), Math.Min(S(720), area.Height));
        Size = new Size(Math.Min(S(1500), area.Width), Math.Min(S(960), area.Height));

        sidebar.Width = S(250);
        sidebar.Paint += (_, e) => { using var pen = new Pen(CrmTheme.Border); e.Graphics.DrawLine(pen, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height); };
        Controls.Add(content);
        Controls.Add(sidebar);
        // The content panel hosts either dashboard analytics or one embedded CRM form.
        content.Controls.Add(pageHost);
        pageHost.Controls.Add(body);

        var logo = new IconBadge("PC", CrmTheme.Accent, false) { Size = new Size(S(40), S(40)), Location = new Point(S(18), S(22)) };
        sidebar.Controls.Add(logo);
        var brand = TextLabel("PC STORE CRM", 14, White, true);
        brand.Location = new Point(S(66), S(22));
        sidebar.Controls.Add(brand);
        var tagline = TextLabel("Customer relationship hub", 8.5f, Muted);
        tagline.Location = new Point(S(68), S(48));
        sidebar.Controls.Add(tagline);
        var navCaption = TextLabel("WORKSPACE", 8, Muted, true);
        navCaption.Location = new Point(S(20), S(92));
        sidebar.Controls.Add(navCaption);
        int y = S(118);
        if (Phase8Ui.IsAdmin) AddNav("Dashboard", "", () => ShowHome(), ref y);
        AddNav("Customers", "", () => OpenPage("Customers", new CustomersForm()), ref y);
        AddNav("Leads & Follow-ups", "", () => OpenPage("Leads & Follow-ups", new LeadsForm()), ref y);   // Phase 9
        AddNav("Products", "", () => OpenPage("Products", new CatalogForm(false)), ref y);
        AddNav("Inventory", "", () => OpenPage("Inventory", new InventoryForm()), ref y);   // Phase 10: Stock Watch design
        AddNav("Branches", "", () => OpenPage("Branches", new BranchesForm()), ref y);              // Phase 8C
        if (Phase8Ui.IsManagerOrAdmin) AddNav("Stock Transfers", "", () => OpenPage("Stock Transfers", new StockTransfersForm()), ref y); // Phase 8C
        AddNav("Sales Orders", "", () => OpenPage("Sales Orders", new OrderForm()), ref y);
        AddNav("Returns & Rejections", "", () => OpenPage("Returns & Rejections", new ReturnsForm()), ref y); // Phase 8D
        AddNav("Customer Inquiries", "", () => OpenPage("Customer Inquiries", new Form1()), ref y);
        AddNav("Complaints", "", () => OpenPage("Complaints", new ViewComplaintsForm()), ref y);
        AddNav("Promotions", "", () => OpenPage("Promotions", new PromotionsForm()), ref y);                    // Phase 9
        if (Phase8Ui.IsManagerOrAdmin) AddNav("Team", "", () => OpenPage("Team", new TeamForm()), ref y);        // Phase 9
        if (Phase8Ui.IsAdmin) AddNav("Business Settings", "", () => OpenPage("Business Settings", new BusinessSettingsForm()), ref y); // Phase 9
        if (Phase8Ui.IsManagerOrAdmin) AddNav("Reports", "", () => OpenPage("Reports", new ReportsForm()), ref y);
        y += S(10);
        AddNav("Logout", "", Logout, ref y);

        period.Items.AddRange(new object[] { "Last 7 days", "Last 30 days", "Last 90 days", "All time" });
        period.SelectedIndex = 1;
        CrmTheme.StyleDropDown(period);   // themed drop-down (was the default look)
        period.ItemHeight = S(30);
        period.Width = S(160);
        period.Margin = new Padding(0, S(3), S(10), 0);
        period.SelectedIndexChanged += async (_, _) => { if (showingHome) await LoadAsync(); };
        refresh.Click += async (_, _) => await LoadAsync();
        Activated += async (_, _) => { if (showingHome && values.Count > 0) await LoadAsync(); };
        FormClosed += (_, _) => { ApiClient.Logout(); if (!loggingOut) login.Close(); };

        // Grid / list rendering hooks are attached exactly once here (ShowHome may run many times).
        recent.CellFormatting += FormatGridCell;
        lowStock.CellFormatting += FormatGridCell;
        recent.DataBindingComplete += (_, _) => TidyColumns(recent);
        lowStock.DataBindingComplete += (_, _) => TidyColumns(lowStock);
        activity.ItemHeight = S(50);
        activity.DrawItem += DrawActivityItem;

        if (Phase8Ui.IsAdmin)
            ShowHome();
        else
            OpenPage("Sales Orders", new OrderForm());
    }

    private void AddNav(string section, string glyph, Action action, ref int y)
    {
        var button = new NavButton { Text = section, Glyph = glyph, Tag = section };
        button.Location = new Point(S(12), y);
        button.Size = new Size(sidebar.Width - S(24), S(44));
        button.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        sidebar.Controls.Add(button);
        navButtons[section] = button;
        navActions[section] = action;
        button.Click += (_, _) => action();
        y += S(48);
    }

    private readonly Dictionary<string, Action> navActions = new();

    // Lets an embedded page switch the content area (same action as clicking the sidebar).
    // Deferred with BeginInvoke so the calling page is not disposed inside its own click handler.
    internal bool NavigateTo(string section)
    {
        if (!navActions.TryGetValue(section, out var action) || IsDisposed || !IsHandleCreated) return false;
        BeginInvoke(action);
        return true;
    }

    private void HighlightSection(string section)
    {
        activeSection = section;
        foreach (var entry in navButtons)
            if (entry.Value is NavButton nav) nav.Active = entry.Key == section;
    }

    private void CloseEmbeddedPage()
    {
        if (activePage == null) return;
        var previous = activePage;
        activePage = null;
        pageHost.Controls.Remove(previous);
        previous.Close();
        previous.Dispose();
    }

    private void OpenPage(string section, Form page)
    {
        // Reuse the dashboard content region instead of creating separate windows/tabs.
        CloseEmbeddedPage();
        showingHome = false;
        body.Visible = false;
        HighlightSection(section);
        activePage = page;
        page.TopLevel = false;
        page.MinimumSize = Size.Empty;
        page.FormBorderStyle = FormBorderStyle.None;
        page.Dock = DockStyle.Fill;
        page.StartPosition = FormStartPosition.Manual;
        pageHost.Controls.Add(page);
        page.BringToFront();
        page.Show();
    }

    private static Label TextLabel(string text, float size, Color color, bool bold = false) => new()
    {
        Text = text, AutoSize = true, ForeColor = color, UseMnemonic = false,   // show "&" literally
        Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
        BackColor = Color.Transparent
    };

    private static Button MakeButton(string text, bool primary = false)
    {
        var button = new Button { Text = text, Size = new Size(170, 38) };
        CrmTheme.StyleButton(button, primary ? CrmTheme.ButtonKind.Primary : CrmTheme.ButtonKind.Secondary);
        return button;
    }

    private RoundedCard Tile(string title, Control inner, Color? accent = null, Label? empty = null)
    {
        var p = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(S(6)), Padding = new Padding(S(16), S(12), S(16), S(14)) };
        var label = TextLabel(title, 9.5f, accent ?? White, true);
        label.AutoSize = false;
        label.Dock = DockStyle.Top;
        label.Height = S(30);
        label.TextAlign = ContentAlignment.MiddleLeft;
        p.Controls.Add(inner);
        if (empty != null) { p.Controls.Add(empty); empty.BringToFront(); }
        p.Controls.Add(label);
        return p;
    }

    // Places a list/grid next to its thin dark scrollbar.
    private Panel WithBar(Control inner, DarkScrollBar bar)
    {
        var host = new Panel { Dock = DockStyle.Fill, BackColor = CrmTheme.Panel, Margin = Padding.Empty };
        bar.Width = S(12);
        host.Controls.Add(inner);
        host.Controls.Add(bar);   // added last => docked first (right edge)
        return host;
    }

    private static TableLayoutPanel Row(int columns, params int[] widths)
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
        for (int i = 0; i < columns; i++) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, widths.Length == columns ? widths[i] : 100f / columns));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        return table;
    }

    // The board (heading, metrics, charts, tables) is built once and re-attached on every visit.
    private TableLayoutPanel BuildBoard()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
            Padding = new Padding(S(14), S(10), S(14), S(8)), BackColor = CrmTheme.Background
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, S(82)));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, S(140)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, S(34)));

        // Heading: title block on the left, period + refresh on the right.
        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var titles = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        var title = TextLabel("Business Overview", 22, White, true);
        title.Margin = new Padding(S(6), 0, 0, 0);
        var description = TextLabel("Live analytics from your PC Store CRM tenant database", 10, Muted);
        description.Margin = new Padding(S(8), S(2), 0, 0);
        titles.Controls.Add(title);
        titles.Controls.Add(description);
        var actions = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        refresh.Size = new Size(S(175), S(38));
        refresh.Margin = new Padding(0);
        actions.Controls.Add(period);
        actions.Controls.Add(refresh);
        heading.Controls.Add(titles, 0, 0);
        heading.Controls.Add(actions, 1, 0);

        var metricRow = Row(7);
        AddMetric(metricRow, 0, "CUSTOMERS", "customers", "", CrmTheme.Secondary);
        AddMetric(metricRow, 1, "ORDERS", "orders", "", CrmTheme.Accent);
        AddMetric(metricRow, 2, "ACTIVE PRODUCTS", "activeProducts", "", CrmTheme.Accent);
        AddMetric(metricRow, 3, "LOW STOCK", "lowStock", "", CrmTheme.Warning);
        AddMetric(metricRow, 4, "COMPLAINTS", "complaints", "", CrmTheme.Danger);
        AddMetric(metricRow, 5, "PAID SALES (PHP)", "paidSales", "₱", CrmTheme.Success);
        // Phase 10: average of the 1-5 star ratings customers actually gave on feedback ("No ratings yet" when none).
        AddMetric(metricRow, 6, "CUSTOMER RATING", "rating", "", CrmTheme.Warning);   // MDL2 "favorite star"

        var charts = Row(3, 43, 28, 29);
        charts.Controls.Add(Tile("SALES TREND  •  PAID ORDERS", salesChart, CrmTheme.Secondary), 0, 0);
        charts.Controls.Add(Tile("ORDER STATUS", orderChart, CrmTheme.Success), 1, 0);
        charts.Controls.Add(Tile("TOP INVENTORY STOCK", inventoryChart, CrmTheme.Secondary), 2, 0);

        PrepareGrid(recent);
        PrepareGrid(lowStock);
        activity.BackColor = CrmTheme.Panel;
        // BuildBoard runs once, so these scroll/hover hooks are attached exactly once.
        activityBar = DarkScrollBar.AttachTo(activity);
        var details = Row(3, 40, 36, 24);
        details.Controls.Add(Tile("RECENT SALES ORDERS", WithBar(recent, DarkScrollBar.AttachTo(recent)), null, recentEmpty), 0, 0);
        details.Controls.Add(Tile("LOW STOCK & OUT OF STOCK", WithBar(lowStock, DarkScrollBar.AttachTo(lowStock)), CrmTheme.Warning, lowStockEmpty), 1, 0);
        details.Controls.Add(Tile("RECENT ACTIVITY", WithBar(activity, activityBar), null, activityEmpty), 2, 0);

        footer.AutoSize = false;
        footer.Dock = DockStyle.Fill;
        footer.AutoEllipsis = true;
        footer.TextAlign = ContentAlignment.MiddleLeft;
        footer.Margin = new Padding(S(8), 0, 0, 0);

        layout.Controls.Add(heading, 0, 0);
        layout.Controls.Add(metricRow, 0, 1);
        layout.Controls.Add(charts, 0, 2);
        layout.Controls.Add(details, 0, 3);
        layout.Controls.Add(footer, 0, 4);
        return layout;
    }

    private void ShowHome()
    {
        CloseEmbeddedPage();
        body.Visible = true;
        body.BringToFront();
        HighlightSection("Dashboard");
        showingHome = true;
        body.SuspendLayout();
        board ??= BuildBoard();
        // Remove anything else (e.g. a placeholder page) before showing the board again.
        foreach (Control stale in body.Controls.Cast<Control>().Where(c => c != board).ToArray())
        {
            body.Controls.Remove(stale);
            stale.Dispose();
        }
        if (board.Parent != body) body.Controls.Add(board);
        // Below this size the board scrolls instead of squeezing the tables.
        body.AutoScrollMinSize = new Size(S(1240), S(840));
        body.ResumeLayout(true);
        _ = LoadAsync();
    }

    private void AddMetric(TableLayoutPanel layout, int index, string caption, string key, string icon, Color accent)
    {
        var card = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(S(6)), Padding = new Padding(S(16), S(14), S(10), S(10)) };
        var number = new Label
        {
            Text = "—", AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft, ForeColor = White, BackColor = Color.Transparent,
            Font = new Font("Segoe UI", key is "paidSales" or "rating" ? 17 : 24, FontStyle.Bold)
        };
        if (key == "rating")
        {
            // Second line under the value: "from N ratings" (or a hint when there are none).
            var detail = new Label
            {
                Text = "", AutoSize = false, Dock = DockStyle.Bottom, Height = S(18), AutoEllipsis = true,
                ForeColor = Muted, BackColor = Color.Transparent, Font = new Font("Segoe UI", 8.5f)
            };
            ratingDetail = detail;   // added after the value below, so it docks before the Fill value takes the space
        }
        var cap = new Label
        {
            Text = caption, AutoSize = false, Dock = DockStyle.Top, Height = S(20), AutoEllipsis = true,
            ForeColor = Muted, BackColor = Color.Transparent, Font = new Font("Segoe UI", 8, FontStyle.Bold)
        };
        var badgeRow = new Panel { Dock = DockStyle.Top, Height = S(42), BackColor = Color.Transparent };
        badgeRow.Controls.Add(new IconBadge(icon, accent, key != "paidSales") { Size = new Size(S(34), S(34)), Location = new Point(0, 0) });
        // Dock order: Fill first, then the top-docked pieces (last added is outermost).
        card.Controls.Add(number);
        if (key == "rating" && ratingDetail != null) card.Controls.Add(ratingDetail);
        card.Controls.Add(cap);
        card.Controls.Add(badgeRow);
        layout.Controls.Add(card, index, 0);
        values[key] = number;
    }

    private void PrepareGrid(DataGridView grid)
    {
        CrmTheme.Grid(grid);
        grid.Dock = DockStyle.Fill;
        grid.BackgroundColor = CrmTheme.Panel;
        grid.BorderStyle = BorderStyle.None;
        grid.DefaultCellStyle.BackColor = CrmTheme.Panel;
        grid.AlternatingRowsDefaultCellStyle.BackColor = CrmTheme.AltRow;
        grid.ColumnHeadersDefaultCellStyle.BackColor = CrmTheme.Background;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = CrmTheme.Background;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9);
        grid.ColumnHeadersHeight = S(34);
        grid.RowTemplate.Height = S(34);
        grid.DefaultCellStyle.Font = new Font("Segoe UI", 9.5f);
        grid.DefaultCellStyle.Padding = new Padding(S(4), 0, S(4), 0);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(S(4), 0, S(4), 0);
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.RowHeadersVisible = false;
        // Native scrollbars are replaced by a DarkScrollBar (see BuildBoard); no horizontal scrolling.
        grid.ScrollBars = ScrollBars.None;
        CrmTheme.DoubleBuffer(grid);
        CrmTheme.EnableRowHover(grid);
    }

    // Colours status cells; attached once in the constructor.
    private void FormatGridCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (sender is not DataGridView grid || e.RowIndex < 0 || e.ColumnIndex < 0) return;
        if (grid.Columns[e.ColumnIndex].DataPropertyName != "Status") return;
        var color = CrmTheme.StatusColor(e.Value?.ToString());
        e.CellStyle.ForeColor = color;
        e.CellStyle.SelectionForeColor = color;
        e.CellStyle.Font = statusFont;
    }

    // Sizes columns from their real content: short columns get exactly what their longest value
    // (or header) needs, so "OUT OF STOCK", totals and dates are never cut; the product name takes the rest.
    private void TidyColumns(DataGridView grid)
    {
        foreach (DataGridViewColumn column in grid.Columns)
        {
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            switch (column.DataPropertyName)
            {
                case "Order": column.HeaderText = "Order #"; break;
                case "Customer": column.HeaderText = "Customer #"; break;
                case "TotalPHP": column.HeaderText = "Total (PHP)"; break;
                case "Stock": column.DefaultCellStyle.Format = "0.##"; break;
                case "Status": column.DefaultCellStyle.Font = statusFont; break;   // measure with the bold font it is drawn in
            }
            if (column.DataPropertyName is "TotalPHP" or "Stock")
            {
                column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            }
        }
        foreach (DataGridViewColumn column in grid.Columns)
        {
            if (column.DataPropertyName == "Product")
            {
                column.MinimumWidth = S(120);
                column.FillWeight = 1000;          // absorbs all remaining width (truncated names show a cell tooltip)
                continue;
            }
            int need = column.GetPreferredWidth(DataGridViewAutoSizeColumnMode.AllCells, true) + S(6);
            column.MinimumWidth = Math.Max(S(48), need);
            column.FillWeight = Math.Max(1, need);   // spare width is shared in proportion to content
        }
    }

    private void DrawActivityItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || activity.Items[e.Index] is not ActivityItem item) return;
        var g = e.Graphics;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using (var back = new SolidBrush(selected ? CrmTheme.Hover : CrmTheme.Panel)) g.FillRectangle(back, e.Bounds);
        using (var line = new Pen(CrmTheme.Border)) g.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        var color = CrmTheme.StatusColor(item.Status);
        int pad = S(6);
        // Tinted circle with the icon, then two lines: full title on top, coloured status below,
        // so "Complaint #222" and "In Progress" both get the full card width.
        int circle = S(32);
        var circleRect = new Rectangle(e.Bounds.Left + pad, e.Bounds.Top + (e.Bounds.Height - circle) / 2, circle, circle);
        var oldMode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var tint = new SolidBrush(Color.FromArgb(45, color))) g.FillEllipse(tint, circleRect);
        g.SmoothingMode = oldMode;
        using (var icon = new Font("Segoe MDL2 Assets", S(14), GraphicsUnit.Pixel))
            TextRenderer.DrawText(g, item.Glyph, icon, circleRect, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        int textLeft = circleRect.Right + S(10);
        int textWidth = Math.Max(10, e.Bounds.Right - textLeft - pad);
        int half = e.Bounds.Height / 2;
        using (var titleFont = new Font("Segoe UI Semibold", 10f))
            TextRenderer.DrawText(g, item.Title, titleFont, new Rectangle(textLeft, e.Bounds.Top + S(4), textWidth, half - S(2)), CrmTheme.Text,
                TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, "●  " + (string.IsNullOrWhiteSpace(item.Status) ? "—" : item.Status), statusFont,
            new Rectangle(textLeft, e.Bounds.Top + half + S(1), textWidth, half - S(5)), color,
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    private void SetCharts(bool isLoading)
    {
        foreach (var chart in new[] { salesChart, orderChart, inventoryChart }) chart.Loading = isLoading;
    }

    private async Task LoadAsync()
    {
        if (!showingHome || loading || values.Count == 0) return;
        loading = true;
        refresh.Enabled = false;
        refresh.Text = "Refreshing…";
        footer.Text = "◌  Loading live data from the API…";
        footer.ForeColor = Muted;
        SetCharts(true);
        try
        {
            var prefix = $"tenant/{ApiClient.CompanyId}/reports/";
            using var overview = await LoadJson(prefix + "overview");
            using var sales = await LoadJson(prefix + "sales");
            using var stock = await LoadJson(prefix + "inventory");
            using var complaints = await LoadJson(prefix + "complaints");
            var o = overview.RootElement;
            foreach (var pair in values)
            {
                if (!o.TryGetProperty(pair.Key, out var value)) continue;
                pair.Value.Text = pair.Key == "paidSales" && value.TryGetDecimal(out var cash)
                    ? "₱" + cash.ToString("N0", CultureInfo.InvariantCulture) : value.ToString();
            }
            // Phase 10: company rating from the overview (scoped to this company by the API).
            var (ratingValue, ratingNote) = RatingSummary.Describe(o);
            if (values.TryGetValue("rating", out var ratingLabel))
            {
                ratingLabel.Text = ratingValue;
                ratingLabel.Font = new Font("Segoe UI", ratingValue.Contains('/') ? 17 : 12, FontStyle.Bold);
                ratingLabel.ForeColor = ratingValue.Contains('/') ? White : Muted;
            }
            if (ratingDetail != null) ratingDetail.Text = ratingNote;
            var saleRows = sales.RootElement.EnumerateArray().Select(x => x.Clone()).ToArray();
            var stockRows = stock.RootElement.EnumerateArray().Select(x => x.Clone()).ToArray();
            var complaintRows = complaints.RootElement.EnumerateArray().Select(x => x.Clone()).ToArray();
            int days = period.SelectedIndex switch { 0 => 7, 2 => 90, 3 => 3650, _ => 30 };
            var start = days == 3650 ? DateTime.MinValue : DateTime.Today.AddDays(-(days - 1));
            var salesInPeriod = saleRows.Where(x => Date(x, "orderDate") >= start).ToArray();
            var paidGroups = salesInPeriod.Where(x => IsPaid(Str(x, "status")))
                .GroupBy(x => Date(x, "orderDate").Date).OrderBy(x => x.Key).ToList();
            // "All time" can span years, so its labels include the year.
            var trend = paidGroups.Select(g => new ChartDatum(g.Key.ToString("MMM d, yyyy"), (float)g.Sum(x => Dec(x, "totalAmount")))).ToList();
            // Chart groups by actual dates. Empty days are inserted as zero, not estimated sales.
            if (days != 3650)
            {
                var totals = salesInPeriod.Where(x => IsPaid(Str(x, "status")))
                    .GroupBy(x => Date(x, "orderDate").Date).ToDictionary(g => g.Key, g => (float)g.Sum(x => Dec(x, "totalAmount")));
                trend = Enumerable.Range(0, days).Select(i => start.AddDays(i))
                    .Select(d => new ChartDatum(d.ToString("MMM d"), totals.TryGetValue(d, out float v) ? v : 0f)).ToList();
            }
            salesChart.EmptyText = "No paid sales in the selected period";
            // If orders exist but none fall in this window, say where the data actually is.
            if (trend.All(t => t.Value <= 0) && saleRows.Length > 0)
            {
                var dated = saleRows.Select(x => Date(x, "orderDate")).Where(d => d != DateTime.MinValue).ToArray();
                if (dated.Length > 0)
                    salesChart.EmptyText = $"No paid sales in this period.\nOrders on record: {dated.Min():MMM d, yyyy}" +
                        (dated.Min().Date == dated.Max().Date ? "" : $" – {dated.Max():MMM d, yyyy}") + ".\nChoose \"All time\" to see them.";
            }
            // All paid sales on one date (All time): a trend line would be misleading, so describe that single period.
            if (days == 3650)
            {
                // All time: pick summary / daily line / per-date bars / monthly line from the real dates.
                SalesTrend.Apply(salesChart, paidGroups.Select(g => (g.Key, g.Sum(x => Dec(x, "totalAmount")), g.Count())));
            }
            else
            {
                // 7 / 30 / 90 days: a dense daily window; empty days are real zeros (unchanged behaviour).
                salesChart.SinglePeriod = null;
                salesChart.Note = "";
                salesChart.MoneyValues = false;
                salesChart.Mode = ChartMode.Line;
                salesChart.Items = trend;
            }
            var statuses = salesInPeriod.GroupBy(x => Str(x, "status")).OrderByDescending(g => g.Count())
                .Select(g => new ChartDatum(g.Key, g.Count())).ToList();
            orderChart.EmptyText = "No orders in the selected period";
            orderChart.Items = statuses;
            inventoryChart.EmptyText = "No inventory records yet";
            inventoryChart.Items = stockRows.OrderByDescending(x => Dec(x, "quantityOnHand"))
                .Take(6).Select(x => new ChartDatum(Str(x, "productName"), (float)Dec(x, "quantityOnHand"))).ToList();
            var recentRows = saleRows.Take(8).Select(x => new
            {
                Order = Int(x, "orderId"), Customer = Int(x, "customerId"),
                Date = Date(x, "orderDate").ToString("MMM d, yyyy"),
                TotalPHP = Dec(x, "totalAmount").ToString("N2"), Status = Str(x, "status")
            }).ToList();
            recent.DataSource = recentRows;
            recentEmpty.Text = "No sales orders yet.";
            recentEmpty.Visible = recentRows.Count == 0;
            var lowRows = stockRows.Where(x => Str(x, "status") != "IN STOCK")
                .OrderBy(x => Dec(x, "quantityOnHand")).Take(8)
                .Select(x => new { Product = Str(x, "productName"), Stock = Dec(x, "quantityOnHand"), Status = Str(x, "status") }).ToList();
            lowStock.DataSource = lowRows;
            lowStockEmpty.Text = stockRows.Length == 0 ? "No inventory records yet." : "All items are sufficiently stocked.";
            lowStockEmpty.Visible = lowRows.Count == 0;
            activity.Items.Clear();
            foreach (var item in saleRows.Take(4))
                activity.Items.Add(new ActivityItem("", $"Order #{Int(item, "orderId")}", Str(item, "status")));
            foreach (var item in complaintRows.Take(4))
                activity.Items.Add(new ActivityItem("", $"Complaint #{Int(item, "complaintId")}", Str(item, "status")));
            activityEmpty.Visible = activity.Items.Count == 0;
            activityBar?.Resync?.Invoke();
            footer.Text = $"●  API connected  •  Company {ApiClient.CompanyId}  •  Updated {DateTime.Now:h:mm tt}  •  Sample records, if seeded, are demonstration data.";
            footer.ForeColor = CrmTheme.Success;
        }
        catch (Exception ex)
        {
            footer.Text = "⚠  Dashboard data unavailable: " + ex.Message;
            footer.ForeColor = CrmTheme.Warning;
            // Error state: explain in the empty areas instead of leaving them blank.
            const string failed = "Data unavailable. Check the API connection, then press Refresh.";
            foreach (var chart in new[] { salesChart, orderChart, inventoryChart }) if (chart.Items.Count == 0) chart.EmptyText = failed;
            if (recent.Rows.Count == 0) { recentEmpty.Text = failed; recentEmpty.Visible = true; }
            if (lowStock.Rows.Count == 0) { lowStockEmpty.Text = failed; lowStockEmpty.Visible = true; }
            if (activity.Items.Count == 0) { activityEmpty.Text = failed; activityEmpty.Visible = true; }
        }
        finally
        {
            SetCharts(false);
            refresh.Text = RefreshText;
            refresh.Enabled = true; loading = false;
        }
    }

    private static async Task<JsonDocument> LoadJson(string path)
    {
        using var response = await ApiClient.Http.GetAsync(path);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }
    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ToString() : "";
    private static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetInt32(out var n) ? n : 0;
    private static decimal Dec(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetDecimal(out var n) ? n : 0;
    private static DateTime Date(JsonElement e, string name) => DateTime.TryParse(Str(e, name), out var d) ? d : DateTime.MinValue;
    private static bool IsPaid(string status) => string.Equals(status, "Paid", StringComparison.OrdinalIgnoreCase) || string.Equals(status, "Delivered", StringComparison.OrdinalIgnoreCase);

    private void Logout()
    {
        CloseEmbeddedPage();
        ApiClient.Logout();
        Hide();
        login.Show();
        loggingOut = true;
        Close();
    }
}

// Phase 10: dashboard text for the company rating (reports/overview: ratingAverage, ratingCount).
internal static class RatingSummary
{
    internal static (string Value, string Detail) Describe(JsonElement overview)
    {
        int count = overview.TryGetProperty("ratingCount", out var c) && c.TryGetInt32(out var n) ? n : 0;
        decimal? average = overview.TryGetProperty("ratingAverage", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetDecimal() : null;
        if (count == 0 || average is null) return ("No ratings yet", "Ratings appear when customers rate their feedback");
        var value = Math.Round(average.Value, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture) + " / 5";
        return (value, $"★ average of {count:N0} customer rating{(count == 1 ? "" : "s")}");
    }
}

internal enum ChartMode { Line, Donut, Bars }
internal sealed record ChartDatum(string Label, float Value);
internal sealed record SinglePeriod(string Date, decimal Total, int Orders);

// Chooses an honest presentation for "paid sales over time" from the actual order dates:
//  • 0 dates  → empty state            • 1 date → single-date summary (no fake trend)
//  • dates close together (gaps ≤ 31 days, span ≤ 120 days) → daily line, missing days are real zeros
//  • few dates far apart (≤ 8)          → one bar per actual date, with an explanatory note
//  • many dates spread out              → monthly line (zero-filled months), yearly if > 36 months
// Nothing is estimated or interpolated; every value is a sum of real paid/delivered orders.
internal static class SalesTrend
{
    internal static void Apply(SparkChart chart, IEnumerable<(DateTime Date, decimal Total, int Orders)> paidByDate)
    {
        var days = paidByDate.Where(d => d.Date != DateTime.MinValue)
            .GroupBy(d => d.Date.Date)
            .Select(g => (Date: g.Key, Total: g.Sum(x => x.Total), Orders: g.Sum(x => x.Orders)))
            .OrderBy(d => d.Date).ToList();
        chart.SinglePeriod = null;
        chart.Note = "";
        chart.MoneyValues = false;
        chart.Mode = ChartMode.Line;
        if (days.Count == 0) { chart.Items = new(); return; }
        if (days.Count == 1)
        {
            chart.SinglePeriod = new SinglePeriod(days[0].Date.ToString("MMMM d, yyyy"), days[0].Total, days[0].Orders);
            chart.Items = new() { new ChartDatum(days[0].Date.ToString("MMM d, yyyy"), (float)days[0].Total) };
            return;
        }
        int maxGap = days.Zip(days.Skip(1), (a, b) => (b.Date - a.Date).Days).Max();
        int span = (days[^1].Date - days[0].Date).Days;
        if (maxGap <= 31 && span <= 120)
        {
            var totals = days.ToDictionary(d => d.Date, d => (float)d.Total);
            chart.Items = Enumerable.Range(0, span + 1).Select(i => days[0].Date.AddDays(i))
                .Select(d => new ChartDatum(d.ToString("MMM d, yyyy"), totals.TryGetValue(d, out var v) ? v : 0f)).ToList();
            return;
        }
        if (days.Count <= 8)
        {
            chart.Mode = ChartMode.Bars;
            chart.MoneyValues = true;
            chart.Note = $"Paid sales exist on only {days.Count} dates that are far apart ({days[0].Date:MMM yyyy} – {days[^1].Date:MMM yyyy}), so totals are shown per date instead of a trend line.";
            chart.Items = days.Select(d => new ChartDatum(d.Date.ToString("MMM d, yyyy"), (float)d.Total)).ToList();
            return;
        }
        var first = new DateTime(days[0].Date.Year, days[0].Date.Month, 1);
        var last = new DateTime(days[^1].Date.Year, days[^1].Date.Month, 1);
        int months = (last.Year - first.Year) * 12 + last.Month - first.Month + 1;
        if (months <= 36)
        {
            var byMonth = days.GroupBy(d => new DateTime(d.Date.Year, d.Date.Month, 1)).ToDictionary(g => g.Key, g => (float)g.Sum(x => x.Total));
            chart.Items = Enumerable.Range(0, months).Select(i => first.AddMonths(i))
                .Select(m => new ChartDatum(m.ToString("MMM yyyy"), byMonth.TryGetValue(m, out var v) ? v : 0f)).ToList();
        }
        else
        {
            var byYear = days.GroupBy(d => d.Date.Year).ToDictionary(g => g.Key, g => (float)g.Sum(x => x.Total));
            chart.Items = Enumerable.Range(first.Year, last.Year - first.Year + 1)
                .Select(y => new ChartDatum(y.ToString(), byYear.TryGetValue(y, out var v) ? v : 0f)).ToList();
        }
    }
}
internal sealed record ActivityItem(string Glyph, string Title, string Status)
{
    public override string ToString() => $"{Title} • {Status}";
}

// Pure WinForms / GDI+ charts: no charting NuGet package or database schema changes required.
internal sealed class SparkChart : Control
{
    private List<ChartDatum> items = new();
    private int hoverIndex = -1;
    private string emptyText = "No data for the selected period";
    private bool isLoading;
    // Runtime chart data and display mode must not be serialized by the WinForms designer.
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public List<ChartDatum> Items { get => items; set { items = value ?? new(); hoverIndex = -1; Invalidate(); } }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public ChartMode Mode { get; set; }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string EmptyText { get => emptyText; set { emptyText = value; Invalidate(); } }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Loading { get => isLoading; set { isLoading = value; Invalidate(); } }

    // Caption under the donut total (dashboard keeps the original "ORDERS").
    private string centerCaption = "ORDERS";
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string CenterCaption { get => centerCaption; set { centerCaption = value; Invalidate(); } }

    // Bars mode: optional explanatory note, and peso formatting for values.
    private string note = "";
    private bool moneyValues;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Note { get => note; set { note = value ?? ""; Invalidate(); } }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool MoneyValues { get => moneyValues; set { moneyValues = value; Invalidate(); } }

    // When every paid order shares one date, the line chart shows this summary instead of a one-point "trend".
    private SinglePeriod? singlePeriod;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal SinglePeriod? SinglePeriod { get => singlePeriod; set { singlePeriod = value; hoverIndex = -1; Invalidate(); } }

    private static readonly Color[] Palette = {
        // Theme-aligned series colours, distinguishable on white.
        CrmTheme.Accent, Color.FromArgb(22, 128, 82),
        Color.FromArgb(202, 111, 13), Color.FromArgb(190, 45, 70),
        Color.FromArgb(139, 92, 246), Color.FromArgb(14, 116, 144) };
    public SparkChart() { DoubleBuffered = true; ResizeRedraw = true; BackColor = CrmTheme.Panel; ForeColor = CrmTheme.Text; }

    private float K => DeviceDpi / 96f;

    private static string Money(float v) =>
        v >= 1_000_000f ? "₱" + (v / 1_000_000f).ToString("0.#") + "M"
        : v >= 1_000f ? "₱" + (v / 1_000f).ToString("0.#") + "k"
        : "₱" + v.ToString("0");

    private bool TryLine(out Rectangle rect, out PointF[] points, out float max)
    {
        float k = K;
        rect = new Rectangle((int)(54 * k), (int)(12 * k), Math.Max(30, Width - (int)(70 * k)), Math.Max(30, Height - (int)(46 * k)));
        max = items.Count == 0 ? 1 : Math.Max(1, items.Max(x => x.Value));
        float m = max; var r = rect;
        points = items.Select((v, i) => new PointF(r.Left + r.Width * i / Math.Max(1f, items.Count - 1f), r.Bottom - v.Value / m * r.Height)).ToArray();
        return items.Count > 0;
    }

    private void DrawSinglePeriod(Graphics g, SinglePeriod info, float k)
    {
        using var caption = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        using var dateFont = new Font("Segoe UI", 15f, FontStyle.Bold);
        using var big = new Font("Segoe UI", 24f, FontStyle.Bold);
        using var body = new Font("Segoe UI", 10f);
        using var note = new Font("Segoe UI", 9f);
        int x = (int)(10 * k), w = Width - x * 2;
        var flags = TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
        int y = Math.Max((int)(4 * k), (Height - (int)(218 * k)) / 2);
        TextRenderer.DrawText(g, "ALL PAID SALES FALL ON ONE DATE", caption, new Rectangle(x, y, w, (int)(18 * k)), CrmTheme.Muted, flags);
        y += (int)(24 * k);
        TextRenderer.DrawText(g, info.Date, dateFont, new Rectangle(x, y, w, (int)(30 * k)), CrmTheme.Text, flags);
        y += (int)(38 * k);
        TextRenderer.DrawText(g, "₱" + info.Total.ToString("N0", CultureInfo.InvariantCulture), big, new Rectangle(x, y, w, (int)(44 * k)), CrmTheme.Secondary, flags);
        y += (int)(50 * k);
        var avg = info.Orders > 0 ? info.Total / info.Orders : 0;
        TextRenderer.DrawText(g, $"{info.Orders:N0} paid / delivered order(s)   •   avg ₱{avg:N0} per order", body, new Rectangle(x, y, w, (int)(22 * k)), CrmTheme.Text, flags);
        y += (int)(32 * k);
        // Thin accent rule + explanation so this is not mistaken for a trend.
        using (var rule = new Pen(Color.FromArgb(120, CrmTheme.Accent), 2 * k)) g.DrawLine(rule, x, y, x + Math.Min(w, (int)(60 * k)), y);
        y += (int)(10 * k);
        TextRenderer.DrawText(g, "All of these orders share one date, so a trend line is not drawn. A trend appears once paid orders exist on more than one date.",
            note, new Rectangle(x, y, w, Math.Max((int)(36 * k), Height - y - (int)(4 * k))), CrmTheme.Muted, TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Mode != ChartMode.Line || singlePeriod != null ||!TryLine(out _, out var pts, out _) || items.All(x => x.Value <= 0)) return;
        int nearest = 0; float best = float.MaxValue;
        for (int i = 0; i < pts.Length; i++)
        {
            float d = Math.Abs(pts[i].X - e.X);
            if (d < best) { best = d; nearest = i; }
        }
        if (nearest != hoverIndex) { hoverIndex = nearest; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (hoverIndex != -1) { hoverIndex = -1; Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var g = e.Graphics;
        float k = K;
        using var font = new Font("Segoe UI", 9);
        using var small = new Font("Segoe UI", 8);
        if (isLoading && (items.Count == 0 || items.All(x => x.Value <= 0)))
        {
            TextRenderer.DrawText(g, "Loading…", font, ClientRectangle, CrmTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        if (items.Count == 0 || items.All(x => x.Value <= 0))
        {
            TextRenderer.DrawText(g, emptyText, font, ClientRectangle, CrmTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }
        if (Mode == ChartMode.Line && singlePeriod != null)
        {
            DrawSinglePeriod(g, singlePeriod, k);
        }
        else if (Mode == ChartMode.Line)
        {
            TryLine(out var rect, out var points, out var max);
            using var grid = new Pen(CrmTheme.Border) { DashStyle = DashStyle.Dash };
            for (int s = 0; s <= 4; s++)
            {
                float y = rect.Bottom - rect.Height * s / 4f;
                g.DrawLine(grid, rect.Left, y, rect.Right, y);
                TextRenderer.DrawText(g, Money(max * s / 4f), small, new Rectangle(0, (int)y - (int)(8 * k), rect.Left - (int)(6 * k), (int)(16 * k)), CrmTheme.Muted,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            if (points.Length > 1)
            {
                var area = points.Concat(new[] { new PointF(points[^1].X, rect.Bottom), new PointF(points[0].X, rect.Bottom) }).ToArray();
                using var fill = new LinearGradientBrush(rect, Color.FromArgb(90, CrmTheme.Accent), Color.FromArgb(0, CrmTheme.Accent), 90f);
                g.FillPolygon(fill, area);
                using var line = new Pen(CrmTheme.Secondary, 2.6f * k) { LineJoin = LineJoin.Round };
                g.DrawLines(line, points);
            }
            using (var dot = new SolidBrush(CrmTheme.Secondary))
            {
                float r = 3.5f * k;
                var last = points[^1];
                g.FillEllipse(dot, last.X - r, last.Y - r, r * 2, r * 2);
            }
            int stride = Math.Max(1, items.Count / 6);
            foreach (int i in Enumerable.Range(0, points.Length).Where(i => i % stride == 0 || i == points.Length - 1))
            {
                if (i == points.Length - 1 && i % stride != 0 && points.Length - 1 - (i / stride) * stride < stride / 2 + 1) continue;
                TextRenderer.DrawText(g, items[i].Label, small, new Rectangle((int)points[i].X - (int)(30 * k), rect.Bottom + (int)(6 * k), (int)(60 * k), (int)(16 * k)), CrmTheme.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
            }
            if (hoverIndex >= 0 && hoverIndex < points.Length)
            {
                var p = points[hoverIndex];
                using var guide = new Pen(Color.FromArgb(120, CrmTheme.Secondary)) { DashStyle = DashStyle.Dot };
                g.DrawLine(guide, p.X, rect.Top, p.X, rect.Bottom);
                float r = 5 * k;
                using (var ring = new SolidBrush(CrmTheme.Panel)) g.FillEllipse(ring, p.X - r, p.Y - r, r * 2, r * 2);
                using (var pen = new Pen(CrmTheme.Secondary, 2 * k)) g.DrawEllipse(pen, p.X - r, p.Y - r, r * 2, r * 2);
                var text = items[hoverIndex].Label + "\n₱" + items[hoverIndex].Value.ToString("N2");
                var size = TextRenderer.MeasureText(g, text, small);
                var tip = new Rectangle((int)(p.X - size.Width / 2f - 8 * k), (int)(p.Y - size.Height - 22 * k), size.Width + (int)(16 * k), size.Height + (int)(8 * k));
                tip.X = Math.Max(0, Math.Min(tip.X, Width - tip.Width));
                if (tip.Y < 0) tip.Y = (int)(p.Y + 12 * k);
                using var tipPath = CrmTheme.RoundedPath(tip, 6 * k);
                using (var tipFill = new SolidBrush(CrmTheme.Sidebar)) g.FillPath(tipFill, tipPath);
                using (var tipBorder = new Pen(CrmTheme.Secondary)) g.DrawPath(tipBorder, tipPath);
                TextRenderer.DrawText(g, text, small, tip, CrmTheme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
        else if (Mode == ChartMode.Donut)
        {
            float total = items.Sum(x => Math.Max(0, x.Value));
            int diam = Math.Min(Math.Max(60, Height - (int)(24 * k)), Math.Max(60, Width / 2));
            var ring = new Rectangle((int)(6 * k), (Height - diam) / 2, diam, diam);
            float thickness = Math.Max(10, diam / 7f);
            var colors = new List<Color>();
            for (int i = 0; i < items.Count; i++)
            {
                // Known statuses keep their own colour (Paid green, Pending amber, Delivered blue,
                // Processing violet, Cancelled red); chart and legend share this single list.
                var c = CrmTheme.StatusColor(items[i].Label);
                if (colors.Any(x => x.ToArgb() == c.ToArgb()))
                    c = Palette.Concat(new[] { Color.FromArgb(244, 114, 182), Color.FromArgb(148, 163, 184) })
                        .FirstOrDefault(p => colors.All(x => x.ToArgb() != p.ToArgb()));
                colors.Add(c);
            }
            using (var track = new Pen(CrmTheme.Border, thickness))
                g.DrawEllipse(track, Rectangle.Inflate(ring, -(int)(thickness / 2 + 2), -(int)(thickness / 2 + 2)));
            float start = -90;
            for (int i = 0; i < items.Count; i++)
            {
                float sweep = Math.Max(0, items[i].Value) / total * 360;
                if (sweep <= 0) continue;
                using var p = new Pen(colors[i], thickness);
                g.DrawArc(p, Rectangle.Inflate(ring, -(int)(thickness / 2 + 2), -(int)(thickness / 2 + 2)), start, Math.Min(sweep, 359.9f));
                start += sweep;
            }
            using var big = new Font("Segoe UI", 17, FontStyle.Bold);
            var inner = new Rectangle(ring.X, ring.Y + (int)(8 * k), ring.Width, ring.Height - (int)(16 * k));
            TextRenderer.DrawText(g, ((int)total).ToString(), big, inner, CrmTheme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, centerCaption, small, new Rectangle(ring.X, ring.Y + ring.Height / 2 + (int)(14 * k), ring.Width, (int)(16 * k)), CrmTheme.Muted, TextFormatFlags.HorizontalCenter);
            float y = Math.Max(10 * k, (Height - Math.Min(6, items.Count) * 30 * k) / 2);
            for (int i = 0; i < Math.Min(6, items.Count); i++)
            {
                using var dot = new SolidBrush(colors[i]);
                g.FillEllipse(dot, diam + 22 * k, y + 8 * k, 10 * k, 10 * k);
                var legend = new Rectangle((int)(diam + 38 * k), (int)y, Math.Max(20, Width - diam - (int)(43 * k)), (int)(26 * k));
                var pct = (items[i].Value / total * 100).ToString("0") + "%";
                TextRenderer.DrawText(g, items[i].Label, small, new Rectangle(legend.X, legend.Y, Math.Max(10, legend.Width - (int)(80 * k)), legend.Height), CrmTheme.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                // Count and share, right-aligned so the legend stays readable and aligned.
                TextRenderer.DrawText(g, $"{items[i].Value:0}  ·  {pct}", small, legend, CrmTheme.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                y += 30 * k;
            }
        }
        else
        {
            // Optional explanatory note under the bars (e.g. why per-date bars replace a trend line).
            int noteHeight = 0;
            if (note.Length > 0)
            {
                noteHeight = (int)(40 * k);
                TextRenderer.DrawText(g, note, small, new Rectangle(0, Height - noteHeight, Width, noteHeight), CrmTheme.Muted,
                    TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            }
            float max = Math.Max(1, items.Max(x => x.Value));
            int nameWidth = Math.Min((int)(130 * k), Width / 3);
            int valueWidth = (int)((moneyValues ? 62 : 46) * k);
            int step = Math.Max((int)(26 * k), (Height - noteHeight - (int)(10 * k)) / Math.Max(1, items.Count));
            for (int i = 0; i < items.Count; i++)
            {
                int y = (int)(6 * k) + i * step;
                TextRenderer.DrawText(g, items[i].Label, small, new Rectangle(0, y, nameWidth - 4, (int)(24 * k)), CrmTheme.Text, TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
                int available = Math.Max(15, Width - nameWidth - valueWidth - (int)(4 * k));
                float barHeight = 12 * k;
                float barY = y + (24 * k - barHeight) / 2;
                using (var trackPath = CrmTheme.RoundedPath(new RectangleF(nameWidth, barY, available, barHeight), barHeight / 2))
                using (var trackBrush = new SolidBrush(CrmTheme.Border)) g.FillPath(trackBrush, trackPath);
                float fillWidth = Math.Max(barHeight, available * Math.Max(0, items[i].Value) / max);
                using (var fillPath = CrmTheme.RoundedPath(new RectangleF(nameWidth, barY, fillWidth, barHeight), barHeight / 2))
                using (var fillBrush = new SolidBrush(CrmTheme.Accent)) g.FillPath(fillBrush, fillPath);
                var valueText = moneyValues ? Money(items[i].Value) : items[i].Value.ToString("0.#");
                TextRenderer.DrawText(g, valueText, small, new Rectangle(nameWidth + available + 4, y, valueWidth, (int)(24 * k)), CrmTheme.Text, TextFormatFlags.VerticalCenter);
            }
        }
    }
}
