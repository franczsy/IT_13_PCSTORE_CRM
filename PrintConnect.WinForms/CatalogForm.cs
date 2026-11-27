using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net.Http.Json;
using System.Text.Json;
using System.Windows.Forms;

namespace PrintConnect.WinForms;

public class CatalogForm : Form
{
    private readonly bool inventoryMode;
    private readonly DataGridView grid = new() { Dock = DockStyle.Fill, ReadOnly = true, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, AllowUserToAddRows = false };
    private readonly TextBox search = new() { Width = 240, PlaceholderText = "Search code or name" };
    private readonly Label status = new() { AutoSize = true, ForeColor = Color.DarkSlateGray };
    private JsonElement[] rows = Array.Empty<JsonElement>();
    private string PathPrefix => $"tenant/{ApiClient.CompanyId}/";

    private readonly Label summary = CrmTheme.Label("", 11, true);

    // UI-only state: loading / empty / error overlay, row counter, and the stat cards.
    private readonly Label stateLabel = CrmTheme.EmptyState("");
    private readonly Label countLabel = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Dock = DockStyle.Right, TextAlign = ContentAlignment.MiddleRight };
    private readonly Dictionary<string, Label> stats = new();

    // Advanced filtering (UI only).
    private static readonly string[] StockOptions = { "All stock levels", "IN STOCK", "LOW STOCK", "OUT OF STOCK" };
    private static readonly Dictionary<string, int> StockCardFilter = new() { ["items"] = 0, ["in"] = 1, ["low"] = 2, ["out"] = 3 };
    private readonly FilterBar filters = new();
    private ComboBox? stockFilter;
    private ComboBox? activeFilter;
    private NumberRangeFilter? priceRange;
    private readonly Dictionary<string, (RoundedCard Card, Color Accent)> statCards = new();

    // Same rule Display() uses for the inventory Status column.
    private static string StockState(JsonElement x) =>
        GetDecimal(x, "quantityOnHand") <= 0 ? "OUT OF STOCK" : GetDecimal(x, "quantityOnHand") <= GetDecimal(x, "reorderLevel") ? "LOW STOCK" : "IN STOCK";

    private bool PassesFilters(JsonElement x)
    {
        if (inventoryMode)
            return stockFilter == null || stockFilter.SelectedIndex <= 0 || StockState(x) == StockOptions[stockFilter.SelectedIndex];
        bool active = GetBool(x, "isActive");
        if (activeFilter != null && activeFilter.SelectedIndex == 1 && !active) return false;
        if (activeFilter != null && activeFilter.SelectedIndex == 2 && active) return false;
        return priceRange == null || priceRange.Predicate()(GetDecimal(x, "unitPrice"));
    }

    // Inventory: the stat card matching the current stock filter gets a coloured outline.
    private void HighlightStockCard()
    {
        if (stockFilter == null) return;
        foreach (var (key, entry) in statCards)
            entry.Card.BorderColor = StockCardFilter.TryGetValue(key, out var idx) && idx == stockFilter.SelectedIndex && idx > 0 ? entry.Accent : CrmTheme.Border;
    }
    private bool loadedOnce;
    private string Noun => inventoryMode ? "inventory items" : "products";

    private int S(int value) => CrmTheme.Px(this, value);

    public CatalogForm(bool inventory)
    {
        inventoryMode = inventory;
        Text = inventory ? "PC Store CRM | Inventory" : "PC Store CRM | Products";
        Size = new Size(1130, 720);
        MinimumSize = new Size(960, 600);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = CrmTheme.Background;
        Font = new Font("Segoe UI", 10);

        var outer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(24), S(16), S(24), S(20)), BackColor = CrmTheme.Background };

        // Page header.
        var header = new Panel { Dock = DockStyle.Top, Height = S(76), BackColor = CrmTheme.Background };
        header.Controls.Add(new Label
        {
            Text = inventory ? "Inventory" : "Products", AutoSize = true, ForeColor = CrmTheme.Text,
            Font = new Font("Segoe UI", 22, FontStyle.Bold), Location = new Point(0, 0)
        });
        header.Controls.Add(new Label
        {
            Text = inventory ? "Monitor quantity on hand (company-wide totals across all branches), reorder levels and stock alerts." : "Manage and view your PC store products.",
            AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 10), Location = new Point(S(3), S(46))
        });

        // Stat cards (values come from the loaded API rows in Display()).
        var statRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(94), RowCount = 1, Margin = Padding.Empty, Padding = new Padding(0, 0, 0, S(12)) };
        var statDefs = inventory
            ? new[] { ("INVENTORY ITEMS", "items", CrmTheme.Secondary), ("IN STOCK", "in", CrmTheme.Success), ("LOW STOCK", "low", CrmTheme.Warning), ("OUT OF STOCK", "out", CrmTheme.Danger) }
            : new[] { ("TOTAL PRODUCTS", "total", CrmTheme.Secondary), ("ACTIVE", "active", CrmTheme.Success), ("ARCHIVED", "archived", CrmTheme.Muted) };
        statRow.ColumnCount = statDefs.Length;
        for (int i = 0; i < statDefs.Length; i++)
        {
            statRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / statDefs.Length));
            statRow.Controls.Add(StatCard(statDefs[i].Item1, statDefs[i].Item2, statDefs[i].Item3, i == 0, i == statDefs.Length - 1), i, 0);
        }

        // Main card: toolbar, grid (+ dark scrollbar, state overlay), footer.
        var card = new RoundedCard { Dock = DockStyle.Fill, Padding = new Padding(S(16), S(14), S(12), S(8)) };

        // Toolbar: search left, actions right, equal 40px control height, divider underneath.
        var toolbar = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(66), ColumnCount = 2, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(0, 0, 0, S(14)), BackColor = CrmTheme.Panel };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(340)));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.Paint += (_, e) => { using var pen = new Pen(CrmTheme.Border); e.Graphics.DrawLine(pen, 0, toolbar.Height - S(4), toolbar.Width, toolbar.Height - S(4)); };
        search.PlaceholderText = "Search by product code or name…";
        var searchField = new SearchField(search) { Dock = DockStyle.Top, Margin = new Padding(0, 0, S(16), 0) };
        toolbar.Controls.Add(searchField, 0, 0);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty, BackColor = CrmTheme.Panel };
        toolbar.Controls.Add(actions, 1, 0);

        var refresh = Button("↻  Refresh", async () => await LoadRows());
        var add = Button(inventory ? "Set Stock" : "+  Add Product", async () => await Edit());
        // Right-to-left flow: first added appears right-most. Visual order: Add, Edit, Archive, Refresh.
        actions.Controls.Add(StyleToolButton(refresh, ToolButtonKind.Secondary));
        if (!inventoryMode) actions.Controls.Add(StyleToolButton(Button("Archive Product", async () => await Archive()), ToolButtonKind.Danger));
        if (!inventoryMode) actions.Controls.Add(StyleToolButton(Button("Edit Product", async () => await EditExisting()), ToolButtonKind.Secondary));
        actions.Controls.Add(StyleToolButton(add, ToolButtonKind.Primary));
        search.TextChanged += (_, _) => Display();

        CrmTheme.Grid(grid);
        StyleGrid();
        var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = CrmTheme.Panel, Padding = new Padding(0, S(6), 0, 0) };
        var bar = DarkScrollBar.AttachTo(grid);
        bar.Width = S(12);
        stateLabel.Font = new Font("Segoe UI", 10.5f);
        gridHost.Controls.Add(grid);
        gridHost.Controls.Add(stateLabel);
        gridHost.Controls.Add(bar);
        stateLabel.BringToFront();

        var footer = new Panel { Dock = DockStyle.Bottom, Height = S(32), Padding = new Padding(S(2), S(8), S(8), 0), BackColor = CrmTheme.Panel };
        status.ForeColor = CrmTheme.Muted;
        status.Dock = DockStyle.Left;
        footer.Controls.Add(status);
        footer.Controls.Add(countLabel);

        // Filters (client-side on the loaded rows; combine with the search box).
        filters.FiltersChanged += (_, _) => Display();
        if (inventoryMode)
        {
            stockFilter = filters.AddChoice("Stock status", StockOptions, 150);
            stockFilter.SelectedIndexChanged += (_, _) => HighlightStockCard();
        }
        else
        {
            activeFilter = filters.AddChoice("Status", new[] { "All products", "Active", "Archived" }, 140);
            priceRange = filters.AddNumberRange("Price");
        }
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
        Shown += async (_, _) => await LoadRows();
    }

    private enum ToolButtonKind { Primary, Secondary, Danger }

    private Button StyleToolButton(Button button, ToolButtonKind kind)
    {
        button.AutoSize = true;
        button.MinimumSize = new Size(S(116), S(40));
        button.Height = S(40);
        button.Margin = new Padding(S(10), 0, 0, 0);
        button.Padding = new Padding(S(8), 0, S(8), 0);
        button.FlatAppearance.BorderSize = 0;
        switch (kind)
        {
            case ToolButtonKind.Danger:
                button.BackColor = CrmTheme.Blend(CrmTheme.Panel, CrmTheme.Danger, 0.16f);
                button.ForeColor = Color.FromArgb(252, 165, 165);
                button.FlatAppearance.MouseOverBackColor = CrmTheme.Blend(CrmTheme.Panel, CrmTheme.Danger, 0.30f);
                button.FlatAppearance.MouseDownBackColor = CrmTheme.Blend(CrmTheme.Panel, CrmTheme.Danger, 0.42f);
                break;
            case ToolButtonKind.Secondary:
                button.BackColor = CrmTheme.Header;
                button.ForeColor = CrmTheme.Text;
                break;
        }
        return button;
    }

    private Control StatCard(string caption, string key, Color accent, bool first, bool last)
    {
        var card = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(first ? 0 : S(6), 0, last ? 0 : S(6), 0), Padding = new Padding(S(18), S(10), S(12), S(8)) };
        var value = new Label
        {
            Text = "—", Dock = DockStyle.Fill, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = CrmTheme.Text, BackColor = Color.Transparent, Font = new Font("Segoe UI", 18, FontStyle.Bold)
        };
        var cap = new Label
        {
            Text = "●  " + caption, Dock = DockStyle.Top, Height = S(20), AutoSize = false,
            ForeColor = accent, BackColor = Color.Transparent, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold)
        };
        card.Controls.Add(value);
        card.Controls.Add(cap);
        stats[key] = value;
        statCards[key] = (card, accent);
        if (inventoryMode && StockCardFilter.TryGetValue(key, out var filterIndex))
        {
            // Clickable inventory stat card = shortcut for the Stock status filter.
            var tip = new ToolTip();
            foreach (Control target in new Control[] { card, value, cap })
            {
                target.Cursor = Cursors.Hand;
                tip.SetToolTip(target, filterIndex == 0 ? "Show all inventory items" : $"Show only {caption.ToLowerInvariant()} items");
                target.Click += (_, _) => { if (stockFilter != null) stockFilter.SelectedIndex = filterIndex; };
            }
            card.MouseEnter += (_, _) => { if (card.BorderColor == CrmTheme.Border) card.BorderColor = CrmTheme.Hover; };
            card.MouseLeave += (_, _) => HighlightStockCard();
        }
        return card;
    }

    private void StyleGrid()
    {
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
        // Full product name / code as a tooltip whenever the cell text is cut off.
        grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
            if (grid.Columns[e.ColumnIndex].DataPropertyName is not ("Name" or "Code")) return;
            var cell = grid[e.ColumnIndex, e.RowIndex];
            if (cell.PreferredSize.Width > grid.Columns[e.ColumnIndex].Width) e.ToolTipText = cell.FormattedValue?.ToString() ?? "";
        };
        CrmTheme.DoubleBuffer(grid);
        // Hooks attached once per page instance.
        grid.DataBindingComplete += (_, _) => TidyColumns();
        grid.CellPainting += PaintStatusCell;
        if (inventoryMode)
        {
            // Attached before the hover hook so the hovered row still lights up.
            grid.CellFormatting += TintStockRow;
            grid.RowPostPaint += PaintStockEdge;
        }
        CrmTheme.EnableRowHover(grid);
    }

    private readonly Font qtyFont = new("Segoe UI", 10, FontStyle.Bold);

    private static Color? StockAccent(DataGridViewRow row) => row.DataBoundItem is InventoryRow item
        ? item.Status switch { "OUT OF STOCK" => CrmTheme.Danger, "LOW STOCK" => CrmTheme.Warning, _ => null }
        : null;

    // Low / out-of-stock rows get a faint amber / red tint and a coloured quantity.
    private void TintStockRow(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || e.CellStyle == null || e.RowIndex >= grid.RowCount) return;
        if (StockAccent(grid.Rows[e.RowIndex]) is not Color accent) return;
        e.CellStyle.BackColor = CrmTheme.Blend(CrmTheme.Panel, accent, 0.10f);
        if (grid.Columns[e.ColumnIndex].DataPropertyName == "Stock")
        {
            e.CellStyle.ForeColor = accent;
            e.CellStyle.SelectionForeColor = Color.White;
            e.CellStyle.Font = qtyFont;
        }
    }

    // Thin coloured bar on the left edge of alert rows.
    private void PaintStockEdge(object? sender, DataGridViewRowPostPaintEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= grid.RowCount || StockAccent(grid.Rows[e.RowIndex]) is not Color accent) return;
        using var brush = new SolidBrush(accent);
        e.Graphics.FillRectangle(brush, e.RowBounds.X, e.RowBounds.Y + 1, S(3), e.RowBounds.Height - 2);
    }

    // Header text, number formats, alignment and widths for the bound record columns.
    private void TidyColumns()
    {
        void Col(string property, string header, float weight, int minPx, DataGridViewContentAlignment align = DataGridViewContentAlignment.MiddleLeft, string? format = null)
        {
            var c = grid.Columns.Cast<DataGridViewColumn>().FirstOrDefault(x => x.DataPropertyName == property);
            if (c == null) return;
            c.HeaderText = header;
            c.FillWeight = weight;
            c.MinimumWidth = S(minPx);
            c.SortMode = DataGridViewColumnSortMode.NotSortable;
            c.DefaultCellStyle.Alignment = align;
            c.HeaderCell.Style.Alignment = align;
            if (format != null) c.DefaultCellStyle.Format = format;
        }
        var right = DataGridViewContentAlignment.MiddleRight;
        Col("ProductId", "ID", 7, 56, DataGridViewContentAlignment.MiddleCenter);
        Col("Code", "Product Code", 18, 120);
        Col("Name", "Product Name", 45, 220);
        Col("PricePHP", "Price", 15, 120, right, "₱#,##0.00");
        Col("Stock", "Qty on Hand", 13, 110, right, "#,##0.##");
        Col("ReorderLevel", "Reorder Level", 13, 116, right, "#,##0.##");
        Col("Status", "Status", 16, 150);
        var code = grid.Columns.Cast<DataGridViewColumn>().FirstOrDefault(x => x.DataPropertyName == "Code");
        if (code != null)
        {
            code.DefaultCellStyle.ForeColor = CrmTheme.Secondary;
            code.DefaultCellStyle.Font = new Font("Segoe UI Semibold", 10);
        }
        var name = grid.Columns.Cast<DataGridViewColumn>().FirstOrDefault(x => x.DataPropertyName == "Name");
        if (name != null) name.DefaultCellStyle.Font = new Font("Segoe UI", 10.5f);
    }

    private void PaintStatusCell(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Columns[e.ColumnIndex].DataPropertyName != "Status") return;
        var value = e.FormattedValue?.ToString();
        var color = string.Equals(value, "Archived", StringComparison.OrdinalIgnoreCase) ? CrmTheme.Muted : CrmTheme.StatusColor(value);
        CrmTheme.PaintStatusPill(e, color);
    }

    // Loading / empty / error message shown over the grid area.
    private void SetState(string? message, bool error = false)
    {
        stateLabel.Text = message ?? "";
        stateLabel.ForeColor = error ? CrmTheme.Warning : CrmTheme.Muted;
        stateLabel.Visible = !string.IsNullOrEmpty(message);
        if (stateLabel.Visible) stateLabel.BringToFront();
    }

    private async System.Threading.Tasks.Task EditExisting()
    {
        var selected = Selected();
        if (!selected.HasValue || selected.Value.ValueKind == JsonValueKind.Undefined)
        {
            MessageBox.Show("Select a product first."); return;
        }
        await ProductEditor(selected);
    }
    private static Button Button(string title, Action action)
    {
        var button = CrmTheme.Button(title, title.Contains("Add") || title.Contains("Stock"));
        button.Click += (_, _) => action(); return button;
    }
    private async System.Threading.Tasks.Task LoadRows()
    {
        if (!loadedOnce) SetState($"Loading {Noun}…");
        status.Text = "Loading…";
        try
        {
            var url = PathPrefix + (inventoryMode ? "inventory" : "products");
            using var response = await ApiClient.Http.GetAsync(url);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            rows = doc.RootElement.EnumerateArray().Select(x => x.Clone()).ToArray();
            loadedOnce = true;
            Display(); status.Text = $"Loaded {rows.Length} records from the API.";
        }
        catch (Exception ex)
        {
            status.Text = "Load failed";
            // Inline error state instead of a pop-up; the Refresh button retries.
            if (rows.Length == 0)
                SetState($"Could not load {Noun}.\nCheck that the API is running and you are signed in, then press Refresh.\n\n{ex.Message}", true);
            else
                status.Text = "Load failed – showing the last loaded data. " + ex.Message;
        }
    }
    private void Display()
    {
        var filter = search.Text.Trim();
        if (inventoryMode)
        {
            var outOfStock = rows.Count(x => GetDecimal(x, "quantityOnHand") <= 0);
            var low = rows.Count(x => GetDecimal(x, "quantityOnHand") > 0 && GetDecimal(x, "quantityOnHand") <= GetDecimal(x, "reorderLevel"));
            summary.Text = $"Inventory items: {rows.Length}     |     Low stock: {low}     |     Out of stock: {outOfStock}";
            SetStat("items", rows.Length); SetStat("in", rows.Length - low - outOfStock); SetStat("low", low); SetStat("out", outOfStock);
        }
        else
        {
            summary.Text = $"Total products: {rows.Length}     |     Active: {rows.Count(x => GetBool(x, "isActive"))}     |     Archived: {rows.Count(x => !GetBool(x, "isActive"))}";
            SetStat("total", rows.Length); SetStat("active", rows.Count(x => GetBool(x, "isActive"))); SetStat("archived", rows.Count(x => !GetBool(x, "isActive")));
        }
        if (inventoryMode)
        {
            grid.DataSource = rows.Where(x => Matches(x, filter) && PassesFilters(x)).Select(x => new InventoryRow(
                GetInt(x, "productId"), GetString(x, "productCode"), GetString(x, "productName"),
                GetDecimal(x, "quantityOnHand"), GetDecimal(x, "reorderLevel"),
                GetDecimal(x, "quantityOnHand") <= 0 ? "OUT OF STOCK" : GetDecimal(x, "quantityOnHand") <= GetDecimal(x, "reorderLevel") ? "LOW STOCK" : "IN STOCK")).ToList();
        }
        else
        {
            grid.DataSource = rows.Where(x => Matches(x, filter) && PassesFilters(x)).Select(x => new ProductRow(
                GetInt(x, "productId"), GetString(x, "productCode"), GetString(x, "productName"),
                GetDecimal(x, "unitPrice"), GetBool(x, "isActive") ? "Active" : "Archived")).ToList();
        }
        int shown = grid.RowCount;
        countLabel.Text = $"Showing {shown:N0} of {rows.Length:N0} records";
        if (!loadedOnce) return;
        if (rows.Length == 0)
            SetState(inventoryMode ? "No inventory records yet.\nUse Set Stock to record quantities for a product." : "No products yet.\nUse + Add Product to create your first product.");
        else if (shown == 0)
            SetState($"No {Noun} match the current search and filters.\nPress Reset Filters to show all {Noun}.");
        else SetState(null);
    }
    private void SetStat(string key, int value)
    {
        if (stats.TryGetValue(key, out var label)) label.Text = value.ToString("N0");
    }
    private static bool Matches(JsonElement row, string filter) => string.IsNullOrWhiteSpace(filter) ||
        GetString(row, "productCode").Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        GetString(row, "productName").Contains(filter, StringComparison.OrdinalIgnoreCase);
    private static string GetString(JsonElement e, string key) => e.TryGetProperty(key, out var v) ? v.ToString() : "";
    private static int GetInt(JsonElement e, string key) => e.GetProperty(key).GetInt32();
    private static decimal GetDecimal(JsonElement e, string key) => e.GetProperty(key).GetDecimal();
    private static bool GetBool(JsonElement e, string key) => e.GetProperty(key).GetBoolean();
    private JsonElement? Selected()
    {
        if (grid.CurrentRow?.DataBoundItem == null) return null;
        int id = inventoryMode ? ((InventoryRow)grid.CurrentRow.DataBoundItem).ProductId : ((ProductRow)grid.CurrentRow.DataBoundItem).ProductId;
        var match = rows.FirstOrDefault(x => GetInt(x, "productId") == id);
        return match.ValueKind == JsonValueKind.Undefined ? null : match;
    }
    private async System.Threading.Tasks.Task Edit()
    {
        var selected = Selected();
        if (inventoryMode)
        {
            // Choose an existing product even when it has no inventory record yet.
            using var resp = await ApiClient.Http.GetAsync(PathPrefix + "products");
            if (!resp.IsSuccessStatusCode) { MessageBox.Show("Cannot load product catalog."); return; }
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var products = doc.RootElement.EnumerateArray().Where(x => GetBool(x, "isActive")).Select(x => new ProductChoice(GetInt(x, "productId"), GetString(x, "productCode") + " — " + GetString(x, "productName"))).ToList();
            if (products.Count == 0) { MessageBox.Show("Add a product first."); return; }

            // Phase 8C: stock is counted per branch. Load active branches and each branch's quantities so the
            // dialog edits the chosen branch's own quantity (the grid above shows company-wide totals).
            var branchChoices = new List<ProductChoice>();
            var branchQty = new Dictionary<(int Branch, int Product), decimal>();
            try
            {
                using var bresp = await ApiClient.Http.GetAsync(PathPrefix + "branches");
                bresp.EnsureSuccessStatusCode();
                using var bdoc = JsonDocument.Parse(await bresp.Content.ReadAsStringAsync());
                foreach (var b in bdoc.RootElement.EnumerateArray().Where(b => GetBool(b, "isActive")))
                {
                    var bid = GetInt(b, "branchId");
                    branchChoices.Add(new ProductChoice(bid, GetString(b, "branchCode") + " — " + GetString(b, "branchName")));
                    using var iresp = await ApiClient.Http.GetAsync(PathPrefix + $"branches/{bid}/inventory");
                    iresp.EnsureSuccessStatusCode();
                    using var idoc = JsonDocument.Parse(await iresp.Content.ReadAsStringAsync());
                    foreach (var r in idoc.RootElement.EnumerateArray()) branchQty[(bid, GetInt(r, "productId"))] = GetDecimal(r, "quantityOnHand");
                }
            }
            catch (Exception ex) { MessageBox.Show("Cannot load branches: " + ex.Message); return; }
            if (branchChoices.Count == 0) { MessageBox.Show("No active branch. Activate a branch first."); return; }

            using var form = new Form { Text = "Update Stock", Size = new Size(440, 290), StartPosition = FormStartPosition.CenterParent };
            var branchCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DataSource = branchChoices, DisplayMember = "Label", ValueMember = "Id", Width = 365 };
            var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DataSource = products, DisplayMember = "Label", ValueMember = "Id", Width = 365 };
            if (selected.HasValue && selected.Value.ValueKind != JsonValueKind.Undefined) combo.SelectedValue = GetInt(selected.Value, "productId");
            var qty = new NumericUpDown { Maximum = 100000000, DecimalPlaces = 0, Width = 365 };
            var reorder = new NumericUpDown { Maximum = 100000000, DecimalPlaces = 2, Width = 365 };
            void Populate()
            {
                if (combo.SelectedValue is not int productId || branchCombo.SelectedValue is not int branchId) return;
                qty.Value = branchQty.GetValueOrDefault((branchId, productId));
                var match = rows.FirstOrDefault(x => GetInt(x, "productId") == productId);
                reorder.Value = match.ValueKind == JsonValueKind.Undefined ? 0 : GetDecimal(match, "reorderLevel");
            }
            branchCombo.SelectedIndexChanged += (_, _) => Populate();
            // Live preview of the status this stock level will display (same rule as the table above).
            var preview = new Label { AutoSize = true };
            void UpdatePreview()
            {
                var state = qty.Value <= 0 ? "OUT OF STOCK" : qty.Value <= reorder.Value ? "LOW STOCK" : "IN STOCK";
                preview.Text = "●  " + state;
                preview.ForeColor = CrmTheme.StatusColor(state);
            }
            qty.ValueChanged += (_, _) => UpdatePreview();
            reorder.ValueChanged += (_, _) => UpdatePreview();
            combo.SelectedIndexChanged += (_, _) => Populate(); Populate();
            UpdatePreview();
            string? ValidateStock() => combo.SelectedValue is int ? null : "Choose a product to update.";
            if (!ShowFields(form, ValidateStock, ("Branch", branchCombo), ("Product", combo), ("Quantity at this branch", qty), ("Reorder level (company-wide)", reorder), ("Resulting status at this branch", preview))) return;
            await Send(System.Net.Http.HttpMethod.Put, PathPrefix + $"inventory/{combo.SelectedValue}?branchId={branchCombo.SelectedValue}", new { quantityOnHand = qty.Value, reorderLevel = reorder.Value });
        }
        else
        {
            // Add button creates; edit button invokes EditExisting below.
            await ProductEditor(null);
        }
    }
    private async System.Threading.Tasks.Task ProductEditor(JsonElement? selected)
    {
        using var form = new Form { Text = selected.HasValue ? "Edit Product" : "Add Product", Size = new Size(450, 335), StartPosition = FormStartPosition.CenterParent };
        var code = new TextBox { Width = 360, Text = selected.HasValue ? GetString(selected.Value, "productCode") : "", PlaceholderText = "e.g. CPU-I5-12400" };
        var name = new TextBox { Width = 360, Text = selected.HasValue ? GetString(selected.Value, "productName") : "", PlaceholderText = "e.g. Intel Core i5 Processor" };
        var price = new NumericUpDown { Width = 360, DecimalPlaces = 2, Maximum = 100000000, Value = selected.HasValue ? GetDecimal(selected.Value, "unitPrice") : 0, ThousandsSeparator = true };
        // Inline validation keeps the dialog open (and the typed values) when a required field is empty.
        string? Validate() => string.IsNullOrWhiteSpace(code.Text) || string.IsNullOrWhiteSpace(name.Text)
            ? "Product code and product name are required." : null;
        if (!ShowFields(form, Validate, ("Product code / SKU", code), ("Product name", name), ("Unit price (₱ PHP)", price))) return;
        if (string.IsNullOrWhiteSpace(code.Text) || string.IsNullOrWhiteSpace(name.Text)) { MessageBox.Show("Code and name are required."); return; }
        var data = new { productCode = code.Text.Trim(), productName = name.Text.Trim(), unitPrice = price.Value, isActive = true };
        await Send(selected.HasValue ? System.Net.Http.HttpMethod.Put : System.Net.Http.HttpMethod.Post,
            PathPrefix + "products" + (selected.HasValue ? "/" + GetInt(selected.Value, "productId") : ""), data);
    }
    private static bool ShowFields(Form form, params (string label, Control input)[] fields) => ShowFields(form, () => null, fields);

    // Themed editor dialog. 'validate' returns an error message, or null when the values are acceptable.
    private static bool ShowFields(Form form, Func<string?> validate, params (string label, Control input)[] fields)
    {
        CrmTheme.DialogStyle(form);
        int S(int v) => CrmTheme.Px(form, v);
        int inputWidth = S(400);
        var layout = new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = fields.Length * 2 + 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(S(24), S(18), S(24), S(18)), BackColor = CrmTheme.Panel, Location = Point.Empty
        };
        layout.Controls.Add(new Label { Text = form.Text, AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 15, FontStyle.Bold), Margin = new Padding(0, 0, 0, S(6)) });
        foreach (var (label, input) in fields)
        {
            layout.Controls.Add(new Label { Text = label.ToUpperInvariant(), AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Margin = new Padding(0, S(12), 0, S(5)) });
            if (input is Label info)
            {
                // Read-only information line (keeps its own colour).
                info.BackColor = CrmTheme.Panel;
                info.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
                info.Margin = Padding.Empty;
                layout.Controls.Add(info);
                continue;
            }
            input.BackColor = CrmTheme.Input;
            input.ForeColor = CrmTheme.Text;
            input.Font = new Font("Segoe UI", 11);
            input.Width = inputWidth;
            input.Margin = Padding.Empty;
            if (input is TextBox text) text.BorderStyle = BorderStyle.FixedSingle;
            if (input is ComboBox combo) combo.FlatStyle = FlatStyle.Flat;
            if (input is NumericUpDown number) number.BorderStyle = BorderStyle.FixedSingle;
            layout.Controls.Add(input);
        }
        var error = new Label { AutoSize = true, MaximumSize = new Size(inputWidth, 0), ForeColor = CrmTheme.Danger, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Margin = new Padding(0, S(12), 0, 0), Visible = false };
        layout.Controls.Add(error);
        var save = new Button { Text = "Save", Width = 110 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
        foreach (var (button, primary) in new[] { (save, true), (cancel, false) })
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.BackColor = primary ? CrmTheme.Accent : CrmTheme.Header;
            button.ForeColor = Color.White;
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(59, 158, 255) : CrmTheme.Hover;
            button.Font = new Font("Segoe UI", 10, FontStyle.Bold);
            button.Size = new Size(S(110), S(38));
            button.Cursor = Cursors.Hand;
            button.Margin = new Padding(S(10), 0, 0, 0);
        }
        save.Click += (_, _) =>
        {
            var problem = validate();
            if (problem == null) { form.DialogResult = DialogResult.OK; return; }
            error.Text = "⚠  " + problem;
            error.Visible = true;
        };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Width = inputWidth, Anchor = AnchorStyles.Right, Margin = new Padding(0, S(20), 0, 0), BackColor = CrmTheme.Panel };
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        layout.Controls.Add(buttons);
        form.Controls.Add(layout);
        form.AcceptButton = save; form.CancelButton = cancel;
        form.AutoSize = true;
        form.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        return form.ShowDialog() == DialogResult.OK;
    }
    private async System.Threading.Tasks.Task Archive()
    {
        var item = Selected(); if (!item.HasValue) { MessageBox.Show("Select a product first."); return; }
        if (MessageBox.Show("Archive this product? Existing orders remain intact.", "Confirm", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        await Send(System.Net.Http.HttpMethod.Delete, PathPrefix + "products/" + GetInt(item.Value, "productId"), null);
    }
    private async System.Threading.Tasks.Task Send(System.Net.Http.HttpMethod method, string url, object? payload)
    {
        try
        {
            using var req = new System.Net.Http.HttpRequestMessage(method, url);
            if (payload != null) req.Content = JsonContent.Create(payload);
            using var response = await ApiClient.Http.SendAsync(req);
            if (!response.IsSuccessStatusCode) { MessageBox.Show($"Request failed ({(int)response.StatusCode}):\n{await response.Content.ReadAsStringAsync()}"); return; }
            await LoadRows();
        }
        catch (Exception ex) { MessageBox.Show("Save failed: " + ex.Message); }
    }
    private record ProductRow(int ProductId, string Code, string Name, decimal PricePHP, string Status);
    private record InventoryRow(int ProductId, string Code, string Name, decimal Stock, decimal ReorderLevel, string Status);
    private record ProductChoice(int Id, string Label);
}
