using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using static PrintConnect.WinForms.Phase8Ui;

namespace PrintConnect.WinForms;

// Phase 8C: Branch Management. Admin: add / edit / activate / deactivate.
// Manager/Admin: Set Stock at the selected branch. Everyone: view branches and branch stock.
// All rules are enforced by the API; buttons are only hints.
public sealed class BranchesForm : Form
{
    private readonly DataGridView branchGrid;
    private readonly Label branchState;
    private readonly DataGridView stockGrid;
    private readonly Label stockState;
    private readonly Label stockTitle;
    private readonly Label message = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Dock = DockStyle.Bottom, Padding = new Padding(0, 6, 0, 0) };
    private readonly Button addButton = CrmTheme.Button("+  Add Branch", true);
    private readonly Button editButton = CrmTheme.Button("Edit Branch");
    private readonly Button activateButton = CrmTheme.Button("Activate");
    private readonly Button deactivateButton = CrmTheme.Button("Deactivate");
    private readonly Button setStockButton = CrmTheme.Button("Set Stock at Branch");
    private readonly Button refreshButton = CrmTheme.Button("↻  Refresh");
    private JsonElement[] branches = Array.Empty<JsonElement>();
    private string Prefix => $"tenant/{ApiClient.CompanyId}/";
    private int S(int v) => CrmTheme.Px(this, v);

    public BranchesForm()
    {
        Text = "PC Store CRM | Branches";
        BackColor = CrmTheme.Background;
        Font = new Font("Segoe UI", 10);
        Size = new Size(1170, 750);

        var outer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(24), S(16), S(24), S(16)), BackColor = CrmTheme.Background };
        var header = PageHeader(this, "Branches", "Manage store locations and see the stock held at each branch.");

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(54), BackColor = CrmTheme.Background, WrapContents = false };
        foreach (var b in new[] { addButton, editButton, activateButton, deactivateButton, setStockButton, refreshButton }) toolbar.Controls.Add(b);

        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = CrmTheme.Background };
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 54));
        var top = GridCard(this, "Branch locations");
        var bottom = GridCard(this, "Stock at selected branch");
        (branchGrid, branchState) = (top.Grid, top.State);
        (stockGrid, stockState) = (bottom.Grid, bottom.State);
        stockTitle = (Label)bottom.Card.Controls.Cast<Control>().OfType<Panel>().First(p => p.Dock == DockStyle.Top).Controls["title"]!;
        top.Card.Margin = new Padding(0, 0, 0, S(8));
        bottom.Card.Margin = new Padding(0, S(8), 0, 0);
        split.Controls.Add(top.Card, 0, 0);
        split.Controls.Add(bottom.Card, 0, 1);

        StatusPills(branchGrid, "Status", s => s == "Active" ? CrmTheme.Success : CrmTheme.Danger);
        StatusPills(stockGrid, "Status", s => CrmTheme.StatusColor(s));
        branchGrid.SelectionChanged += async (_, _) => await LoadStockAsync();

        outer.Controls.Add(split);
        outer.Controls.Add(message);
        outer.Controls.Add(toolbar);
        outer.Controls.Add(header);
        Controls.Add(outer);

        // Role hints (the API enforces the real rules).
        foreach (var b in new[] { addButton, editButton, activateButton, deactivateButton }) b.Enabled = IsAdmin;
        setStockButton.Enabled = IsManagerOrAdmin;

        addButton.Click += async (_, _) => await EditBranchAsync(null);
        editButton.Click += async (_, _) => { if (Selected() is JsonElement b) await EditBranchAsync(b); else Info("Select a branch first."); };
        activateButton.Click += async (_, _) => await SetActiveAsync(true);
        deactivateButton.Click += async (_, _) => await SetActiveAsync(false);
        setStockButton.Click += async (_, _) => await SetStockAsync();
        refreshButton.Click += async (_, _) => await LoadAsync();
        Shown += async (_, _) => await LoadAsync();
    }

    private JsonElement? Selected()
    {
        if (branchGrid.CurrentRow?.Cells["ID"].Value is not object v || !int.TryParse(v.ToString(), out var id)) return null;
        var match = branches.FirstOrDefault(b => Int(b, "branchId") == id);
        return match.ValueKind == JsonValueKind.Undefined ? null : match;
    }

    private void Info(string text, bool error = false)
    {
        message.Text = text;
        message.ForeColor = error ? CrmTheme.Danger : CrmTheme.Muted;
    }

    private async Task LoadAsync()
    {
        var keep = Selected() is JsonElement s ? Int(s, "branchId") : (int?)null;
        try
        {
            SetState(branchState, "Loading branches…");
            branches = await GetArrayAsync(Prefix + "branches");
            var table = new DataTable();
            foreach (var c in new[] { "ID", "Code", "Name", "Address", "Status", "Units in stock", "Products in stock", "Last updated by" }) table.Columns.Add(c);
            foreach (var b in branches)
                table.Rows.Add(Int(b, "branchId"), Str(b, "branchCode") + (Bool(b, "isMain") ? "  (default)" : ""), Str(b, "branchName"),
                    Str(b, "address"), Bool(b, "isActive") ? "Active" : "Inactive", Dec(b, "availableUnits").ToString("N0"),
                    Int(b, "productsInStock").ToString("N0"), Str(b, "updatedByName"));
            branchGrid.DataSource = table;
            if (branchGrid.Columns.Contains("ID")) branchGrid.Columns["ID"]!.FillWeight = 30;
            SetState(branchState, branches.Length == 0 ? "No branches yet." : null);
            if (keep is int k)
                foreach (DataGridViewRow r in branchGrid.Rows)
                    if (r.Cells["ID"].Value?.ToString() == k.ToString()) { branchGrid.CurrentCell = r.Cells["Code"]; break; }
            Info($"Loaded {branches.Length} branch(es). Your role: {ApiClient.TenantRole}.");
            await LoadStockAsync();
        }
        catch (Exception ex)
        {
            SetState(branchState, "Branches could not be loaded.\n" + ex.Message, true);
        }
    }

    private async Task LoadStockAsync()
    {
        if (Selected() is not JsonElement b) { stockGrid.DataSource = null; SetState(stockState, "Select a branch to see its stock."); return; }
        var id = Int(b, "branchId");
        stockTitle.Text = $"Stock at {Str(b, "branchCode")} — {Str(b, "branchName")}";
        try
        {
            var rows = await GetArrayAsync(Prefix + $"branches/{id}/inventory");
            var table = new DataTable();
            foreach (var c in new[] { "Product ID", "Code", "Product", "Quantity", "Reorder level", "Status" }) table.Columns.Add(c);
            foreach (var r in rows)
            {
                var q = Dec(r, "quantityOnHand"); var rl = Dec(r, "reorderLevel");
                table.Rows.Add(Int(r, "productId"), Str(r, "productCode"), Str(r, "productName"), q.ToString("0.##"), rl.ToString("0.##"),
                    q <= 0 ? "OUT OF STOCK" : q <= rl ? "LOW STOCK" : "IN STOCK");
            }
            stockGrid.DataSource = table;
            SetState(stockState, rows.Length == 0 ? "This branch holds no stock yet.\nUse Stock Transfers or Set Stock at Branch." : null);
        }
        catch (Exception ex) { SetState(stockState, "Stock could not be loaded.\n" + ex.Message, true); }
    }

    private async Task EditBranchAsync(JsonElement? existing)
    {
        var code = new TextBox { Text = existing is JsonElement e1 ? Str(e1, "branchCode") : "", PlaceholderText = "e.g. DVO-02", CharacterCasing = CharacterCasing.Upper, MaxLength = 20 };
        var name = new TextBox { Text = existing is JsonElement e2 ? Str(e2, "branchName") : "", PlaceholderText = "e.g. Davao Downtown Branch", MaxLength = 150 };
        var address = new TextBox { Text = existing is JsonElement e3 ? Str(e3, "address") : "", PlaceholderText = "Street, city", MaxLength = 300 };
        if (existing is JsonElement main && Bool(main, "isMain")) code.ReadOnly = true;
        string? Validate() => code.Text.Trim().Length < 2 ? "Branch code needs at least 2 characters." :
                              name.Text.Trim().Length == 0 ? "Branch name is required." : null;
        if (!ShowEditor(this, existing is null ? "Add Branch" : "Edit Branch", Validate,
                ("Branch code", code), ("Branch name", name), ("Address", address))) return;
        var payload = new { branchCode = code.Text.Trim(), branchName = name.Text.Trim(), address = address.Text.Trim() };
        var result = existing is JsonElement ex
            ? await SendAsync(HttpMethod.Put, Prefix + $"branches/{Int(ex, "branchId")}", payload)
            : await SendAsync(HttpMethod.Post, Prefix + "branches", payload);
        if (!result.Ok) { Info("⚠  " + result.Message, true); MessageBox.Show(this, result.Message, "Branch", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        Info("✓  " + result.Message);
        await LoadAsync();
    }

    private async Task SetActiveAsync(bool activate)
    {
        if (Selected() is not JsonElement b) { Info("Select a branch first."); return; }
        var code = Str(b, "branchCode");
        if (!activate && MessageBox.Show(this, $"Deactivate branch {code}? It will no longer sell or receive stock.", "Deactivate branch",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        var result = await SendAsync(HttpMethod.Post, Prefix + $"branches/{Int(b, "branchId")}/{(activate ? "activate" : "deactivate")}");
        if (!result.Ok) { Info("⚠  " + result.Message, true); MessageBox.Show(this, result.Message, "Branch", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        Info("✓  " + result.Message);
        await LoadAsync();
    }

    private async Task SetStockAsync()
    {
        if (Selected() is not JsonElement b) { Info("Select a branch first."); return; }
        if (!Bool(b, "isActive")) { Info("⚠  Activate the branch before setting stock.", true); return; }
        var branchId = Int(b, "branchId");
        JsonElement[] products, stock;
        try
        {
            products = (await GetArrayAsync(Prefix + "products")).Where(p => Bool(p, "isActive")).ToArray();
            stock = await GetArrayAsync(Prefix + $"branches/{branchId}/inventory");
        }
        catch (Exception ex) { Info("⚠  " + ex.Message, true); return; }
        if (products.Length == 0) { Info("Add a product first."); return; }

        var current = stock.ToDictionary(s => Int(s, "productId"), s => Dec(s, "quantityOnHand"));
        var combo = new ComboBox();
        CrmTheme.StyleDropDown(combo, "Choose a product");
        combo.Items.AddRange(products.Select(p => (object)new Choice(Int(p, "productId"), $"{Str(p, "productCode")} — {Str(p, "productName")}")).ToArray());
        var qty = new NumericUpDown { Maximum = 1000000, DecimalPlaces = 0 };
        var info = new Label { AutoSize = true, ForeColor = CrmTheme.Muted, Text = "Choose a product." };
        combo.SelectedIndexChanged += (_, _) =>
        {
            if (combo.SelectedItem is Choice c)
            {
                var q = current.GetValueOrDefault(c.Id);
                qty.Value = Math.Min(qty.Maximum, q);
                info.Text = $"Current quantity at {Str(b, "branchCode")}: {q:0.##}. Other branches are not affected.";
            }
        };
        if (stockGrid.CurrentRow?.Cells["Product ID"].Value?.ToString() is string pid && int.TryParse(pid, out var preselect))
            combo.SelectedItem = combo.Items.Cast<Choice>().FirstOrDefault(c => c.Id == preselect);
        if (!ShowEditor(this, $"Set Stock at {Str(b, "branchCode")}", () => combo.SelectedItem is Choice ? null : "Choose a product.",
                ("Product", combo), ("Counted quantity at this branch", qty), ("Note", info))) return;
        var chosen = (Choice)combo.SelectedItem!;
        // Reorder level is company-wide; keep the current value by sending the existing one.
        var result = await SendAsync(HttpMethod.Put, Prefix + $"inventory/{chosen.Id}?branchId={branchId}",
            new { quantityOnHand = qty.Value, reorderLevel = (decimal?)null, reason = $"Stock count at {Str(b, "branchCode")}" });
        if (!result.Ok) { Info("⚠  " + result.Message, true); MessageBox.Show(this, result.Message, "Set Stock", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
        Info($"✓  Stock for {chosen.Label} at {Str(b, "branchCode")} set to {qty.Value:0}.");
        await LoadAsync();
    }
}
