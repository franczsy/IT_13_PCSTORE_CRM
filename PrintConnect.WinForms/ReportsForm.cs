using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PrintConnect.WinForms;

// Phase 7 reporting: read-only, live data from the authenticated tenant API.
// KPI cards use reports/overview; charts use reports/sales, reports/inventory and reports/complaints.
public sealed class ReportsForm : Form
{
    private readonly ComboBox reportType = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly Button refresh = new() { Text = "Refresh", Width = 100, Height = 32 };
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect
    };
    private readonly Label status = new() { AutoSize = true, Text = "Select a report." };
    private readonly Label overview = new()
    {
        Dock = DockStyle.Top, Height = 78, Padding = new Padding(12),
        Font = new Font("Segoe UI", 10), Text = "Loading business overview..."
    };

    // UI-only additions.
    private readonly Dictionary<string, Label> kpis = new();
    private readonly List<Control> kpiCards = new();
    private readonly TableLayoutPanel kpiTable = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = Padding.Empty };
    private TableLayoutPanel? board;
    private readonly SparkChart orderChart = new() { Dock = DockStyle.Fill, Mode = ChartMode.Donut, CenterCaption = "ORDERS" };
    private readonly SparkChart stockChart = new() { Dock = DockStyle.Fill, Mode = ChartMode.Donut, CenterCaption = "PRODUCTS" };
    private readonly SparkChart complaintChart = new() { Dock = DockStyle.Fill, Mode = ChartMode.Donut, CenterCaption = "COMPLAINTS" };
    private readonly SparkChart salesChart = new() { Dock = DockStyle.Fill, Mode = ChartMode.Line };
    private readonly TextBox reportSearch = new() { PlaceholderText = "Search this report…" };
    private readonly Label tableState = CrmTheme.EmptyState("");
    private readonly Label updated = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9) };
    private JsonElement[] currentItems = Array.Empty<JsonElement>();
    private string currentReport = "inventory";
    private bool chartsStale = true;
    private bool loadedOnce;

    // Advanced filtering (Apply / Reset). Date range = charts + table; status = table only.
    private readonly FilterBar reportFilters = new() { BackColor = CrmTheme.Background };
    private DateRangeFilter dateRange = null!;
    private ComboBox tableStatus = null!;
    private readonly Label appliedLabel = new() { AutoSize = true, Font = new Font("Segoe UI", 9, FontStyle.Bold), ForeColor = CrmTheme.Muted, Margin = new Padding(4, 10, 0, 0) };
    private Func<DateTime, bool> appliedDate = _ => true;
    private string appliedDateText = "All time";
    private string? appliedStatus;
    private JsonElement[]? salesRows, stockRows, complaintRows;
    private bool salesFailed, stockFailed, complaintsFailed;
    private readonly Dictionary<SparkChart, (Label Label, string Title, bool DateAware)> chartTitles = new();

    private int S(int value) => CrmTheme.Px(this, value);

    // Friendly header text for the API's JSON property names.
    private static readonly Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["productId"] = "ID", ["productCode"] = "Product Code", ["productName"] = "Product Name",
        ["quantityOnHand"] = "Qty on Hand", ["reorderLevel"] = "Reorder Level", ["status"] = "Status",
        ["complaintId"] = "Complaint #", ["customerName"] = "Customer", ["subject"] = "Subject", ["createdAt"] = "Date Filed",
        ["orderId"] = "Order #", ["customerId"] = "Customer #", ["orderDate"] = "Order Date", ["totalAmount"] = "Total (PHP)",
        // Phase 9: staff performance
        ["staffName"] = "Team Member", ["role"] = "Role", ["ordersRecorded"] = "Orders", ["salesValue"] = "Sales (PHP)",
        ["ordersCancelledOrRejected"] = "Cancelled / Rejected", ["customersRegistered"] = "Customers Registered",
        ["leadsAssigned"] = "Leads", ["leadsOpen"] = "Open Leads", ["leadsWon"] = "Won", ["leadsLost"] = "Lost",
        ["followUpsOpen"] = "Open Follow-ups", ["followUpsOverdue"] = "Overdue", ["followUpsCompleted"] = "Follow-ups Done",
        ["returnsHandled"] = "Returns Handled",
    };

    public ReportsForm()
    {
        Text = "PC Store CRM | Reports";
        Size = new Size(1040, 670);
        StartPosition = FormStartPosition.CenterParent;
        Font = new Font("Segoe UI", 10);
        BackColor = CrmTheme.Background;
        ForeColor = CrmTheme.Text;
        CrmTheme.ModernGrid(grid);
        CrmTheme.StyleDropDown(reportType);
        reportType.ItemHeight = S(34);
        reportType.Width = S(190);
        refresh.Text = "↻  Refresh";
        CrmTheme.StyleButton(refresh, CrmTheme.ButtonKind.Primary);
        refresh.Size = new Size(S(130), S(40));
        status.ForeColor = CrmTheme.Muted;
        overview.ForeColor = CrmTheme.Text;
        overview.BackColor = CrmTheme.Panel;
        reportType.Items.AddRange(new object[] { "Inventory", "Complaints", "Sales" });
        // Phase 9: Admin oversight of staff performance (recorded activity only). Managers see the other reports.
        if (Phase8Ui.IsAdmin) reportType.Items.Add("Staff Performance");
        reportType.SelectedIndex = 0;

        board = BuildBoard();
        Controls.Add(board);

        refresh.Click += async (_, _) => { chartsStale = true; await ReloadAsync(); };
        reportType.SelectedIndexChanged += async (_, _) => await ReloadAsync();
        reportSearch.TextChanged += (_, _) => ShowTable();
        grid.DataBindingComplete += (_, _) => TidyColumns();
        grid.CellFormatting += FormatReportCell;
        grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && string.Equals(grid.Columns[e.ColumnIndex].Name, "status", StringComparison.OrdinalIgnoreCase))
                CrmTheme.PaintStatusPill(e, CrmTheme.StatusColor(e.FormattedValue?.ToString()));
        };
        grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            var cell = grid[e.ColumnIndex, e.RowIndex];
            if (cell.PreferredSize.Width > grid.Columns[e.ColumnIndex].Width) e.ToolTipText = cell.FormattedValue?.ToString() ?? "";
        };
        Shown += async (_, _) => await ReloadAsync();
    }

    private TableLayoutPanel BuildBoard()
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(S(24), S(16), S(24), S(18)), BackColor = CrmTheme.Background };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, S(76)));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, S(96)));   // KPIs (height set by LayoutKpis)
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));          // filters
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 44));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 56));

        // Header: title left; refresh + last update right.
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var titles = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        titles.Controls.Add(new Label { Text = "Reports & Analytics", UseMnemonic = false, AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 22, FontStyle.Bold), Location = new Point(0, 0) });
        titles.Controls.Add(new Label { Text = "KPI cards and Inventory Stock show current totals. The date filter applies to the other charts and the report table.", AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 10), Location = new Point(S(3), S(46)) });
        var right = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Anchor = AnchorStyles.Right | AnchorStyles.Top, Margin = new Padding(0, S(4), 0, 0) };
        refresh.Margin = Padding.Empty;
        updated.Margin = new Padding(0, S(6), 0, 0);
        right.Controls.Add(refresh);
        right.Controls.Add(updated);
        header.Controls.Add(titles, 0, 0);
        header.Controls.Add(right, 1, 0);

        // KPI cards (values from reports/overview).
        var defs = new[]
        {
            ("CUSTOMERS", "customers", CrmTheme.Secondary), ("ORDERS", "orders", CrmTheme.Accent),
            ("ACTIVE PRODUCTS", "activeProducts", CrmTheme.Violet), ("PAID SALES (PHP)", "paidSales", CrmTheme.Success),
            ("LOW STOCK", "lowStock", CrmTheme.Warning), ("OUT OF STOCK", "outOfStock", CrmTheme.Danger),
            ("COMPLAINTS", "complaints", CrmTheme.Danger), ("OPEN COMPLAINTS", "openComplaints", CrmTheme.Warning),
        };
        foreach (var (caption, key, accent) in defs) kpiCards.Add(KpiCard(caption, key, accent));
        layout.Resize += (_, _) => LayoutKpis(layout);

        // Charts.
        var charts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0, S(12), 0, S(12)) };
        foreach (var w in new[] { 31f, 23f, 23f, 23f }) charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, w));
        charts.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        charts.Controls.Add(ChartTile("SALES TREND  •  PAID ORDERS", salesChart, CrmTheme.Secondary, true, false), 0, 0);
        charts.Controls.Add(ChartTile("ORDER STATUS", orderChart, CrmTheme.Success, false, false), 1, 0);
        charts.Controls.Add(ChartTile("INVENTORY STOCK  •  CURRENT", stockChart, CrmTheme.Warning, false, false), 2, 0);
        charts.Controls.Add(ChartTile("COMPLAINTS BY STATUS", complaintChart, CrmTheme.Danger, false, true), 3, 0);

        // Filters: date range (charts + table) and table status, applied with the Apply button.
        reportFilters.Padding = new Padding(0, S(10), 0, 0);
        dateRange = reportFilters.AddDateRange("Date range (charts + table)");
        tableStatus = reportFilters.AddChoice("Table status", new[] { "All statuses" }, 150);
        reportFilters.AddButton("Apply", true, ApplyFilters);
        reportFilters.AddResetButton(ApplyFilters);
        reportFilters.Controls.Add(appliedLabel);
        reportFilters.FiltersChanged += (_, _) =>
        {
            appliedLabel.Text = "●  Filter changes not applied yet – press Apply";
            appliedLabel.ForeColor = CrmTheme.Warning;
        };
        UpdateAppliedLabel();

        // Report table card: type selection (existing), search, grid, footer.
        var card = new RoundedCard { Dock = DockStyle.Fill, Padding = new Padding(S(16), S(12), S(12), S(8)), Margin = Padding.Empty };
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(60), FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = CrmTheme.Panel, Padding = new Padding(0, 0, 0, S(12)) };
        toolbar.Paint += (_, e) => { using var pen = new Pen(CrmTheme.Border); e.Graphics.DrawLine(pen, 0, toolbar.Height - S(4), toolbar.Width, toolbar.Height - S(4)); };
        toolbar.Controls.Add(new Label { Text = "REPORT TYPE", AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Margin = new Padding(0, S(12), S(10), 0) });
        reportType.Margin = new Padding(0, 0, S(16), 0);
        toolbar.Controls.Add(reportType);
        toolbar.Controls.Add(new SearchField(reportSearch) { Width = S(320), Margin = Padding.Empty });

        var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = CrmTheme.Panel };
        var bar = DarkScrollBar.AttachTo(grid);
        bar.Width = S(12);
        tableState.Font = new Font("Segoe UI", 10.5f);
        gridHost.Controls.Add(grid);
        gridHost.Controls.Add(tableState);
        gridHost.Controls.Add(bar);
        SetTableState("Loading report…");
        var footer = new Panel { Dock = DockStyle.Bottom, Height = S(30), Padding = new Padding(S(2), S(8), 0, 0), BackColor = CrmTheme.Panel };
        status.Dock = DockStyle.Left;
        footer.Controls.Add(status);
        card.Controls.Add(gridHost);
        card.Controls.Add(footer);
        card.Controls.Add(toolbar);

        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(kpiTable, 0, 1);
        layout.Controls.Add(reportFilters, 0, 2);
        layout.Controls.Add(charts, 0, 3);
        layout.Controls.Add(card, 0, 4);
        LayoutKpis(layout);
        return layout;
    }

    // 4 x 2 by default; a single row of 8 only when every caption and value fits without truncation.
    private void LayoutKpis(TableLayoutPanel layout)
    {
        int width = layout.ClientSize.Width - layout.Padding.Horizontal;
        int columns = 4;
        if (width > 0)
        {
            using var capFont = new Font("Segoe UI", 8, FontStyle.Bold);
            int longestCaption = kpiCards.SelectMany(c => c.Controls.OfType<Label>())
                .Where(l => l.Dock == DockStyle.Top)
                .Max(l => TextRenderer.MeasureText(l.Text, capFont).Width);
            int perCard = width / 8 - S(10) - S(22);   // margins + card padding
            if (perCard >= Math.Max(longestCaption, S(150))) columns = 8;
        }
        if (kpiTable.ColumnCount == columns && kpiTable.Controls.Count == kpiCards.Count) return;
        kpiTable.SuspendLayout();
        kpiTable.Controls.Clear();
        kpiTable.ColumnStyles.Clear();
        kpiTable.RowStyles.Clear();
        kpiTable.ColumnCount = columns;
        kpiTable.RowCount = kpiCards.Count / columns;
        for (int c = 0; c < columns; c++) kpiTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
        for (int r = 0; r < kpiTable.RowCount; r++) kpiTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / kpiTable.RowCount));
        for (int i = 0; i < kpiCards.Count; i++)
        {
            int col = i % columns;
            kpiCards[i].Margin = new Padding(col == 0 ? 0 : S(5), i >= columns ? S(5) : 0, col == columns - 1 ? 0 : S(5), i < kpiCards.Count - columns ? S(5) : 0);
            kpiTable.Controls.Add(kpiCards[i], col, i / columns);
        }
        layout.RowStyles[1].Height = columns == 8 ? S(92) : S(172);
        kpiTable.ResumeLayout(true);
    }

    private Control KpiCard(string caption, string key, Color accent)
    {
        var card = new RoundedCard { Dock = DockStyle.Fill, Padding = new Padding(S(14), S(10), S(8), S(6)) };
        var value = new Label { Text = "—", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, ForeColor = CrmTheme.Text, BackColor = Color.Transparent, Font = new Font("Segoe UI", key == "paidSales" ? 14 : 17, FontStyle.Bold) };
        var cap = new Label { Text = "●  " + caption, Dock = DockStyle.Top, Height = S(20), AutoEllipsis = true, ForeColor = accent, BackColor = Color.Transparent, Font = new Font("Segoe UI", 8, FontStyle.Bold) };
        card.Controls.Add(value);
        card.Controls.Add(cap);
        kpis[key] = value;
        return card;
    }

    private Control ChartTile(string title, Control chart, Color accent, bool first, bool last)
    {
        var tile = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(first ? 0 : S(6), 0, last ? 0 : S(6), 0), Padding = new Padding(S(14), S(10), S(14), S(12)) };
        var label = new Label { Text = title, Dock = DockStyle.Top, Height = S(28), AutoEllipsis = true, ForeColor = accent, BackColor = Color.Transparent, Font = new Font("Segoe UI", 9, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
        tile.Controls.Add(chart);
        tile.Controls.Add(label);
        if (chart is SparkChart spark) chartTitles[spark] = (label, title, spark != stockChart);
        return tile;
    }

    // ---- Apply / Reset ----
    private void ApplyFilters()
    {
        appliedDate = dateRange.Snapshot();
        appliedDateText = dateRange.Describe();
        appliedStatus = tableStatus.SelectedIndex > 0 ? tableStatus.SelectedItem?.ToString() : null;
        UpdateAppliedLabel();
        ShowTable();
        RenderCharts();
    }

    private void UpdateAppliedLabel()
    {
        appliedLabel.Text = $"Applied:  {appliedDateText}  •  {appliedStatus ?? "All statuses"}";
        appliedLabel.ForeColor = appliedDateText == "All time" && appliedStatus == null ? CrmTheme.Muted : CrmTheme.Secondary;
        foreach (var (chart, info) in chartTitles)
            info.Label.Text = info.DateAware && appliedDateText != "All time"
                ? $"{info.Title}  •  {appliedDateText.ToUpperInvariant()}"
                : info.Title;
    }

    private static DateTime ParseDate(string text) => DateTime.TryParse(text, out var d) ? d : DateTime.MinValue;

    private static List<ChartDatum> ByStatus(IEnumerable<JsonElement> rows) => rows
        .GroupBy(x => Str(x, "status")).OrderByDescending(g => g.Count())
        .Select(g => new ChartDatum(string.IsNullOrEmpty(g.Key) ? "(none)" : g.Key, g.Count())).ToList();

    // Charts are rebuilt from the cached report rows with the applied date range (no extra API calls).
    private void RenderCharts()
    {
        if (chartsStale) return;   // chart data still loading; LoadChartsAsync renders when it arrives
        const string unavailable = "This report could not be loaded.";
        bool ranged = appliedDateText != "All time";
        string none = ranged ? "No records in the selected date range" : "";

        var sales = salesRows?.Where(x => appliedDate(ParseDate(Str(x, "orderDate")))).ToArray();
        orderChart.EmptyText = salesFailed ? unavailable : ranged ? none : "No orders yet";
        orderChart.Items = sales == null ? new() : ByStatus(sales);

        // Sales trend: paid (Paid / Delivered) totals per actual order date — no invented dates.
        salesChart.EmptyText = salesFailed ? unavailable : ranged ? "No paid sales in the selected date range" : "No paid sales yet";
        var paid = (sales ?? Array.Empty<JsonElement>())
            .Where(x => Str(x, "status") is var s && (s.Equals("Paid", StringComparison.OrdinalIgnoreCase) || s.Equals("Delivered", StringComparison.OrdinalIgnoreCase)))
            .GroupBy(x => ParseDate(Str(x, "orderDate")).Date)
            .Where(g => g.Key != DateTime.MinValue.Date)
            .Select(g => (g.Key, g.Sum(x => Dec(x, "totalAmount")), g.Count()));
        SalesTrend.Apply(salesChart, paid);

        stockChart.EmptyText = stockFailed ? unavailable : "No inventory records yet";
        stockChart.Items = stockRows == null ? new() : ByStatus(stockRows);

        var complaints = complaintRows?.Where(x => appliedDate(ParseDate(Str(x, "createdAt")))).ToArray();
        complaintChart.EmptyText = complaintsFailed ? unavailable : ranged ? none : "No complaints recorded";
        complaintChart.Items = complaints == null ? new() : ByStatus(complaints);
    }

    private void SetTableState(string? text, bool error = false)
    {
        tableState.Text = text ?? "";
        tableState.ForeColor = error ? CrmTheme.Warning : CrmTheme.Muted;
        tableState.Visible = !string.IsNullOrEmpty(text);
        if (tableState.Visible) tableState.BringToFront();
    }

    private void UpdateKpis(JsonElement item)
    {
        foreach (var pair in kpis)
        {
            if (!item.TryGetProperty(pair.Key, out var value)) { pair.Value.Text = "—"; continue; }
            pair.Value.Text = pair.Key == "paidSales" && value.TryGetDecimal(out var cash)
                ? "₱" + cash.ToString("N0", CultureInfo.InvariantCulture)
                : value.TryGetInt32(out var n) ? n.ToString("N0") : value.ToString();
        }
    }

    private async Task ReloadAsync()
    {
        refresh.Enabled = false;
        status.Text = "Loading…";
        if (!loadedOnce) SetTableState("Loading report…");
        if (chartsStale) foreach (var c in new[] { orderChart, stockChart, complaintChart, salesChart }) c.Loading = true;
        try
        {
            string prefix = $"tenant/{ApiClient.CompanyId}/reports/";
            using var summaryResponse = await ApiClient.Http.GetAsync(prefix + "overview");
            summaryResponse.EnsureSuccessStatusCode();
            using var summary = JsonDocument.Parse(await summaryResponse.Content.ReadAsStringAsync());
            var item = summary.RootElement;
            overview.Text =
                $"Active products: {item.GetProperty("activeProducts")}    Customers: {item.GetProperty("customers")}    Orders: {item.GetProperty("orders")}    Paid sales: PHP {item.GetProperty("paidSales")}\n" +
                $"Low stock: {item.GetProperty("lowStock")}    Out of stock: {item.GetProperty("outOfStock")}    Complaints: {item.GetProperty("complaints")}    Open complaints: {item.GetProperty("openComplaints")}";
            UpdateKpis(item);

            string report = reportType.SelectedItem?.ToString()?.ToLowerInvariant().Replace(' ', '-') ?? "inventory";
            using var response = await ApiClient.Http.GetAsync(prefix + report);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var items = document.RootElement.EnumerateArray().Select(x => x.Clone()).ToArray();
            currentItems = items;
            currentReport = report;
            loadedOnce = true;
            status.Text = $"{items.Length} record(s) in {report} report. Live tenant data.";
            // Table-status options come from this report's actual data; drop an applied status that no longer exists.
            var statuses = items.Select(x => Str(x, "status")).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s).ToList();
            reportFilters.SetChoices(tableStatus, new[] { "All statuses" }.Concat(statuses));
            if (appliedStatus != null && !statuses.Contains(appliedStatus, StringComparer.OrdinalIgnoreCase)) { appliedStatus = null; UpdateAppliedLabel(); }
            if (!dateRange.IsActive) dateRange.SuggestRange(items.Select(x => ParseDate(Str(x, report == "sales" ? "orderDate" : "createdAt"))));
            ShowTable();

            if (chartsStale)
            {
                await LoadChartsAsync(prefix, report, items);
                chartsStale = false;
            }
            updated.Text = $"●  Live data  •  updated {DateTime.Now:h:mm tt}";
            updated.ForeColor = CrmTheme.Success;
        }
        catch (Exception ex)
        {
            status.Text = "Could not load reports.";
            updated.Text = "⚠  Data unavailable";
            updated.ForeColor = CrmTheme.Warning;
            // Inline error state instead of a pop-up.
            if (currentItems.Length == 0)
                SetTableState("Reports could not be loaded. Check the API and your login, then press Refresh.\n\n" + ex.Message, true);
            foreach (var c in new[] { orderChart, stockChart, complaintChart, salesChart })
                if (c.Items.Count == 0) c.EmptyText = "Data unavailable. Press Refresh to try again.";
        }
        finally
        {
            foreach (var c in new[] { orderChart, stockChart, complaintChart, salesChart }) c.Loading = false;
            refresh.Enabled = true;
        }
    }

    // Charts reuse the report endpoints; the currently selected report's rows are not fetched twice.
    private async Task LoadChartsAsync(string prefix, string loadedReport, JsonElement[] loadedItems)
    {
        async Task<JsonElement[]?> Rows(string report)
        {
            if (report == loadedReport) return loadedItems;
            try
            {
                using var r = await ApiClient.Http.GetAsync(prefix + report);
                r.EnsureSuccessStatusCode();
                using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
                return d.RootElement.EnumerateArray().Select(x => x.Clone()).ToArray();
            }
            catch (Exception) { return null; }
        }
        salesRows = await Rows("sales");
        stockRows = await Rows("inventory");
        complaintRows = await Rows("complaints");
        salesFailed = salesRows == null; stockFailed = stockRows == null; complaintsFailed = complaintRows == null;
        chartsStale = false;
        RenderCharts();   // applies the current (applied) date range
    }

    // Builds the table exactly as before (columns = API fields, values as text, API order kept),
    // narrowed by the live search box and the applied status / date filters.
    private void ShowTable()
    {
        var filter = reportSearch.Text.Trim();
        var dateField = currentReport == "sales" ? "orderDate" : currentReport == "complaints" ? "createdAt" : null;
        var table = new System.Data.DataTable();
        int shown = 0;
        if (currentItems.Length > 0)
        {
            foreach (var prop in currentItems[0].EnumerateObject())
                table.Columns.Add(prop.Name);
            foreach (var row in currentItems)
            {
                if (appliedStatus != null && !string.Equals(Str(row, "status"), appliedStatus, StringComparison.OrdinalIgnoreCase)) continue;
                if (dateField != null && !appliedDate(ParseDate(Str(row, dateField)))) continue;
                var values = row.EnumerateObject().Select(prop => (object)(prop.Value.ValueKind == JsonValueKind.Null ? "" : prop.Value.ToString())).ToArray();
                if (filter.Length > 0 && !values.Any(v => v.ToString()!.Contains(filter, StringComparison.OrdinalIgnoreCase))) continue;
                table.Rows.Add(values);
                shown++;
            }
        }
        grid.DataSource = table;
        if (!loadedOnce) return;
        if (currentItems.Length == 0) SetTableState($"The {currentReport} report has no records yet.");
        else if (shown == 0) SetTableState($"No rows in the {currentReport} report match the current search and filters.\nPress Reset Filters to show all records.");
        else SetTableState(null);
        var dateNote = dateField == null && appliedDateText != "All time" ? "  •  date filter does not apply to the inventory report" : "";
        status.Text = $"Showing {shown:N0} of {currentItems.Length:N0} records in the {currentReport} report  •  live tenant data{dateNote}";
    }

    private void TidyColumns()
    {
        foreach (DataGridViewColumn c in grid.Columns)
        {
            c.SortMode = DataGridViewColumnSortMode.NotSortable;
            if (Headers.TryGetValue(c.Name, out var header)) c.HeaderText = header;
            var key = c.Name.ToLowerInvariant();
            bool numeric = key is "quantityonhand" or "reorderlevel" or "totalamount" or "salesvalue";
            bool id = key is "productid" or "complaintid" or "orderid" or "customerid";
            var align = numeric ? DataGridViewContentAlignment.MiddleRight : id ? DataGridViewContentAlignment.MiddleCenter : DataGridViewContentAlignment.MiddleLeft;
            c.DefaultCellStyle.Alignment = align;
            c.HeaderCell.Style.Alignment = align;
            (c.FillWeight, c.MinimumWidth) = key switch
            {
                "productname" or "subject" => (30f, S(180)),
                "customername" or "productcode" => (18f, S(120)),
                "status" when currentReport == "staff-performance" => (9f, S(96)),
                "role" when currentReport == "staff-performance" => (8f, S(84)),
                "status" => (14f, S(140)),
                "createdat" or "orderdate" => (16f, S(150)),
                "totalamount" => (13f, S(120)),
                "staffname" => (16f, S(130)),
                "salesvalue" => (11f, S(100)),
                // Phase 9 staff-performance counters: narrow so all 15 columns fit without horizontal scrolling.
                _ when currentReport == "staff-performance" => (7f, S(54)),
                _ when numeric => (11f, S(100)),
                _ when id => (8f, S(80)),
                _ => (12f, S(90)),
            };
            if (key is "productname" or "customername") c.DefaultCellStyle.Font = new Font("Segoe UI Semibold", 10);
            if (key == "productcode") c.DefaultCellStyle.ForeColor = CrmTheme.Secondary;
        }
    }

    // Display formatting only: dates, pesos and quantities. Underlying values are unchanged.
    private void FormatReportCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.Value is not string text || text.Length == 0) return;
        switch (grid.Columns[e.ColumnIndex].Name.ToLowerInvariant())
        {
            case "createdat":
            case "orderdate":
                if (DateTime.TryParse(text, out var date)) { e.Value = date.ToString("MMM d, yyyy  h:mm tt"); e.FormattingApplied = true; }
                break;
            case "totalamount":
            case "salesvalue":
                if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)) { e.Value = "₱" + amount.ToString("N2"); e.FormattingApplied = true; }
                break;
            case "quantityonhand":
            case "reorderlevel":
                if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var qty)) { e.Value = qty.ToString("#,##0.##"); e.FormattingApplied = true; }
                break;
        }
    }

    private static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";
    private static decimal Dec(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.TryGetDecimal(out var d) ? d : 0m;
}
