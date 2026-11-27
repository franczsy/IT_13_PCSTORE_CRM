using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PrintConnect.WinForms;

// Read-only Customers page. Data: GET tenant/{id}/customers, plus GET tenant/{id}/reports/sales
// (already used by the dashboard) to show each customer's real order count and paid total.
// No create / edit / delete actions.
public sealed class CustomersForm : Form
{
    private readonly DataGridView grid = new() { Dock = DockStyle.Fill };
    private readonly TextBox search = new() { PlaceholderText = "Search by name, email, phone, address or ID…" };
    private readonly Label status = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Dock = DockStyle.Left };
    private readonly Label countLabel = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Dock = DockStyle.Right };
    private readonly Label stateLabel = CrmTheme.EmptyState("");
    private readonly Button refresh = CrmTheme.Button("↻  Refresh");
    private readonly Dictionary<string, Label> stats = new();
    private List<CustomerRow> all = new();
    private readonly FilterBar filters = new();
    private DateRangeFilter registered = null!;
    private ComboBox orderFilter = null!;
    private bool ordersAvailable = true;
    private bool loading, loadedOnce;

    private int S(int value) => CrmTheme.Px(this, value);

    private sealed record CustomerRow(int CustomerId, string Name, string Email, string Phone, string Address,
        DateTime CustomerSince, int Orders, decimal PaidTotal);

    public CustomersForm()
    {
        Text = "PC Store CRM | Customers";
        Size = new Size(1130, 720);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = CrmTheme.Background;
        Font = new Font("Segoe UI", 10);

        var outer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(24), S(16), S(24), S(20)), BackColor = CrmTheme.Background };

        var header = new Panel { Dock = DockStyle.Top, Height = S(76) };
        header.Controls.Add(new Label { Text = "Customers", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 22, FontStyle.Bold), Location = new Point(0, 0) });
        header.Controls.Add(new Label
        {
            Text = "Read-only customer directory with order history from your tenant database.",
            AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 10), Location = new Point(S(3), S(46))
        });

        var statDefs = new[]
        {
            ("TOTAL CUSTOMERS", "total", CrmTheme.Secondary),
            ("WITH ORDERS", "buyers", CrmTheme.Success),
            ("NO ORDERS YET", "none", CrmTheme.Warning),
            ("NEW · LAST 30 DAYS", "new", CrmTheme.Accent),
        };
        var statRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(94), RowCount = 1, ColumnCount = statDefs.Length, Padding = new Padding(0, 0, 0, S(12)) };
        for (int i = 0; i < statDefs.Length; i++)
        {
            statRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / statDefs.Length));
            statRow.Controls.Add(StatCard(statDefs[i].Item1, statDefs[i].Item2, statDefs[i].Item3, i == 0, i == statDefs.Length - 1), i, 0);
        }

        var card = new RoundedCard { Dock = DockStyle.Fill, Padding = new Padding(S(16), S(14), S(12), S(8)) };
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(60), ColumnCount = 2, RowCount = 1, BackColor = CrmTheme.Panel, Padding = new Padding(0, 0, 0, S(10)) };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(400)));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.Controls.Add(new SearchField(search) { Dock = DockStyle.Top, Margin = new Padding(0, 0, S(12), 0) }, 0, 0);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty, BackColor = CrmTheme.Panel };
        refresh.MinimumSize = new Size(S(112), S(40));
        refresh.Height = S(40);
        refresh.Margin = Padding.Empty;
        actions.Controls.Add(refresh);
        var readOnly = new Label { Text = "Read-only view", AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9, FontStyle.Italic), Margin = new Padding(0, S(11), S(14), 0) };
        actions.Controls.Add(readOnly);
        toolbar.Controls.Add(actions, 1, 0);

        StyleGrid();
        var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = CrmTheme.Panel };
        var bar = DarkScrollBar.AttachTo(grid);
        bar.Width = S(12);
        stateLabel.Font = new Font("Segoe UI", 10.5f);
        gridHost.Controls.Add(grid);
        gridHost.Controls.Add(stateLabel);
        gridHost.Controls.Add(bar);
        stateLabel.BringToFront();

        var footer = new Panel { Dock = DockStyle.Bottom, Height = S(32), Padding = new Padding(S(2), S(8), S(8), 0), BackColor = CrmTheme.Panel };
        footer.Controls.Add(status);
        footer.Controls.Add(countLabel);

        // Filters (client-side, on the rows already loaded from the API).
        filters.FiltersChanged += (_, _) => ApplyFilter();
        registered = filters.AddDateRange("Registered");
        orderFilter = filters.AddChoice("Orders", new[] { "All customers", "With orders", "No orders yet" }, 150);
        filters.AddResetAction(() => search.Clear());
        filters.AddResetButton();

        card.Controls.Add(gridHost);
        card.Controls.Add(footer);
        card.Controls.Add(filters);
        card.Controls.Add(toolbar);
        outer.Controls.Add(card);
        outer.Controls.Add(statRow);
        outer.Controls.Add(header);
        Controls.Add(outer);

        search.TextChanged += (_, _) => ApplyFilter();
        refresh.Click += async (_, _) => await LoadAsync();
        Shown += async (_, _) => await LoadAsync();
    }

    private Control StatCard(string caption, string key, Color accent, bool first, bool last)
    {
        var card = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(first ? 0 : S(6), 0, last ? 0 : S(6), 0), Padding = new Padding(S(18), S(10), S(12), S(8)) };
        var value = new Label { Text = "—", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = CrmTheme.Text, BackColor = Color.Transparent, Font = new Font("Segoe UI", 18, FontStyle.Bold) };
        var cap = new Label { Text = "●  " + caption, Dock = DockStyle.Top, Height = S(20), ForeColor = accent, BackColor = Color.Transparent, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold) };
        card.Controls.Add(value);
        card.Controls.Add(cap);
        stats[key] = value;
        return card;
    }

    private void StyleGrid()
    {
        CrmTheme.Grid(grid);
        grid.BackgroundColor = CrmTheme.Panel;
        grid.DefaultCellStyle.BackColor = CrmTheme.Panel;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(19, 44, 82);
        grid.ColumnHeadersDefaultCellStyle.BackColor = CrmTheme.Panel;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = CrmTheme.Panel;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = CrmTheme.Muted;
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 9, FontStyle.Bold);
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = S(40);
        grid.RowTemplate.Height = S(42);
        grid.DefaultCellStyle.Padding = new Padding(S(8), 0, S(8), 0);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(S(8), 0, S(8), 0);
        grid.AllowUserToResizeRows = false;
        grid.ShowCellToolTips = true;
        CrmTheme.DoubleBuffer(grid);
        grid.DataBindingComplete += (_, _) => TidyColumns();
        grid.CellFormatting += FormatCell;
        grid.CellToolTipTextNeeded += FullTextTooltip;
        CrmTheme.EnableRowHover(grid);
    }

    private void TidyColumns()
    {
        void Col(string property, string header, float weight, int minPx, DataGridViewContentAlignment align = DataGridViewContentAlignment.MiddleLeft, string? format = null)
        {
            if (!grid.Columns.Contains(property)) return;
            var c = grid.Columns[property]!;
            c.HeaderText = header; c.FillWeight = weight; c.MinimumWidth = S(minPx);
            c.SortMode = DataGridViewColumnSortMode.NotSortable;
            c.DefaultCellStyle.Alignment = align; c.HeaderCell.Style.Alignment = align;
            if (format != null) c.DefaultCellStyle.Format = format;
        }
        var right = DataGridViewContentAlignment.MiddleRight;
        Col("CustomerId", "ID", 6, 56, DataGridViewContentAlignment.MiddleCenter);
        Col("Name", "Customer Name", 20, 160);
        Col("Email", "Email", 25, 200);
        Col("Phone", "Phone", 12, 110);
        Col("Address", "Address", 22, 170);
        Col("CustomerSince", "Customer Since", 12, 118, DataGridViewContentAlignment.MiddleLeft, "MMM d, yyyy");
        Col("Orders", "Orders", 7, 70, right, "N0");
        Col("PaidTotal", "Paid Total", 12, 120, right, "₱#,##0.00");
        if (grid.Columns.Contains("Name")) grid.Columns["Name"]!.DefaultCellStyle.Font = new Font("Segoe UI Semibold", 10);
        if (grid.Columns.Contains("Email")) grid.Columns["Email"]!.DefaultCellStyle.ForeColor = CrmTheme.Secondary;
    }

    private void FormatCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.CellStyle == null) return;
        var prop = grid.Columns[e.ColumnIndex].DataPropertyName;
        // Customers without orders: show the zero dimmed so buyers stand out.
        if ((prop == "Orders" && e.Value is int n && n == 0) || (prop == "PaidTotal" && e.Value is decimal d && d == 0))
            e.CellStyle.ForeColor = CrmTheme.Muted;
        if (prop == "CustomerSince" && e.Value is DateTime dt && dt == DateTime.MinValue)
        { e.Value = "—"; e.FormattingApplied = true; }
    }

    private void FullTextTooltip(object? sender, DataGridViewCellToolTipTextNeededEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
        var cell = grid[e.ColumnIndex, e.RowIndex];
        if (cell.PreferredSize.Width > grid.Columns[e.ColumnIndex].Width) e.ToolTipText = cell.FormattedValue?.ToString() ?? "";
    }

    private void SetState(string? message, bool error = false)
    {
        stateLabel.Text = message ?? "";
        stateLabel.ForeColor = error ? CrmTheme.Warning : CrmTheme.Muted;
        stateLabel.Visible = !string.IsNullOrEmpty(message);
        if (stateLabel.Visible) stateLabel.BringToFront();
    }

    private async Task LoadAsync()
    {
        if (loading) return;
        loading = true;
        refresh.Enabled = false;
        if (!loadedOnce) SetState("Loading customers…");
        status.Text = "Loading…";
        try
        {
            var prefix = $"tenant/{ApiClient.CompanyId}/";
            using var customerResponse = await ApiClient.Http.GetAsync(prefix + "customers");
            customerResponse.EnsureSuccessStatusCode();
            using var customerDoc = JsonDocument.Parse(await customerResponse.Content.ReadAsStringAsync());

            // Order history is optional: if the sales report fails, the directory still loads.
            var orderCounts = new Dictionary<int, int>();
            var paidTotals = new Dictionary<int, decimal>();
            bool ordersOk = true;
            try
            {
                using var salesResponse = await ApiClient.Http.GetAsync(prefix + "reports/sales");
                salesResponse.EnsureSuccessStatusCode();
                using var salesDoc = JsonDocument.Parse(await salesResponse.Content.ReadAsStringAsync());
                foreach (var o in salesDoc.RootElement.EnumerateArray())
                {
                    int id = Int(o, "customerId");
                    orderCounts[id] = orderCounts.GetValueOrDefault(id) + 1;
                    var st = Str(o, "status");
                    if (string.Equals(st, "Paid", StringComparison.OrdinalIgnoreCase) || string.Equals(st, "Delivered", StringComparison.OrdinalIgnoreCase))
                        paidTotals[id] = paidTotals.GetValueOrDefault(id) + Dec(o, "totalAmount");
                }
            }
            catch (Exception) { ordersOk = false; }

            all = customerDoc.RootElement.EnumerateArray().Select(c =>
            {
                int id = Int(c, "customerId");
                return new CustomerRow(id, Str(c, "customerName"), Str(c, "emailAddress"), Str(c, "phoneNumber"), Str(c, "address"),
                    DateTime.TryParse(Str(c, "createdAt"), out var since) ? since : DateTime.MinValue,
                    orderCounts.GetValueOrDefault(id), paidTotals.GetValueOrDefault(id));
            }).OrderBy(c => c.CustomerId).ToList();

            loadedOnce = true;
            ordersAvailable = ordersOk;
            registered.SuggestRange(all.Select(c => c.CustomerSince));
            int buyers = all.Count(c => c.Orders > 0);
            SetStat("total", all.Count.ToString("N0"));
            SetStat("buyers", ordersOk ? buyers.ToString("N0") : "—");
            SetStat("none", ordersOk ? (all.Count - buyers).ToString("N0") : "—");
            SetStat("new", all.Count(c => c.CustomerSince >= DateTime.Now.AddDays(-30)).ToString("N0"));
            ApplyFilter();
            status.Text = ordersOk
                ? $"Loaded {all.Count:N0} customers from the API  •  Updated {DateTime.Now:h:mm tt}"
                : $"Loaded {all.Count:N0} customers. Order history unavailable (sales report could not be loaded).";
        }
        catch (Exception ex)
        {
            status.Text = "Load failed";
            if (all.Count == 0)
                SetState($"Could not load customers.\nCheck that the API is running and you are signed in, then press Refresh.\n\n{ex.Message}", true);
            else status.Text = "Load failed – showing the last loaded data. " + ex.Message;
        }
        finally { loading = false; refresh.Enabled = true; }
    }

    private void ApplyFilter()
    {
        var f = search.Text.Trim();
        int orderChoice = orderFilter?.SelectedIndex ?? 0;
        // All filters combine (AND); the original ID order is kept.
        var shown = all.Where(c =>
            (string.IsNullOrEmpty(f) ||
             c.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || c.Email.Contains(f, StringComparison.OrdinalIgnoreCase) ||
             c.Phone.Contains(f, StringComparison.OrdinalIgnoreCase) || c.Address.Contains(f, StringComparison.OrdinalIgnoreCase) ||
             c.CustomerId.ToString() == f) &&
            (registered == null || registered.Matches(c.CustomerSince)) &&
            (orderChoice == 0 || !ordersAvailable || (orderChoice == 1 ? c.Orders > 0 : c.Orders == 0))).ToList();
        grid.DataSource = shown;
        countLabel.Text = $"Showing {shown.Count:N0} of {all.Count:N0} records";
        if (!loadedOnce) return;
        if (all.Count == 0) SetState("No customers yet.\nCustomers appear here once they are added to the tenant database.");
        else if (shown.Count == 0) SetState("No customers match the current search and filters.\nPress Reset Filters to show all customers.");
        else SetState(null);
    }

    private void SetStat(string key, string text) { if (stats.TryGetValue(key, out var l)) l.Text = text; }
    private static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";
    private static int Int(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.TryGetInt32(out var i) ? i : 0;
    private static decimal Dec(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.TryGetDecimal(out var d) ? d : 0m;
}
