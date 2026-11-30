using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PrintConnect.WinForms;

// Sales & Orders: redesigned WinForms view; all displayed data comes from the live tenant API.
public partial class OrderForm : Form
{
    // Phase 8C: selling branch. Stock shown and deducted is the selected branch's stock.
    private readonly ComboBox branchPicker = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, Height = 36 };
    private readonly Dictionary<int, string> branchCodes = new();
    private readonly ComboBox customerPicker = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, Height = 36 };
    private readonly ComboBox productPicker = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top, Height = 36 };
    private readonly NumericUpDown quantityPicker = new() { Minimum = 1, Maximum = 10000, Value = 1, Dock = DockStyle.Top, Height = 36 };
    private readonly Label pricePreview = CrmTheme.Label("Select a product to view the estimated total.", 11);
    private readonly Label message = CrmTheme.Label("Loading customers, products and orders…");
    private readonly Button createButton = CrmTheme.Button("Create order", true);
    private readonly Button refreshButton = CrmTheme.Button("Refresh data");
    private readonly DataGridView salesGrid = new() { Dock = DockStyle.Fill };
    private readonly Label countLabel = CrmTheme.Label("Recent orders");
    private readonly List<Choice> customers = new();
    // Phase 8C UI: saleable products of the selected branch only (active, quantity > 0), loaded once per
    // branch change / refresh and filtered locally by the search box (no API call per keystroke).
    private readonly List<ProductOption> branchProducts = new();
    private readonly TextBox productSearch = new() { PlaceholderText = "Search product name or code / SKU…" };
    private int? stockLoadedForBranchId;   // branch the product list belongs to (stale-selection guard)
    private int stockRequestSeq;           // ignores out-of-order responses when switching branches quickly
    private bool loadingStock;
    private bool submitting;
    // Phase 8B: idempotency key. Reused only when the same order is re-submitted after a network failure,
    // so a retry can never deduct stock twice. Cleared after any definitive server answer.
    private Guid? pendingRequestId;
    private string? pendingRequestSignature;

    // UI-only additions: big total, grid state overlay, stat cards, customer-name lookup.
    private readonly Label totalValue = new() { Text = "₱0.00", AutoSize = true, ForeColor = CrmTheme.Secondary, BackColor = Color.Transparent, Font = new Font("Segoe UI", 22, FontStyle.Bold) };
    private readonly Label gridState = CrmTheme.EmptyState("");
    private readonly Dictionary<string, Label> stats = new();
    private readonly Dictionary<int, string> customerNames = new();

    // Advanced filtering of the Recent Sales list (client-side, on the orders already loaded).
    private DataTable allOrders = new();
    private readonly TextBox orderSearch = new() { PlaceholderText = "Search customer name, customer # or order #…" };
    private readonly FilterBar orderFilters = new();
    private ComboBox statusFilter = null!;
    private DateRangeFilter dateFilter = null!;
    private NumberRangeFilter amountFilter = null!;

    private void ApplyOrderFilter()
    {
        var term = orderSearch.Text.Trim();
        var amountOk = amountFilter.Predicate();
        var status = statusFilter.SelectedIndex > 0 ? statusFilter.SelectedItem?.ToString() : null;
        var view = allOrders.Clone();   // same columns, original order preserved
        foreach (DataRow row in allOrders.Rows)
        {
            string orderId = row["Order ID"]?.ToString() ?? "", customerId = row["Customer ID"]?.ToString() ?? "", name = row["Customer"]?.ToString() ?? "";
            if (term.Length > 0 && !(orderId == term.TrimStart('#') || customerId == term.TrimStart('#') || name.Contains(term, StringComparison.OrdinalIgnoreCase))) continue;
            if (status != null && !string.Equals(row["Status"]?.ToString(), status, StringComparison.OrdinalIgnoreCase)) continue;
            if (!dateFilter.Matches(DateTime.TryParse(row["Date"]?.ToString(), out var date) ? date : DateTime.MinValue)) continue;
            if (amountFilter.IsActive && !(decimal.TryParse(row["Amount (PHP)"]?.ToString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.CurrentCulture, out var amount) && amountOk(amount))) continue;
            view.ImportRow(row);
        }
        salesGrid.DataSource = view;
        countLabel.Text = $"Showing {view.Rows.Count:N0} of {allOrders.Rows.Count:N0} records from the live database";
        if (!loadedOnce) return;
        if (allOrders.Rows.Count == 0) SetGridState("No sales orders yet.\nCreate the first order using the form on the left.");
        else if (view.Rows.Count == 0) SetGridState("No orders match the current search and filters.\nPress Reset Filters to show all orders.");
        else SetGridState(null);
    }
    private bool loadedOnce;

    private int S(int value) => CrmTheme.Px(this, value);

    private sealed record Choice(int Id, string Label, decimal Price = 0m)
    {
        public override string ToString() => Label;
    }

    // The ProductId is used internally; the label is display only.
    private sealed record ProductOption(int ProductId, string Code, string Name, decimal Price, decimal Available)
    {
        public override string ToString() => $"{Name} — Available: {Available:0.##}     ({Code})";
        public bool Matches(string term) => term.Length == 0 ||
            Name.Contains(term, StringComparison.OrdinalIgnoreCase) || Code.Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private enum MessageKind { Info, Success, Warning, Error }

    public OrderForm()
    {
        // The old designer still exists for compatibility, but the view is built here instead.
        Text = "PC Store CRM | Sales & Orders";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(960, 660);
        Size = new Size(1170, 750);
        BackColor = CrmTheme.Background;
        Font = new Font("Segoe UI", 10);

        CrmTheme.Grid(salesGrid);
        CrmTheme.InputStyle(branchPicker);
        CrmTheme.InputStyle(customerPicker);
        CrmTheme.InputStyle(productPicker);
        CrmTheme.InputStyle(quantityPicker);
        quantityPicker.BackColor = CrmTheme.Input;
        quantityPicker.ForeColor = CrmTheme.Text;
        quantityPicker.BorderStyle = BorderStyle.FixedSingle;
        foreach (var picker in new[] { branchPicker, customerPicker, productPicker })
        {
            picker.MaxDropDownItems = 14;
            picker.Margin = Padding.Empty;
        }
        quantityPicker.Margin = Padding.Empty;

        var outer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(24), S(16), S(24), S(20)), BackColor = CrmTheme.Background };

        var header = new Panel { Dock = DockStyle.Top, Height = S(76) };
        header.Controls.Add(new Label { Text = "Sales Orders", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 22, FontStyle.Bold), Location = new Point(0, 0) });
        header.Controls.Add(new Label
        {
            Text = "Select a customer and PC component, create orders, and review sales history.",
            AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 10), Location = new Point(S(3), S(46))
        });

        // Stat cards computed from the orders returned by reports/sales.
        var statDefs = new[]
        {
            ("TOTAL ORDERS", "orders", CrmTheme.Secondary),
            ("PAID / DELIVERED", "paid", CrmTheme.Success),
            ("PENDING", "pending", CrmTheme.Warning),
            ("PAID SALES (PHP)", "sales", CrmTheme.Accent),
        };
        var statRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(94), RowCount = 1, ColumnCount = statDefs.Length, Padding = new Padding(0, 0, 0, S(12)) };
        for (int i = 0; i < statDefs.Length; i++)
        {
            statRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / statDefs.Length));
            statRow.Controls.Add(StatCard(statDefs[i].Item1, statDefs[i].Item2, statDefs[i].Item3, i == 0, i == statDefs.Length - 1), i, 0);
        }

        var workspace = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 63));
        workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var left = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, S(8), 0), Padding = new Padding(S(20), S(16), S(20), S(14)), AutoScroll = true };
        var right = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(S(8), 0, 0, 0), Padding = new Padding(S(16), S(14), S(12), S(10)) };
        workspace.Controls.Add(left, 0, 0);
        workspace.Controls.Add(right, 1, 0);

        // ---- Order entry ----
        var form = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = Padding.Empty, BackColor = CrmTheme.Panel };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        form.Controls.Add(new Label { Text = "New Sales Order", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 15, FontStyle.Bold), Margin = Padding.Empty });
        form.Controls.Add(new Label { Text = "Choose a customer and a product, then set the quantity.", AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f), Margin = new Padding(0, S(2), 0, S(4)) });
        form.Controls.Add(Caption("BRANCH (STOCK IS DEDUCTED HERE)"));
        form.Controls.Add(branchPicker);
        form.Controls.Add(Caption("CUSTOMER"));
        form.Controls.Add(customerPicker);
        form.Controls.Add(Caption("PC COMPONENT / PRODUCT (IN STOCK AT THIS BRANCH)"));
        var searchBox = new SearchField(productSearch) { Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, S(6)) };
        form.Controls.Add(searchBox);
        form.Controls.Add(productPicker);
        form.Controls.Add(Caption("QUANTITY"));
        form.Controls.Add(quantityPicker);

        var totals = new RoundedCard { Dock = DockStyle.Top, Height = S(112), BackColor = CrmTheme.Input, Radius = 10, Padding = new Padding(S(16), S(10), S(12), S(8)), Margin = new Padding(0, S(16), 0, 0) };
        pricePreview.Font = new Font("Segoe UI", 9.5f);
        pricePreview.ForeColor = CrmTheme.Muted;
        pricePreview.BackColor = Color.Transparent;
        pricePreview.Dock = DockStyle.Top;
        pricePreview.Margin = Padding.Empty;
        totalValue.Dock = DockStyle.Top;
        totals.Controls.Add(pricePreview);
        totals.Controls.Add(totalValue);
        totals.Controls.Add(new Label { Text = "ESTIMATED TOTAL", Dock = DockStyle.Top, Height = S(20), ForeColor = CrmTheme.Muted, BackColor = Color.Transparent, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold) });
        form.Controls.Add(totals);

        var note = new Label
        {
            Text = "ⓘ  Orders are recorded as Paid and deduct stock from the selected branch. Orders above that branch's available stock are rejected.",
            AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9), Margin = new Padding(0, S(10), 0, 0)
        };
        form.Controls.Add(note);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = new Padding(0, S(14), 0, 0), BackColor = CrmTheme.Panel };
        createButton.Text = "✓  Create Order";
        refreshButton.Text = "↻  Refresh Data";
        foreach (var b in new[] { createButton, refreshButton })
        {
            b.MinimumSize = new Size(S(150), S(42));
            b.Height = S(42);
            b.Margin = new Padding(0, 0, S(10), S(6));
        }
        buttons.Controls.Add(createButton);
        buttons.Controls.Add(refreshButton);
        form.Controls.Add(buttons);
        message.Margin = new Padding(0, S(8), 0, 0);
        message.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        form.Controls.Add(message);
        left.Controls.Add(form);
        // Wrap long labels to the card width.
        left.Layout += (_, _) =>
        {
            var width = new Size(Math.Max(S(120), left.ClientSize.Width - left.Padding.Horizontal - S(4)), 0);
            message.MaximumSize = width; note.MaximumSize = width; pricePreview.MaximumSize = width;
        };

        // ---- Recent sales ----
        var listHeader = new Panel { Dock = DockStyle.Top, Height = S(58), BackColor = CrmTheme.Panel };
        listHeader.Controls.Add(new Label { Text = "Recent Sales", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 15, FontStyle.Bold), Location = new Point(0, 0), BackColor = Color.Transparent });
        countLabel.Location = new Point(S(2), S(32));
        countLabel.Margin = Padding.Empty;
        countLabel.ForeColor = CrmTheme.Muted;
        countLabel.Font = new Font("Segoe UI", 9.5f);
        listHeader.Controls.Add(countLabel);

        StyleGrid();
        var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = CrmTheme.Panel };
        var bar = DarkScrollBar.AttachTo(salesGrid);
        bar.Width = S(12);
        gridState.Font = new Font("Segoe UI", 10.5f);
        gridHost.Controls.Add(salesGrid);
        gridHost.Controls.Add(gridState);
        gridHost.Controls.Add(bar);
        gridState.BringToFront();
        SetGridState("Loading orders…");
        // Search + filters for the Recent Sales list.
        var searchRow = new Panel { Dock = DockStyle.Top, Height = S(48), BackColor = CrmTheme.Panel, Padding = new Padding(0, 0, S(4), S(8)) };
        searchRow.Controls.Add(new SearchField(orderSearch) { Dock = DockStyle.Fill });
        orderSearch.TextChanged += (_, _) => ApplyOrderFilter();
        orderFilters.FiltersChanged += (_, _) => ApplyOrderFilter();
        statusFilter = orderFilters.AddChoice("Status", new[] { "All statuses" }, 140);
        dateFilter = orderFilters.AddDateRange("Order date");
        amountFilter = orderFilters.AddNumberRange("Amount");
        orderFilters.AddResetAction(() => orderSearch.Clear());
        orderFilters.AddResetButton();

        right.Controls.Add(gridHost);
        right.Controls.Add(orderFilters);
        right.Controls.Add(searchRow);
        right.Controls.Add(listHeader);

        outer.Controls.Add(workspace);
        outer.Controls.Add(statRow);
        outer.Controls.Add(header);
        Controls.Add(outer);
        productPicker.SelectedIndexChanged += (_, _) => { UpdatePrice(); UpdateCreateEnabled(); };
        customerPicker.SelectedIndexChanged += (_, _) => UpdateCreateEnabled();
        productSearch.TextChanged += (_, _) => ApplyProductFilter();
        branchPicker.SelectedIndexChanged += async (_, _) => { if (!loadingBranches) await LoadBranchStockAsync(); };
        quantityPicker.ValueChanged += (_, _) => UpdatePrice();
        createButton.Click += async (_, _) => await CreateOrderAsync();
        refreshButton.Click += async (_, _) => await RefreshAsync();
        Shown += async (_, _) => await RefreshAsync();
    }

    private Label Caption(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = CrmTheme.Muted,
        Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Margin = new Padding(0, S(14), 0, S(5))
    };

    private Control StatCard(string caption, string key, Color accent, bool first, bool last)
    {
        var card = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(first ? 0 : S(6), 0, last ? 0 : S(6), 0), Padding = new Padding(S(18), S(10), S(12), S(8)) };
        var value = new Label { Text = "—", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, ForeColor = CrmTheme.Text, BackColor = Color.Transparent, Font = new Font("Segoe UI", 18, FontStyle.Bold) };
        var cap = new Label { Text = "●  " + caption, Dock = DockStyle.Top, Height = S(20), ForeColor = accent, BackColor = Color.Transparent, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold) };
        card.Controls.Add(value);
        card.Controls.Add(cap);
        stats[key] = value;
        return card;
    }

    private void StyleGrid()
    {
        salesGrid.BackgroundColor = CrmTheme.Panel;
        salesGrid.DefaultCellStyle.BackColor = CrmTheme.Panel;
        salesGrid.AlternatingRowsDefaultCellStyle.BackColor = CrmTheme.AltRow;
        salesGrid.ColumnHeadersDefaultCellStyle.BackColor = CrmTheme.Background;
        salesGrid.ColumnHeadersDefaultCellStyle.SelectionBackColor = CrmTheme.Background;
        salesGrid.ColumnHeadersDefaultCellStyle.ForeColor = CrmTheme.Muted;
        salesGrid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 9, FontStyle.Bold);
        salesGrid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        salesGrid.ColumnHeadersHeight = S(40);
        salesGrid.RowTemplate.Height = S(40);
        salesGrid.DefaultCellStyle.Padding = new Padding(S(6), 0, S(6), 0);
        salesGrid.ColumnHeadersDefaultCellStyle.Padding = new Padding(S(6), 0, S(6), 0);
        salesGrid.AllowUserToResizeRows = false;
        salesGrid.ShowCellToolTips = true;
        CrmTheme.DoubleBuffer(salesGrid);
        salesGrid.DataBindingComplete += (_, _) => TidyColumns();
        // Phase 10: when the card is narrower than every column's minimum, hide Customer ID, then Branch,
        // so the Amount column is never cut off.
        CrmTheme.AutoHideColumns(salesGrid, "Customer ID", "Branch");
        salesGrid.CellFormatting += FormatSalesCell;
        salesGrid.CellPainting += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && salesGrid.Columns[e.ColumnIndex].Name == "Status")
                CrmTheme.PaintStatusPill(e, CrmTheme.StatusColor(e.FormattedValue?.ToString()));
        };
        CrmTheme.EnableRowHover(salesGrid);
    }

    private void TidyColumns()
    {
        void Col(string name, float weight, int minPx, DataGridViewContentAlignment align = DataGridViewContentAlignment.MiddleLeft)
        {
            if (!salesGrid.Columns.Contains(name)) return;
            var c = salesGrid.Columns[name]!;
            c.FillWeight = weight; c.MinimumWidth = S(minPx);
            c.SortMode = DataGridViewColumnSortMode.NotSortable;
            c.DefaultCellStyle.Alignment = align; c.HeaderCell.Style.Alignment = align;
        }
        Col("Order ID", 9, 76, DataGridViewContentAlignment.MiddleCenter);
        Col("Customer ID", 10, 92, DataGridViewContentAlignment.MiddleCenter);
        Col("Customer", 24, 150);
        Col("Branch", 10, 80, DataGridViewContentAlignment.MiddleCenter);
        Col("Date", 20, 150);
        Col("Status", 15, 120);
        Col("Amount (PHP)", 16, 120, DataGridViewContentAlignment.MiddleRight);
        if (salesGrid.Columns.Contains("Customer")) salesGrid.Columns["Customer"]!.DefaultCellStyle.Font = new Font("Segoe UI Semibold", 10);
    }

    // Display-only formatting: readable dates and a peso sign on amounts.
    private void FormatSalesCell(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.Value == null) return;
        var name = salesGrid.Columns[e.ColumnIndex].Name;
        if (name == "Date" && DateTime.TryParse(e.Value.ToString(), out var date))
        { e.Value = date.ToString("MMM d, yyyy  h:mm tt"); e.FormattingApplied = true; }
        else if (name == "Amount (PHP)" && e.Value.ToString() is { Length: > 0 } amount)
        { e.Value = "₱" + amount; e.FormattingApplied = true; }
        else if (name == "Customer" && string.IsNullOrEmpty(e.Value.ToString()) && e.CellStyle != null)
        { e.Value = "—"; e.CellStyle.ForeColor = CrmTheme.Muted; e.FormattingApplied = true; }
    }

    private void SetGridState(string? text, bool error = false)
    {
        gridState.Text = text ?? "";
        gridState.ForeColor = error ? CrmTheme.Warning : CrmTheme.Muted;
        gridState.Visible = !string.IsNullOrEmpty(text);
        if (gridState.Visible) gridState.BringToFront();
    }

    private void SetMessage(string text, MessageKind kind)
    {
        message.Text = text;
        message.ForeColor = kind switch
        {
            MessageKind.Success => CrmTheme.Success,
            MessageKind.Warning => CrmTheme.Warning,
            MessageKind.Error => CrmTheme.Danger,
            _ => CrmTheme.Muted
        };
    }

    private void SetStat(string key, string text) { if (stats.TryGetValue(key, out var l)) l.Text = text; }

    private void UpdatePrice()
    {
        if (productPicker.SelectedItem is ProductOption item)
        {
            var over = quantityPicker.Value > item.Available;
            var at = branchPicker.SelectedItem is Choice b ? branchCodes.GetValueOrDefault(b.Id, "branch") : "branch";
            pricePreview.Text = $"Unit price ₱{item.Price:N2}  ×  {quantityPicker.Value:N0}     •     Available at {at}: {item.Available:0.##}" +
                                (over ? "  (exceeds stock)" : "");
            pricePreview.ForeColor = over ? CrmTheme.Warning : CrmTheme.Muted;
            totalValue.Text = $"₱{(item.Price * quantityPicker.Value):N2}";
        }
        else
        {
            pricePreview.ForeColor = CrmTheme.Muted;
            pricePreview.Text = loadingStock ? "Loading products for this branch…"
                : branchProducts.Count == 0 ? NoProductsText
                : productSearch.Text.Trim().Length > 0 && productPicker.Items.Count == 0 ? $"No products match \"{productSearch.Text.Trim()}\" at this branch."
                : "Choose a product to see the estimated total.";
            totalValue.Text = "₱0.00";
        }
    }

    private async Task RefreshAsync()
    {
        createButton.Enabled = false;
        refreshButton.Enabled = false;
        SetMessage("Loading customers, products and orders…", MessageKind.Info);
        if (!loadedOnce) SetGridState("Loading orders…");
        try
        {
            var prefix = $"tenant/{ApiClient.CompanyId}/";
            var oldCustomer = (customerPicker.SelectedItem as Choice)?.Id;
            using var customerResponse = await ApiClient.Http.GetAsync(prefix + "customers");
            customerResponse.EnsureSuccessStatusCode();
            using var ordersResponse = await ApiClient.Http.GetAsync(prefix + "reports/sales");
            ordersResponse.EnsureSuccessStatusCode();
            // Phase 8C: active branches for the selling-branch picker (keeps the current choice; defaults to MAIN).
            using var branchResponse = await ApiClient.Http.GetAsync(prefix + "branches");
            branchResponse.EnsureSuccessStatusCode();
            using (var branchDoc = JsonDocument.Parse(await branchResponse.Content.ReadAsStringAsync()))
            {
                var oldBranch = (branchPicker.SelectedItem as Choice)?.Id;
                var active = new List<Choice>();
                branchCodes.Clear();
                foreach (var b in branchDoc.RootElement.EnumerateArray())
                {
                    branchCodes[Int(b, "branchId")] = Str(b, "branchCode");
                    if (b.TryGetProperty("isActive", out var act) && act.GetBoolean())
                        active.Add(new Choice(Int(b, "branchId"), $"{Str(b, "branchCode")}  •  {Str(b, "branchName")}"));
                }
                loadingBranches = true;
                branchPicker.DataSource = null;
                branchPicker.DataSource = active.ToArray();
                branchPicker.SelectedItem = active.FirstOrDefault(x => x.Id == oldBranch) ?? active.FirstOrDefault(x => x.Id == 1) ?? active.FirstOrDefault();
                loadingBranches = false;
            }
            // Phase 8C: saleable products of the selected branch (also refreshes quantities after a sale).
            await LoadBranchStockAsync();
            using var customerDoc = JsonDocument.Parse(await customerResponse.Content.ReadAsStringAsync());
            using var orderDoc = JsonDocument.Parse(await ordersResponse.Content.ReadAsStringAsync());

            customers.Clear();
            customerNames.Clear();
            foreach (var c in customerDoc.RootElement.EnumerateArray())
            {
                customers.Add(new Choice(Int(c, "customerId"), $"{Str(c, "customerName")}  •  ID {Int(c, "customerId")}"));
                customerNames[Int(c, "customerId")] = Str(c, "customerName");
            }
            customerPicker.DataSource = null;
            customerPicker.DataSource = customers.ToArray();
            if (oldCustomer.HasValue && customers.Any(x => x.Id == oldCustomer))
                customerPicker.SelectedItem = customers.First(x => x.Id == oldCustomer);

            var table = new DataTable();
            table.Columns.Add("Order ID");
            table.Columns.Add("Customer ID");
            table.Columns.Add("Customer");   // name looked up from the customers API (blank if unknown)
            table.Columns.Add("Branch");     // Phase 8C: selling branch ("—" for orders before branches existed)
            table.Columns.Add("Date");
            table.Columns.Add("Status");
            table.Columns.Add("Amount (PHP)");
            int total = 0, paid = 0, pending = 0;
            decimal paidSales = 0m;
            foreach (var o in orderDoc.RootElement.EnumerateArray())
            {
                total++;
                var orderStatus = Str(o, "status");
                if (orderStatus.Equals("Paid", StringComparison.OrdinalIgnoreCase) || orderStatus.Equals("Delivered", StringComparison.OrdinalIgnoreCase) ||
                    orderStatus.Equals("OutForDelivery", StringComparison.OrdinalIgnoreCase))   // Phase 8D: still a paid sale
                { paid++; paidSales += Decimal(o, "totalAmount"); }
                else if (orderStatus.Equals("Pending", StringComparison.OrdinalIgnoreCase)) pending++;
                table.Rows.Add(Int(o, "orderId"), Int(o, "customerId"), customerNames.GetValueOrDefault(Int(o, "customerId"), ""),
                    branchCodes.GetValueOrDefault(Int(o, "branchId"), "—"),
                    Str(o, "orderDate"), orderStatus, Decimal(o, "totalAmount").ToString("N2"));
            }
            allOrders = table;   // full list; the grid shows the filtered view of it
            SetStat("orders", total.ToString("N0"));
            SetStat("paid", paid.ToString("N0"));
            SetStat("pending", pending.ToString("N0"));
            SetStat("sales", "₱" + paidSales.ToString("N0"));
            loadedOnce = true;
            orderFilters.SetChoices(statusFilter, new[] { "All statuses" }.Concat(table.Rows.Cast<DataRow>()
                .Select(r => r["Status"]?.ToString() ?? "").Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s)));
            dateFilter.SuggestRange(table.Rows.Cast<DataRow>().Select(r => DateTime.TryParse(r["Date"]?.ToString(), out var d) ? d : DateTime.MinValue));
            ApplyOrderFilter();

            if (customers.Count == 0)
                SetMessage("No customers found. Add customers before creating orders.", MessageKind.Warning);
            else
                ShowStockMessage();
            UpdatePrice();
        }
        catch (Exception ex)
        {
            SetMessage("Could not load sales information. Check the API connection and login, then press Refresh Data.", MessageKind.Error);
            if (!loadedOnce) SetGridState("Orders could not be loaded.\nCheck that the API is running and you are signed in, then press Refresh Data.\n\n" + ex.Message, true);
        }
        finally
        {
            refreshButton.Enabled = true;
            UpdateCreateEnabled();
        }
    }

    private async Task CreateOrderAsync()
    {
        if (branchPicker.SelectedItem is not Choice branch)
        {
            SetMessage("⚠  Choose the selling branch first.", MessageKind.Warning);
            branchPicker.Focus();
            return;
        }
        if (customerPicker.SelectedItem is not Choice customer || productPicker.SelectedItem is not ProductOption product)
        {
            SetMessage("⚠  Choose a customer and a product first.", MessageKind.Warning);
            (customerPicker.SelectedItem == null ? customerPicker : productPicker).Focus();
            return;
        }
        // Stale-selection guard: the chosen product must belong to the list loaded for THIS branch.
        // (The API still validates stock atomically; this only stops submitting an outdated choice.)
        if (loadingStock || stockLoadedForBranchId != branch.Id || !branchProducts.Any(p => p.ProductId == product.ProductId))
        {
            SetMessage("⚠  The product list is being refreshed for the selected branch. Choose the product again.", MessageKind.Warning);
            UpdateCreateEnabled();
            return;
        }
        submitting = true;
        createButton.Enabled = false;
        var buttonText = createButton.Text;
        createButton.Text = "Creating…";
        SetMessage("Submitting order…", MessageKind.Info);
        try
        {
            var quantity = (int)quantityPicker.Value;
            var signature = $"{branch.Id}|{customer.Id}|{product.ProductId}|{quantity}";
            if (pendingRequestId is null || pendingRequestSignature != signature)
            {
                pendingRequestId = Guid.NewGuid();
                pendingRequestSignature = signature;
            }
            var order = new
            {
                customerId = customer.Id,
                branchId = branch.Id,
                clientRequestId = pendingRequestId,
                items = new[] { new { productId = product.ProductId, quantity } }
            };
            using var response = await ApiClient.Http.PostAsJsonAsync($"tenant/{ApiClient.CompanyId}/orders", order);
            var body = await response.Content.ReadAsStringAsync();
            // The server answered definitively (success or rejection): the next submission is a new order.
            pendingRequestId = null;
            pendingRequestSignature = null;

            if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                // Phase 8B: insufficient stock. The form stays open; nothing was saved or deducted.
                var text = ApiMessage(body) ?? $"Insufficient Stock. Requested: {quantity}.";
                SetMessage("⚠  " + text, MessageKind.Error);
                MessageBox.Show(this, text, "Insufficient Stock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                await RefreshAsync();      // show the current availability
                SetMessage("⚠  " + text, MessageKind.Error);
                return;
            }
            if (!response.IsSuccessStatusCode)
            {
                var detail = ApiMessage(body) ?? body;
                SetMessage($"Order failed ({(int)response.StatusCode}). {detail}", MessageKind.Error);
                MessageBox.Show(this, $"Order failed ({(int)response.StatusCode}).\n{detail}", "Order", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var remaining = RemainingStock(body, product.ProductId);
            var duplicate = body.Contains("\"duplicate\":true", StringComparison.OrdinalIgnoreCase);
            MessageBox.Show(this,
                duplicate ? "This order was already recorded. No additional stock was deducted."
                          : "Order created successfully." + (remaining is decimal r ? $"\nRemaining stock: {r:0.##}" : ""),
                "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
            quantityPicker.Value = 1;
            await RefreshAsync();          // reloads inventory, so the Available figure reflects the sale
            SetMessage("✓  Order created successfully." + (remaining is decimal r2 ? $" Remaining stock: {r2:0.##}." : ""), MessageKind.Success);
        }
        catch (Exception ex)
        {
            // Network/timeout: keep pendingRequestId so pressing Create Order again with the same
            // selection re-sends the same key and cannot create a second order.
            SetMessage("Order could not be submitted. " + ex.Message, MessageKind.Error);
            MessageBox.Show(this, "Order could not be submitted.\n" + ex.Message +
                "\n\nIf you retry with the same customer, product and quantity, the order will not be duplicated.",
                "Order", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            createButton.Text = buttonText;
            submitting = false;
            UpdateCreateEnabled();
        }
    }

    private bool loadingBranches;

    private const string NoProductsText = "No products currently available at this branch.";

    // Phase 8C UI: loads ONLY the selected branch's saleable products (active, quantity > 0) in one request.
    // Out-of-order responses (quick branch switching) are ignored via a sequence number. Until the list for
    // the selected branch has loaded, order creation is disabled.
    private async Task LoadBranchStockAsync()
    {
        var seq = ++stockRequestSeq;
        var branch = branchPicker.SelectedItem as Choice;
        var keep = (productPicker.SelectedItem as ProductOption)?.ProductId;
        loadingStock = true;
        stockLoadedForBranchId = null;
        branchProducts.Clear();
        productPicker.Items.Clear();
        UpdatePrice();
        UpdateCreateEnabled();

        var loaded = new List<ProductOption>();
        string? error = null;
        if (branch is not null)
        {
            try
            {
                using var response = await ApiClient.Http.GetAsync(
                    $"tenant/{ApiClient.CompanyId}/branches/{branch.Id}/inventory?availableOnly=true");
                response.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                foreach (var row in doc.RootElement.EnumerateArray())
                {
                    var qty = Decimal(row, "quantityOnHand");
                    var active = !row.TryGetProperty("isActive", out var a) || a.ValueKind != JsonValueKind.False;
                    if (qty <= 0 || !active) continue;   // defensive: the server already filters
                    loaded.Add(new ProductOption(Int(row, "productId"), Str(row, "productCode"), Str(row, "productName"),
                        Decimal(row, "unitPrice"), qty));
                }
            }
            catch (Exception ex) { error = ex.Message; }
        }

        if (seq != stockRequestSeq) return;   // a newer branch selection is already loading
        branchProducts.AddRange(loaded.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase));
        stockLoadedForBranchId = error is null ? branch?.Id : null;
        loadingStock = false;
        ApplyProductFilter(keep);
        if (error is not null) SetMessage("Could not load products for this branch. " + error, MessageKind.Warning);
        else ShowStockMessage();
    }

    // Local filtering (no API call per keystroke). A previous selection is kept only if it is still in the
    // filtered list for this branch; otherwise nothing is selected (a single search match is auto-selected).
    private void ApplyProductFilter(int? keepProductId = null)
    {
        keepProductId ??= (productPicker.SelectedItem as ProductOption)?.ProductId;
        var term = productSearch.Text.Trim();
        var matches = branchProducts.Where(p => p.Matches(term)).ToArray();
        productPicker.BeginUpdate();
        productPicker.Items.Clear();
        productPicker.Items.AddRange(matches.Cast<object>().ToArray());
        productPicker.EndUpdate();
        var keep = matches.FirstOrDefault(p => p.ProductId == keepProductId);
        if (keep is not null) productPicker.SelectedItem = keep;
        else if (term.Length > 0 && matches.Length == 1) productPicker.SelectedIndex = 0;
        else productPicker.SelectedIndex = -1;
        UpdatePrice();
        UpdateCreateEnabled();
    }

    private void UpdateCreateEnabled() =>
        createButton.Enabled = !submitting && !loadingStock && customers.Count > 0 &&
                               branchPicker.SelectedItem is Choice b && stockLoadedForBranchId == b.Id &&
                               productPicker.SelectedItem is ProductOption;

    private void ShowStockMessage()
    {
        var code = branchPicker.SelectedItem is Choice b ? branchCodes.GetValueOrDefault(b.Id, "this branch") : "this branch";
        if (branchProducts.Count == 0) SetMessage(NoProductsText, MessageKind.Warning);
        else SetMessage($"{branchProducts.Count:N0} product(s) in stock at {code}. Search by name or code, then choose a product.", MessageKind.Info);
    }

    // Phase 8B: structured API errors carry a "message" property.
    private static string? ApiMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                ? m.GetString() : null;
        }
        catch (JsonException) { return string.IsNullOrWhiteSpace(body) ? null : body.Trim('"'); }
    }

    private static decimal? RemainingStock(string body, int productId)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return null;
            foreach (var i in items.EnumerateArray())
                if (Int(i, "productId") == productId) return Decimal(i, "remainingStock");
        }
        catch (JsonException) { }
        return null;
    }

    private static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    private static decimal Decimal(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m;
    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ToString() : "";
}
