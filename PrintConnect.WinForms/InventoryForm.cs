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
using static PrintConnect.WinForms.Phase8Ui;

namespace PrintConnect.WinForms;

// Phase 10: Inventory in the approved "Stock watch" design (inventory-stock-workspace preview).
//   Stock watch banner: products that need attention at the selected branch (+ quick links).
//   Product inventory: search, branch, All / In stock / Low / Out / Alerts chips, sortable "On hand".
//   Details: branch stock with status, reorder meter, other-branch balances, recent activity.
// Actions reuse the existing workflows: "Update Stock" opens the existing StockAdjustDialog
// (PUT inventory/{id}?branchId=, reason required, stale-count check) and "Transfer from …" posts to the
// existing stock-transfers endpoint (idempotent, insufficient stock => 409). Both are Manager/Admin;
// Staff see availability only. Movement history (stock-movements) is Manager/Admin only on the API.
internal sealed class InventoryForm : Form
{
    internal sealed record BranchInfo(int Id, string Code, string Name, bool Active, bool Main);
    internal sealed record ProductInfo(int Id, string Code, string Name, decimal Reorder);
    internal enum StockState { In, Low, Out }

    internal static StockState StateOf(decimal qty, decimal reorder) => qty <= 0 ? StockState.Out : qty <= reorder ? StockState.Low : StockState.In;
    internal static string StateLabel(StockState s) => s switch { StockState.Out => "Out of stock", StockState.Low => "Low stock", _ => "In stock" };
    internal static Color ColorOf(StockState s) => s switch { StockState.Out => CrmTheme.Danger, StockState.Low => CrmTheme.Warning, _ => CrmTheme.Success };

    private BranchInfo[] branches = [];
    private ProductInfo[] products = [];
    private Dictionary<(int Branch, int Product), decimal> onHand = new();
    private int? branchId;
    private string filter = "all";                 // all | in | low | out | attention
    private bool? sortAscending;                   // null = by name
    private int? selectedId;
    private bool loading;
    private int movementsVersion;
    private Guid? pendingTransferKey;
    private string? pendingTransferSignature;

    // ---- controls (fields are read by the UI checks) ----
    private readonly Button updateButton = CrmTheme.Button("Update Stock", true);
    private readonly GradientPanel watch = new() { Dock = DockStyle.Top };
    private readonly Label watchCaption = new() { Text = "STOCK WATCH", AutoSize = true, BackColor = Color.Transparent };
    private readonly Label watchTitle = new() { AutoSize = false, BackColor = Color.Transparent, AutoEllipsis = true, UseMnemonic = false };
    private readonly LinkLabel watchAll = new() { Text = "View all alerts  →", AutoSize = true, BackColor = Color.Transparent };
    private readonly TableLayoutPanel alertGrid = new() { Dock = DockStyle.Fill, BackColor = Color.Transparent, Margin = Padding.Empty, Padding = Padding.Empty };
    private readonly List<AlertTile> alertTiles = new();
    private readonly TableLayoutPanel watchLayout = new() { Dock = DockStyle.Fill, BackColor = Color.Transparent, Margin = Padding.Empty };
    private readonly TableLayoutPanel main = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = CrmTheme.Background };
    private readonly RoundedCard directory = new() { Dock = DockStyle.Fill };
    private readonly RoundedCard detail = new() { Dock = DockStyle.Fill, AutoScroll = true };
    private readonly Label listBranch = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9), BackColor = Color.Transparent, Dock = DockStyle.Right };
    private readonly TextBox search = new() { PlaceholderText = "Search name or SKU" };
    private readonly ComboBox branchPicker = new() { Width = 220 };
    private readonly FlowLayoutPanel chips = new() { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, BackColor = CrmTheme.Panel };
    private readonly Dictionary<string, Button> chipButtons = new();
    private readonly DataGridView grid = new() { Dock = DockStyle.Fill };
    private readonly Label gridState = CrmTheme.EmptyState("");
    private readonly Label results = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9), Dock = DockStyle.Left, BackColor = Color.Transparent };
    private readonly Label status = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f), Dock = DockStyle.Bottom, Padding = new Padding(0, 6, 0, 0) };

    // detail panel
    private readonly Label emptyDetail = new() { Text = "No product selected.", ForeColor = CrmTheme.Muted, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, BackColor = Color.Transparent };
    private readonly Panel detailBody = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = CrmTheme.Panel };   // sized to content so the card scrolls when short
    private readonly Label productName = new() { AutoSize = false, Dock = DockStyle.Top, UseMnemonic = false, AutoEllipsis = true, BackColor = Color.Transparent };
    private readonly Label productCode = new() { AutoSize = false, Dock = DockStyle.Top, ForeColor = CrmTheme.Muted, BackColor = Color.Transparent };
    private readonly RoundedCard stockBox = new() { Dock = DockStyle.Top, BackColor = CrmTheme.Background, Radius = 8 };
    private readonly Label stockBranch = new() { AutoSize = true, Dock = DockStyle.Left, BackColor = Color.Transparent, Font = new Font("Segoe UI Semibold", 9.5f), ForeColor = CrmTheme.Text };
    private readonly Label stockBadge = new() { AutoSize = true, Dock = DockStyle.Right, Font = new Font("Segoe UI Semibold", 9), Padding = new Padding(6, 2, 6, 2) };
    private readonly Label stockQty = new() { AutoSize = false, Dock = DockStyle.Top, BackColor = Color.Transparent, ForeColor = CrmTheme.Text };
    private readonly StockMeter meter = new() { Dock = DockStyle.Top };
    private readonly Label reorderLabel = new() { AutoSize = false, Dock = DockStyle.Top, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9), BackColor = Color.Transparent };
    private readonly Label balances = new() { AutoSize = false, Dock = DockStyle.Top, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f), BackColor = Color.Transparent };
    private readonly Button transferButton = CrmTheme.Button("Transfer stock");
    private readonly Label activityTitle = new() { Text = "Recent activity", AutoSize = false, Dock = DockStyle.Top, Font = new Font("Segoe UI Semibold", 10.5f), ForeColor = CrmTheme.Text, BackColor = Color.Transparent };
    private readonly Label activity = new() { AutoSize = false, Dock = DockStyle.Top, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 9.5f), BackColor = Color.Transparent, UseMnemonic = false };

    private int S(int v) => CrmTheme.Px(this, v);
    private static string Prefix => $"tenant/{ApiClient.CompanyId}/";
    private bool Narrow => ClientSize.Width < S(980);

    public InventoryForm()
    {
        Text = "PC Store CRM | Inventory";
        BackColor = CrmTheme.Background;
        Font = new Font("Segoe UI", 10);
        Size = new Size(1180, 780);

        var outer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(24), S(16), S(24), S(10)), BackColor = CrmTheme.Background };

        // Header: title + subtitle on the left, primary "Update Stock" on the right (Manager/Admin only).
        var header = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(74), ColumnCount = 2, RowCount = 1, BackColor = CrmTheme.Background };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var titles = new Panel { Dock = DockStyle.Fill, BackColor = CrmTheme.Background };
        titles.Controls.Add(new Label { Text = "Inventory", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 22, FontStyle.Bold), Location = new Point(0, 0) });
        titles.Controls.Add(new Label { Text = "Stock levels and movement by branch.", AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 10), Location = new Point(S(3), S(46)) });
        updateButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;   // top-aligned: never pushed below the header row
        updateButton.Margin = new Padding(0, S(8), 0, 0);
        updateButton.Visible = updateButton.Enabled = IsManagerOrAdmin;
        header.Controls.Add(titles, 0, 0);
        header.Controls.Add(updateButton, 1, 0);

        BuildWatch();
        var watchSpacer = new Panel { Dock = DockStyle.Top, Height = S(12), BackColor = CrmTheme.Background };

        BuildDirectory();
        BuildDetail();
        main.ColumnCount = 2;
        main.RowCount = 1;
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70));
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        directory.Margin = new Padding(0, 0, S(6), 0);
        detail.Margin = new Padding(S(6), 0, 0, 0);
        main.Controls.Add(directory, 0, 0);
        main.Controls.Add(detail, 1, 0);

        outer.Controls.Add(main);
        outer.Controls.Add(status);
        outer.Controls.Add(watchSpacer);
        outer.Controls.Add(watch);
        outer.Controls.Add(header);
        Controls.Add(outer);

        updateButton.Click += async (_, _) => await UpdateStockAsync();
        transferButton.Click += async (_, _) => await TransferAsync();
        Resize += (_, _) => ApplyResponsiveLayout();
        Shown += async (_, _) => await LoadAsync();
        ApplyResponsiveLayout();
    }

    // ---------------- layout ----------------

    private void BuildWatch()
    {
        watch.Height = S(124);
        watch.Padding = new Padding(S(16), S(12), S(16), S(12));
        watchCaption.ForeColor = Color.FromArgb(226, 214, 250);
        watchCaption.Font = new Font("Segoe UI Semibold", 8.5f);
        watchTitle.ForeColor = Color.White;
        watchTitle.Font = new Font("Segoe UI Semibold", 15f);
        watchTitle.Height = S(34);
        watchAll.LinkColor = watchAll.ActiveLinkColor = watchAll.VisitedLinkColor = Color.White;
        watchAll.Font = new Font("Segoe UI Semibold", 9);
        watchAll.LinkBehavior = LinkBehavior.HoverUnderline;
        watchAll.LinkClicked += (_, _) => ShowAlerts(null);

        var intro = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Color.Transparent, Margin = Padding.Empty };
        intro.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        intro.RowStyles.Add(new RowStyle(SizeType.Absolute, S(38)));
        intro.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        watchTitle.Dock = DockStyle.Fill;
        intro.Controls.Add(watchCaption, 0, 0);
        intro.Controls.Add(watchTitle, 0, 1);
        intro.Controls.Add(watchAll, 0, 2);

        alertGrid.ColumnCount = 2;
        alertGrid.RowCount = 1;
        alertGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        alertGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        alertGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < 2; i++)
        {
            var tile = new AlertTile { Dock = DockStyle.Fill, Margin = new Padding(i == 0 ? 0 : S(4), 0, i == 0 ? S(4) : 0, 0), Visible = false };
            tile.Click += (_, _) => { if (tile.ProductId is int id) ShowAlerts(id); };
            alertTiles.Add(tile);
            alertGrid.Controls.Add(tile, i, 0);
        }

        watchLayout.ColumnCount = 2;
        watchLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        watchLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
        watchLayout.Controls.Add(intro, 0, 0);
        watchLayout.Controls.Add(alertGrid, 1, 0);
        watch.Controls.Add(watchLayout);
    }

    private void BuildDirectory()
    {
        directory.Padding = new Padding(S(14), S(10), S(12), S(6));
        var heading = new Panel { Dock = DockStyle.Top, Height = S(30), BackColor = CrmTheme.Panel };
        heading.Controls.Add(listBranch);
        heading.Controls.Add(new Label { Text = "Product inventory", AutoSize = true, Dock = DockStyle.Left, Font = new Font("Segoe UI Semibold", 12), ForeColor = CrmTheme.Text, BackColor = Color.Transparent });

        var toolbar = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(52), ColumnCount = 2, BackColor = CrmTheme.Panel, Padding = new Padding(0, S(4), 0, S(6)) };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(230)));
        toolbar.Controls.Add(new SearchField(search) { Dock = DockStyle.Fill, Margin = new Padding(0, 0, S(8), 0) }, 0, 0);
        CrmTheme.StyleDropDown(branchPicker, "Branch");
        branchPicker.ItemHeight = S(32);
        branchPicker.Dock = DockStyle.Fill;
        branchPicker.Margin = Padding.Empty;
        toolbar.Controls.Add(branchPicker, 1, 0);
        search.TextChanged += (_, _) => Render(keepSelection: true);
        branchPicker.SelectedIndexChanged += async (_, _) =>
        {
            if (branchPicker.SelectedItem is BranchChoice b && b.Branch.Id != branchId) { branchId = b.Branch.Id; Render(keepSelection: true); await LoadMovementsAsync(); }
        };

        chips.Padding = new Padding(0, 0, 0, S(8));
        foreach (var (key, label) in new[] { ("all", "All"), ("in", "In stock"), ("low", "Low"), ("out", "Out"), ("attention", "Alerts") })
        {
            var chip = new Button { Text = label, AutoSize = true, Height = S(30), MinimumSize = new Size(S(64), S(30)), Margin = new Padding(0, 0, S(6), 0) };
            CrmTheme.StyleButton(chip, CrmTheme.ButtonKind.Secondary);
            chip.Font = new Font("Segoe UI", 9);
            chip.Click += (_, _) => { filter = key; Render(keepSelection: true); };
            chipButtons[key] = chip;
            chips.Controls.Add(chip);
        }

        CrmTheme.ModernGrid(grid);
        grid.RowTemplate.Height = S(48);
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Product", HeaderText = "Product", FillWeight = 62, MinimumWidth = S(180), SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "OnHand", HeaderText = "On hand  ↕", FillWeight = 16, MinimumWidth = S(96), SortMode = DataGridViewColumnSortMode.Programmatic });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Status", HeaderText = "Status", FillWeight = 22, MinimumWidth = S(118), SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns["OnHand"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        grid.Columns["OnHand"]!.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
        grid.Columns["OnHand"]!.DefaultCellStyle.Font = new Font("Segoe UI Semibold", 10);
        grid.Columns["OnHand"]!.HeaderCell.ToolTipText = "Sort by stock";
        grid.CellPainting += PaintCell;
        grid.ColumnHeaderMouseClick += (_, e) =>
        {
            if (grid.Columns[e.ColumnIndex].Name != "OnHand") return;
            sortAscending = sortAscending != true;
            Render(keepSelection: true);
        };
        grid.SelectionChanged += async (_, _) =>
        {
            if (loading) return;
            var id = grid.CurrentRow?.Tag is ProductInfo p ? p.Id : (int?)null;
            if (id == selectedId) return;
            selectedId = id;
            RenderDetail();
            await LoadMovementsAsync();
        };
        var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = CrmTheme.Panel };
        var bar = DarkScrollBar.AttachTo(grid);
        bar.Width = S(12);
        gridHost.Controls.Add(grid);
        gridHost.Controls.Add(gridState);
        gridHost.Controls.Add(bar);
        var footer = new Panel { Dock = DockStyle.Bottom, Height = S(28), BackColor = CrmTheme.Panel, Padding = new Padding(S(2), S(6), 0, 0) };
        footer.Controls.Add(results);

        directory.Controls.Add(gridHost);
        directory.Controls.Add(footer);
        directory.Controls.Add(chips);
        directory.Controls.Add(toolbar);
        directory.Controls.Add(heading);
    }

    private void BuildDetail()
    {
        detail.Padding = new Padding(S(14), S(12), S(14), S(12));
        productName.Font = new Font("Segoe UI Semibold", 13);
        productName.Height = S(28);
        productName.ForeColor = CrmTheme.Text;
        productCode.Height = S(22);

        stockBox.Padding = new Padding(S(10), S(8), S(10), S(8));
        var stockLine = new Panel { Dock = DockStyle.Top, Height = S(24), BackColor = Color.Transparent };
        stockLine.Controls.Add(stockBranch);
        stockLine.Controls.Add(stockBadge);
        stockQty.Height = S(40);
        stockQty.Font = new Font("Segoe UI", 20, FontStyle.Bold);
        reorderLabel.Height = S(22);
        var meterGap = new Panel { Dock = DockStyle.Top, Height = S(6), BackColor = Color.Transparent };
        stockBox.Controls.Add(reorderLabel);
        stockBox.Controls.Add(meterGap);
        stockBox.Controls.Add(meter);
        stockBox.Controls.Add(stockQty);
        stockBox.Controls.Add(stockLine);
        stockBox.Height = S(134);

        // "Transfer from …": pale purple action, as in the preview.
        transferButton.Dock = DockStyle.Top;
        transferButton.AutoSize = false;
        transferButton.Height = S(36);
        transferButton.TextAlign = ContentAlignment.MiddleLeft;
        transferButton.EnabledChanged += (_, _) => TintTransfer();
        TintTransfer();

        balances.Height = S(26);
        activityTitle.Height = S(30);
        activityTitle.Padding = new Padding(0, S(8), 0, 0);
        activity.Height = S(160);

        Panel Gap(int h) => new() { Dock = DockStyle.Top, Height = S(h), BackColor = Color.Transparent };
        var divider = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = CrmTheme.Border };
        // Dock = Top: add bottom-most first.
        foreach (var c in new Control[] { activity, activityTitle, divider, Gap(10), transferButton, Gap(6), balances, Gap(10), stockBox, Gap(8), productCode, productName })
            detailBody.Controls.Add(c);
        detail.Controls.Add(detailBody);
        detail.Controls.Add(emptyDetail);
        emptyDetail.Visible = false;
    }

    private void TintTransfer()
    {
        if (!transferButton.Enabled) return;
        transferButton.BackColor = CrmTheme.Tint;
        transferButton.ForeColor = CrmTheme.Accent;
        transferButton.FlatAppearance.BorderSize = 0;
        transferButton.FlatAppearance.MouseOverBackColor = CrmTheme.Blend(CrmTheme.Tint, CrmTheme.Accent, 0.08f);
    }

    // Wide: list and details side by side, two alert tiles beside the intro.
    // Narrow (< 980 px): details below the list, alert tiles below the intro.
    private void ApplyResponsiveLayout()
    {
        bool narrow = Narrow;
        main.SuspendLayout();
        main.ColumnStyles.Clear();
        main.RowStyles.Clear();
        if (narrow)
        {
            main.ColumnCount = 1; main.RowCount = 2;
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            main.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
            main.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
            main.SetCellPosition(directory, new TableLayoutPanelCellPosition(0, 0));
            main.SetCellPosition(detail, new TableLayoutPanelCellPosition(0, 1));
            directory.Margin = new Padding(0, 0, 0, S(6));
            detail.Margin = new Padding(0, S(6), 0, 0);
        }
        else
        {
            main.ColumnCount = 2; main.RowCount = 1;
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70));
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
            main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            main.SetCellPosition(directory, new TableLayoutPanelCellPosition(0, 0));
            main.SetCellPosition(detail, new TableLayoutPanelCellPosition(1, 0));
            directory.Margin = new Padding(0, 0, S(6), 0);
            detail.Margin = new Padding(S(6), 0, 0, 0);
        }
        main.ResumeLayout(true);

        watchLayout.SuspendLayout();
        watchLayout.ColumnStyles.Clear();
        watchLayout.RowStyles.Clear();
        var intro = watchLayout.Controls[0];
        if (narrow)
        {
            watchLayout.ColumnCount = 1; watchLayout.RowCount = 2;
            watchLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            watchLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, S(92)));
            watchLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            watchLayout.SetCellPosition(intro, new TableLayoutPanelCellPosition(0, 0));
            watchLayout.SetCellPosition(alertGrid, new TableLayoutPanelCellPosition(0, 1));
            watch.Height = S(190);
        }
        else
        {
            watchLayout.ColumnCount = 2; watchLayout.RowCount = 1;
            watchLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
            watchLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
            watchLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            watchLayout.SetCellPosition(intro, new TableLayoutPanelCellPosition(0, 0));
            watchLayout.SetCellPosition(alertGrid, new TableLayoutPanelCellPosition(1, 0));
            watch.Height = S(124);
        }
        watchLayout.ResumeLayout(true);
    }

    // ---------------- data ----------------

    private async Task LoadAsync()
    {
        status.ForeColor = CrmTheme.Muted;
        status.Text = "Loading inventory…";
        SetGridState("Loading inventory…");
        try
        {
            var branchRows = await GetArrayAsync(Prefix + "branches");
            var productRows = await GetArrayAsync(Prefix + "products");
            var inventoryRows = await GetArrayAsync(Prefix + "inventory");
            var reorder = inventoryRows.GroupBy(r => Int(r, "productId")).ToDictionary(g => g.Key, g => Dec(g.First(), "reorderLevel"));
            var branchList = branchRows.Select(b => new BranchInfo(Int(b, "branchId"), Str(b, "branchCode"), Str(b, "branchName"), Bool(b, "isActive"), Bool(b, "isMain"))).ToArray();
            var stock = new Dictionary<(int, int), decimal>();
            foreach (var b in branchList.Where(b => b.Active))
                foreach (var row in await GetArrayAsync(Prefix + $"branches/{b.Id}/inventory"))
                    stock[(b.Id, Int(row, "productId"))] = Dec(row, "quantityOnHand");
            var productList = productRows.Where(p => Bool(p, "isActive"))
                .Select(p => new ProductInfo(Int(p, "productId"), Str(p, "productCode"), Str(p, "productName"), reorder.GetValueOrDefault(Int(p, "productId"))))
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            SetData(branchList, productList, stock);
            status.Text = $"Live inventory  •  updated {DateTime.Now:h:mm tt}" + (IsManagerOrAdmin ? "" : "  •  Stock changes are made by a Manager or Admin");
            await LoadMovementsAsync();
        }
        catch (Exception ex)
        {
            status.ForeColor = CrmTheme.Danger;
            status.Text = "⚠  " + ApiClient.Describe(ex);
            if (products.Length == 0) SetGridState("Inventory could not be loaded.\n" + ApiClient.Describe(ex), true);
        }
    }

    // Applies loaded data (also used by the offline UI checks). Keeps the branch and selection when possible.
    internal void SetData(BranchInfo[] branchList, ProductInfo[] productList, Dictionary<(int Branch, int Product), decimal> stock)
    {
        branches = branchList;
        products = productList;
        onHand = stock;
        var active = branches.Where(b => b.Active).ToArray();
        if (branchId is null || active.All(b => b.Id != branchId)) branchId = (active.FirstOrDefault(b => b.Main) ?? active.FirstOrDefault())?.Id;
        loading = true;
        branchPicker.Items.Clear();
        branchPicker.Items.AddRange(active.Select(b => (object)new BranchChoice(b)).ToArray());
        branchPicker.SelectedItem = branchPicker.Items.Cast<BranchChoice>().FirstOrDefault(c => c.Branch.Id == branchId);
        loading = false;
        Render(keepSelection: true);
    }

    private decimal Qty(int product, int? branch = null) => onHand.GetValueOrDefault((branch ?? branchId ?? 0, product));
    private StockState StateFor(ProductInfo p) => StateOf(Qty(p.Id), p.Reorder);
    private BranchInfo? CurrentBranch => branches.FirstOrDefault(b => b.Id == branchId);

    private IEnumerable<ProductInfo> Matching()
    {
        var term = search.Text.Trim();
        var rows = products.Where(p =>
            (term.Length == 0 || p.Name.Contains(term, StringComparison.OrdinalIgnoreCase) || p.Code.Contains(term, StringComparison.OrdinalIgnoreCase)) &&
            filter switch
            {
                "in" => StateFor(p) == StockState.In,
                "low" => StateFor(p) == StockState.Low,
                "out" => StateFor(p) == StockState.Out,
                "attention" => StateFor(p) != StockState.In,
                _ => true
            });
        return sortAscending switch
        {
            true => rows.OrderBy(p => Qty(p.Id)).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            false => rows.OrderByDescending(p => Qty(p.Id)).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase),
            _ => rows
        };
    }

    // Products needing attention at this branch, most urgent first (lowest on hand relative to reorder level).
    internal ProductInfo[] Alerts() => products.Where(p => StateFor(p) != StockState.In)
        .OrderBy(p => p.Reorder <= 0 ? 0 : Qty(p.Id) / p.Reorder).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    // Selects a product by ID (alert tiles, UI checks); the grid follows on the next render.
    internal void SelectProduct(int productId)
    {
        selectedId = productId;
        Render(keepSelection: true);
    }

    private void ShowAlerts(int? productId)
    {
        filter = "attention";
        search.Text = "";
        if (productId is int id) selectedId = id;
        Render(keepSelection: true);
        grid.Focus();
    }

    private void Render(bool keepSelection)
    {
        if (loading) return;
        loading = true;
        try
        {
            var branch = CurrentBranch;
            listBranch.Text = branch is null ? "" : $"{branch.Name} ({branch.Code})";

            // Stock watch
            var alerts = Alerts();
            watchTitle.Text = alerts.Length == 0 ? "Stock levels look healthy" : alerts.Length == 1 ? "1 product needs attention" : $"{alerts.Length} products need attention";
            watchAll.Visible = alerts.Length > 0;
            for (int i = 0; i < alertTiles.Count; i++)
            {
                var tile = alertTiles[i];
                if (i >= alerts.Length) { tile.Visible = false; tile.ProductId = null; continue; }
                var p = alerts[i];
                var state = StateFor(p);
                var elsewhere = branches.Where(b => b.Active && b.Id != branchId).Select(b => (b, q: Qty(p.Id, b.Id))).Where(x => x.q > 0)
                    .OrderByDescending(x => x.q).FirstOrDefault();
                tile.ProductId = p.Id;
                tile.Title = p.Name;
                tile.Detail = elsewhere.b is null ? StateLabel(state) : $"{StateLabel(state)} · {Fmt(elsewhere.q)} at {elsewhere.b.Name}";
                tile.Out = state == StockState.Out;
                tile.Visible = true;
            }

            // Filter chips with live counts.
            var counts = new Dictionary<string, int>
            {
                ["all"] = products.Length, ["in"] = products.Count(p => StateFor(p) == StockState.In),
                ["low"] = products.Count(p => StateFor(p) == StockState.Low), ["out"] = products.Count(p => StateFor(p) == StockState.Out)
            };
            counts["attention"] = counts["low"] + counts["out"];
            foreach (var (key, chip) in chipButtons)
            {
                var name = key switch { "all" => "All", "in" => "In stock", "low" => "Low", "out" => "Out", _ => "Alerts" };
                chip.Text = $"{name}  {counts[key]}";
                chip.Visible = key != "attention" || filter == "attention";
                bool on = key == filter;
                chip.BackColor = on ? CrmTheme.Tint : CrmTheme.Panel;
                chip.ForeColor = on ? CrmTheme.Accent : CrmTheme.Muted;
                chip.FlatAppearance.BorderSize = on ? 0 : 1;
                chip.AccessibleDescription = on ? "Selected filter" : null;
            }

            // Product rows
            var rows = Matching().ToList();
            if (keepSelection && selectedId is int keep && rows.All(r => r.Id != keep)) selectedId = rows.FirstOrDefault()?.Id;
            if (!keepSelection || selectedId is null) selectedId = rows.FirstOrDefault()?.Id;
            grid.Rows.Clear();
            foreach (var p in rows)
            {
                var state = StateFor(p);
                int index = grid.Rows.Add(p.Name, Fmt(Qty(p.Id)), StateLabel(state));
                grid.Rows[index].Tag = p;
                grid.Rows[index].Cells["Product"].ToolTipText = $"{p.Name}\n{p.Code}";
            }
            grid.Columns["OnHand"]!.HeaderText = sortAscending switch { true => "On hand  ↑", false => "On hand  ↓", _ => "On hand  ↕" };
            foreach (DataGridViewRow row in grid.Rows)
                if (row.Tag is ProductInfo p && p.Id == selectedId) { grid.CurrentCell = row.Cells["Product"]; break; }
            if (rows.Count == 0) grid.ClearSelection();
            results.Text = rows.Count == 1 ? "1 product" : $"{rows.Count} products";
            SetGridState(products.Length == 0 ? "No active products yet." : rows.Count == 0 ? "No products match these filters." : null);
        }
        finally { loading = false; }
        RenderDetail();
    }

    private void RenderDetail()
    {
        var p = products.FirstOrDefault(x => x.Id == selectedId);
        var branch = CurrentBranch;
        updateButton.Enabled = IsManagerOrAdmin && p is not null;
        emptyDetail.Visible = p is null;
        detailBody.Visible = p is not null;
        if (p is null || branch is null) return;
        var qty = Qty(p.Id);
        var state = StateFor(p);
        productName.Text = p.Name;
        productCode.Text = p.Code;
        stockBranch.Text = branch.Name;
        stockBadge.Text = StateLabel(state);
        stockBadge.ForeColor = ColorOf(state);
        stockBadge.BackColor = CrmTheme.StatusBack(ColorOf(state));
        stockQty.Text = $"{Fmt(qty)}  on hand";
        meter.Fill = state == StockState.In ? CrmTheme.Accent : ColorOf(state);
        meter.Fraction = p.Reorder <= 0 ? (qty > 0 ? 1f : 0f) : (float)Math.Min(1m, qty / p.Reorder);
        reorderLabel.Text = $"Reorder level  {Fmt(p.Reorder)}";

        var others = branches.Where(b => b.Active && b.Id != branch.Id).ToArray();
        balances.Text = others.Length == 0 ? "No other active branches." : string.Join("   •   ", others.Select(b => $"{b.Name}: {Fmt(Qty(p.Id, b.Id))} on hand"));
        balances.Height = S(others.Length > 2 ? 44 : 26);
        var source = others.Select(b => (b, q: Qty(p.Id, b.Id))).Where(x => x.q > 0).OrderByDescending(x => x.q).FirstOrDefault();
        bool canTransfer = IsManagerOrAdmin && source.b is not null;
        transferButton.Visible = canTransfer;
        transferButton.Enabled = canTransfer;
        transferButton.Text = source.b is null ? "Transfer stock" : $"⇄  Transfer from {source.b.Name}";
        TintTransfer();
    }

    private async Task LoadMovementsAsync()
    {
        int version = ++movementsVersion;
        var p = products.FirstOrDefault(x => x.Id == selectedId);
        if (p is null || branchId is null) { activity.Text = ""; return; }
        if (!IsManagerOrAdmin) { activity.Text = "Movement history is available to Managers and Admins."; activity.ForeColor = CrmTheme.Muted; return; }
        activity.ForeColor = CrmTheme.Muted;
        activity.Text = "Loading…";
        try
        {
            var rows = await GetArrayAsync(Prefix + $"stock-movements?productId={p.Id}&branchId={branchId}&take=12");
            if (version != movementsVersion) return;
            var lines = rows.Where(m => Str(m, "bucket") is "" or "Available").Take(5).Select(m =>
            {
                var change = Dec(m, "quantityChange");
                var what = Str(m, "reason").Length > 0 ? Str(m, "reason") : Humanize(Str(m, "movementType"));
                return $"{(change > 0 ? "+" : "−")}{Fmt(Math.Abs(change))}   {what}\n      {Fmt(Dec(m, "quantityBefore"))} → {Fmt(Dec(m, "quantityAfter"))} on hand  ·  {LocalDate(Str(m, "occurredAt"))}";
            }).ToList();
            activity.ForeColor = lines.Count == 0 ? CrmTheme.Muted : CrmTheme.Text;
            activity.Text = lines.Count == 0 ? "No recent movements at this branch." : string.Join("\n", lines);
        }
        catch (Exception ex)
        {
            if (version != movementsVersion) return;
            activity.ForeColor = CrmTheme.Danger;
            activity.Text = "Activity unavailable: " + ApiClient.Describe(ex);
        }
    }

    // ---------------- actions (existing workflows) ----------------

    private async Task UpdateStockAsync()
    {
        if (!IsManagerOrAdmin || selectedId is not int productId || branchId is not int branch) return;
        using var dialog = new StockAdjustDialog(Prefix, productId, branch);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await LoadAsync();
        if (dialog.ResultMessage is { } confirmation) { status.ForeColor = CrmTheme.Success; status.Text = "✓  " + confirmation; }
    }

    private async Task TransferAsync()
    {
        if (!IsManagerOrAdmin || products.FirstOrDefault(x => x.Id == selectedId) is not ProductInfo p || CurrentBranch is not BranchInfo target) return;
        var sources = branches.Where(b => b.Active && b.Id != target.Id && Qty(p.Id, b.Id) > 0).OrderByDescending(b => Qty(p.Id, b.Id)).ToArray();
        if (sources.Length == 0) return;
        var from = new ComboBox();
        CrmTheme.StyleDropDown(from);
        from.Items.AddRange(sources.Select(b => (object)new Choice(b.Id, $"{b.Name}  •  {Fmt(Qty(p.Id, b.Id))} available")).ToArray());
        from.SelectedIndex = 0;
        var quantity = new NumericUpDown { Minimum = 1, Maximum = Math.Max(1, Qty(p.Id, sources[0].Id)), Value = 1 };
        from.SelectedIndexChanged += (_, _) =>
        {
            if (from.SelectedItem is Choice c) { quantity.Maximum = Math.Max(1, Qty(p.Id, c.Id)); quantity.Value = Math.Min(quantity.Value, quantity.Maximum); }
        };
        var suggested = Math.Max(1, p.Reorder + 1 - Qty(p.Id));
        quantity.Value = Math.Min(quantity.Maximum, suggested);
        var note = new TextBox { MaxLength = 200, PlaceholderText = "e.g. Branch replenishment" };
        var preview = new Label { AutoSize = true, ForeColor = CrmTheme.Accent };
        void Preview()
        {
            if (from.SelectedItem is not Choice c) return;
            var src = branches.First(b => b.Id == c.Id);
            preview.Text = $"{src.Name}: {Fmt(Qty(p.Id, c.Id))} → {Fmt(Qty(p.Id, c.Id) - quantity.Value)}\n{target.Name}: {Fmt(Qty(p.Id))} → {Fmt(Qty(p.Id) + quantity.Value)}";
        }
        from.SelectedIndexChanged += (_, _) => Preview();
        quantity.ValueChanged += (_, _) => Preview();
        Preview();
        if (!ShowEditor(this, $"Transfer {p.Name} to {target.Name}", () => quantity.Value > quantity.Maximum ? "The source branch cannot supply that many units." : null,
                ("From branch", from), ("Units to transfer", quantity), ("After the transfer", preview), ("Note (optional)", note))) return;
        var sourceId = ((Choice)from.SelectedItem!).Id;
        var qty = (int)quantity.Value;
        var signature = $"{sourceId}|{target.Id}|{p.Id}|{qty}";
        if (pendingTransferKey is null || pendingTransferSignature != signature) { pendingTransferKey = Guid.NewGuid(); pendingTransferSignature = signature; }
        transferButton.Enabled = false;
        try
        {
            var result = await SendAsync(HttpMethod.Post, Prefix + "stock-transfers", new
            {
                fromBranchId = sourceId, toBranchId = target.Id, notes = note.Text.Trim(), clientRequestId = pendingTransferKey,
                items = new[] { new { productId = p.Id, quantity = qty } }
            });
            pendingTransferKey = null; pendingTransferSignature = null;   // definitive answer from the server
            if (!result.Ok)
            {
                status.ForeColor = CrmTheme.Danger;
                status.Text = "⚠  " + result.Message;
                MessageBox.Show(this, result.Message, result.Status == 409 ? "Insufficient stock" : "Transfer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                await LoadAsync();
                return;
            }
            await LoadAsync();
            status.ForeColor = CrmTheme.Success;
            status.Text = $"✓  {qty} unit{(qty == 1 ? "" : "s")} of {p.Name} transferred to {target.Name}.";
        }
        catch (Exception ex)
        {
            status.ForeColor = CrmTheme.Danger;
            status.Text = "⚠  " + ApiClient.Describe(ex) + " The transfer can be retried safely.";
        }
        finally { if (!IsDisposed) RenderDetail(); }
    }

    // ---------------- painting / helpers ----------------

    // Product column: name (semibold) over SKU (muted). Status column: coloured chip.
    private void PaintCell(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || e.Graphics is null) return;
        var name = grid.Columns[e.ColumnIndex].Name;
        if (name == "Status") { CrmTheme.PaintStatusPill(e, CrmTheme.StatusColor(e.FormattedValue?.ToString())); return; }
        if (name != "Product" || grid.Rows[e.RowIndex].Tag is not ProductInfo p) return;
        bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
        e.PaintBackground(e.CellBounds, selected);
        if (selected)
            using (var bar = new SolidBrush(CrmTheme.Accent)) e.Graphics.FillRectangle(bar, e.CellBounds.X, e.CellBounds.Y, S(3), e.CellBounds.Height);
        int pad = S(10);
        var top = new Rectangle(e.CellBounds.X + pad, e.CellBounds.Y + S(5), e.CellBounds.Width - pad * 2, e.CellBounds.Height / 2 - S(3));
        var bottom = new Rectangle(top.X, e.CellBounds.Y + e.CellBounds.Height / 2, top.Width, e.CellBounds.Height / 2 - S(4));
        using var nameFont = new Font("Segoe UI Semibold", 10);
        using var codeFont = new Font("Segoe UI", 8.75f);
        var flags = TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        TextRenderer.DrawText(e.Graphics, p.Name, nameFont, top, CrmTheme.Text, flags | TextFormatFlags.Bottom);
        TextRenderer.DrawText(e.Graphics, p.Code, codeFont, bottom, CrmTheme.Muted, flags | TextFormatFlags.Top);
        e.Handled = true;
    }

    private void SetGridState(string? text, bool error = false)
    {
        gridState.Text = text ?? "";
        gridState.ForeColor = error ? CrmTheme.Danger : CrmTheme.Muted;
        gridState.Visible = !string.IsNullOrEmpty(text);
        if (gridState.Visible) gridState.BringToFront();
    }

    internal static string Fmt(decimal q) => q.ToString("#,##0.##", CultureInfo.InvariantCulture);
    private static string LocalDate(string iso) =>
        DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var d) ? DateTime.SpecifyKind(d, DateTimeKind.Utc).ToLocalTime().ToString("MMM d, h:mm tt") : "";
    private static string Humanize(string type) => string.Concat(type.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));

    private sealed record BranchChoice(BranchInfo Branch)
    {
        public override string ToString() => $"{Branch.Name} ({Branch.Code})";
    }

    // Translucent tile on the Stock watch banner (one product that needs attention).
    internal sealed class AlertTile : Control
    {
        private bool hover;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public int? ProductId { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Title { get => title; set { title = value; AccessibleName = value; Invalidate(); } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Detail { get => detailText; set { detailText = value; AccessibleDescription = value; Invalidate(); } }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Out { get => isOut; set { isOut = value; Invalidate(); } }
        private string title = "", detailText = "";
        private bool isOut;

        public AlertTile()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
            TabStop = true;
            AccessibleRole = AccessibleRole.PushButton;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode is Keys.Enter or Keys.Space) OnClick(EventArgs.Empty); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float k = DeviceDpi / 96f;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = CrmTheme.RoundedPath(rect, 7 * k))
            using (var fill = new SolidBrush(Color.FromArgb(hover ? 52 : 30, Color.White)))
            using (var border = new Pen(Color.FromArgb(Focused ? 200 : 80, Color.White), Focused ? 2 : 1))
            { g.FillPath(fill, path); g.DrawPath(border, path); }
            var icon = new RectangleF(10 * k, 10 * k, 20 * k, 20 * k);
            using (var iconPath = CrmTheme.RoundedPath(icon, 5 * k))
            using (var iconFill = new SolidBrush(isOut ? Color.FromArgb(255, 220, 227) : Color.FromArgb(255, 235, 199)))
                g.FillPath(iconFill, iconPath);
            using (var glyph = new Font("Segoe MDL2 Assets", 11 * k, GraphicsUnit.Pixel))
                TextRenderer.DrawText(g, isOut ? "" : "", glyph, Rectangle.Round(icon), isOut ? CrmTheme.Danger : CrmTheme.Warning,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            int x = (int)(38 * k);
            using var titleFont = new Font("Segoe UI Semibold", 10);
            using var detailFont = new Font("Segoe UI", 9);
            var flags = TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            TextRenderer.DrawText(g, title, titleFont, new Rectangle(x, (int)(8 * k), Width - x - (int)(8 * k), (int)(22 * k)), Color.White, flags);
            TextRenderer.DrawText(g, detailText, detailFont, new Rectangle(x, (int)(30 * k), Width - x - (int)(8 * k), (int)(20 * k)), Color.FromArgb(237, 232, 252), flags);
        }
    }
}
