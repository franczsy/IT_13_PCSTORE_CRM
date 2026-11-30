using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PrintConnect.WinForms;

// Phase 8D UI: "Update Stock" (Set Stock) dialog.
//  * Set Stock is ABSOLUTE: the branch quantity becomes exactly the number entered (5 -> 10 = 10, not 15).
//  * The product list = every ACTIVE product (zero-stock ones included, so they can be restocked), labelled with
//    the selected branch's quantity. Search filters locally (name or code/SKU); selection is kept by ProductId.
//  * Changing branch reloads that branch's quantities (one request).
//  * The reason is required when the quantity changes and is stored in the StockMovements audit trail.
//  * The current quantity shown is sent as expectedQuantity: if stock changed meanwhile, the API refuses (409).
internal sealed class StockAdjustDialog : Form
{
    internal sealed record ProductItem(int ProductId, string Code, string Name, decimal Current, string BranchCode)
    {
        public override string ToString() => $"{Name}  ({Code}) — {BranchCode}: {Current:0.##}" + (Current <= 0 ? "  · out of stock" : "");
        public bool Matches(string term) => term.Length == 0 ||
            Name.Contains(term, StringComparison.OrdinalIgnoreCase) || Code.Contains(term, StringComparison.OrdinalIgnoreCase);
    }
    internal sealed record BranchItem(int BranchId, string Code, string Name)
    {
        public override string ToString() => $"{Code} — {Name}";
    }

    private readonly string prefix;
    private readonly int? preselectBranchId;

    private readonly ComboBox branchCombo = new();
    private readonly TextBox search = new() { PlaceholderText = "Search product name or code / SKU…" };
    private readonly ComboBox productCombo = new();
    private readonly Label resultCount = Small("");
    private readonly Label branchValue = Value("—");
    private readonly Label currentValue = Value("—");
    private readonly NumericUpDown newQty = new() { Minimum = 0, Maximum = 100000000, DecimalPlaces = 2 };
    private readonly Label diffValue = Value("—");
    private readonly NumericUpDown reorder = new() { Minimum = 0, Maximum = 100000000, DecimalPlaces = 2 };
    private readonly Label statusValue = Value("—");
    private readonly TextBox reason = new() { MaxLength = 500, PlaceholderText = "e.g. Weekly cycle count, damaged box found, supplier delivery" };
    private readonly Label error = new() { AutoSize = true, ForeColor = CrmTheme.Danger, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Visible = false };
    private readonly Button saveButton = CrmTheme.Button("Save stock", true);
    private readonly Button cancelButton = CrmTheme.Button("Cancel");

    // Data (internal so the UI logic check can drive the dialog without an API).
    internal readonly List<(int Id, string Code, string Name)> Catalog = new();
    internal readonly Dictionary<int, decimal> ReorderLevels = new();
    internal readonly Dictionary<int, decimal> BranchStock = new();
    internal int? StockLoadedForBranchId;
    internal Func<int, Task<Dictionary<int, decimal>>> BranchStockLoader;
    private int loadSeq;
    private bool loading;
    private bool saving;
    private bool branchLoadFailed;
    private decimal originalReorder;
    private int? selectedProductId;   // the user's choice, kept by ProductId across searches and branch changes

    public string? ResultMessage { get; private set; }

    public StockAdjustDialog(string prefix, int? productId = null, int? branchId = null)
    {
        this.prefix = prefix;
        preselectBranchId = branchId;
        selectedProductId = productId;
        BranchStockLoader = LoadBranchStockFromApiAsync;

        Text = "Update Stock";
        CrmTheme.DialogStyle(this);
        int S(int v) => CrmTheme.Px(this, v);
        int width = S(480);

        CrmTheme.StyleDropDown(branchCombo, "Choose a branch");
        CrmTheme.StyleDropDown(productCombo, "Choose a product");
        foreach (var c in new Control[] { branchCombo, productCombo }) { c.Width = width; c.Margin = Padding.Empty; }
        productCombo.MaxDropDownItems = 14;
        foreach (var n in new[] { newQty, reorder })
        {
            CrmTheme.InputStyle(n); n.BorderStyle = BorderStyle.FixedSingle; n.Width = S(160); n.Margin = Padding.Empty;
        }
        CrmTheme.InputStyle(reason); reason.Width = width; reason.Margin = Padding.Empty;

        var layout = new TableLayoutPanel
        {
            ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(S(24), S(18), S(24), S(18)), BackColor = CrmTheme.Panel
        };
        layout.Controls.Add(new Label { Text = "Update Stock", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 15, FontStyle.Bold), Margin = Padding.Empty });
        var intro = Small("Counts are absolute: the branch quantity becomes exactly the number you enter (current 5, new 10 = 10).");
        intro.MaximumSize = new Size(width, 0);
        layout.Controls.Add(intro);
        layout.Controls.Add(Caption("BRANCH"));
        layout.Controls.Add(branchCombo);
        layout.Controls.Add(Caption("PRODUCT"));
        layout.Controls.Add(new SearchField(search) { Width = width, Margin = new Padding(0, 0, 0, S(6)) });
        layout.Controls.Add(productCombo);
        layout.Controls.Add(resultCount);

        // Summary: selected branch, current, new, difference, reorder level, resulting status.
        var summary = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Width = width, BackColor = CrmTheme.Input, Padding = new Padding(S(12), S(8), S(12), S(8)), Margin = new Padding(0, S(12), 0, 0) };
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(190)));
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        void Row(string label, Control value) { summary.Controls.Add(Small(label.ToUpperInvariant())); value.Margin = new Padding(0, S(3), 0, S(3)); summary.Controls.Add(value); }
        Row("Selected branch", branchValue);
        Row("Current stock (this branch)", currentValue);
        Row("New stock quantity", newQty);
        Row("Difference", diffValue);
        Row("Reorder level (company-wide)", reorder);
        Row("Resulting status", statusValue);
        layout.Controls.Add(summary);

        layout.Controls.Add(Caption("ADJUSTMENT REASON (SAVED IN THE STOCK HISTORY)"));
        layout.Controls.Add(reason);
        error.MaximumSize = new Size(width, 0);
        error.Margin = new Padding(0, S(10), 0, 0);
        layout.Controls.Add(error);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Width = width, Margin = new Padding(0, S(14), 0, 0), BackColor = CrmTheme.Panel };
        cancelButton.DialogResult = DialogResult.Cancel;
        buttons.Controls.Add(saveButton); buttons.Controls.Add(cancelButton);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        CancelButton = cancelButton;

        branchCombo.SelectedIndexChanged += async (_, _) => await OnBranchChangedAsync();
        search.TextChanged += (_, _) => ApplyFilter();
        productCombo.SelectedIndexChanged += (_, _) => OnProductChanged();
        newQty.ValueChanged += (_, _) => UpdateSummary();
        reorder.ValueChanged += (_, _) => UpdateSummary();
        reason.TextChanged += (_, _) => UpdateSummary();
        saveButton.Click += async (_, _) => await SaveAsync();
        FormClosing += (_, e) => e.Cancel = saving;
        Shown += async (_, _) => await LoadAsync();
        UpdateSummary();
    }

    private static Label Small(string text) => new() { Text = text, AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9f), Margin = new Padding(0, 3, 0, 3) };
    private static Label Value(string text) => new() { Text = text, AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold) };
    private Label Caption(string text) => new() { Text = text, AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Margin = new Padding(0, CrmTheme.Px(this, 12), 0, CrmTheme.Px(this, 5)) };

    internal BranchItem? SelectedBranch => branchCombo.SelectedItem as BranchItem;
    internal ProductItem? SelectedProduct => productCombo.SelectedItem as ProductItem;

    // ------------------------------------------------------------ loading
    private async Task LoadAsync()
    {
        try
        {
            loading = true; UpdateSummary();
            var products = await GetArray(prefix + "products");
            var inventory = await GetArray(prefix + "inventory");
            var branches = await GetArray(prefix + "branches");
            Catalog.Clear();
            Catalog.AddRange(products.Where(p => Bool(p, "isActive")).Select(p => (Int(p, "productId"), Str(p, "productCode"), Str(p, "productName")))
                .OrderBy(p => p.Item3, StringComparer.CurrentCultureIgnoreCase));
            ReorderLevels.Clear();
            foreach (var i in inventory) ReorderLevels[Int(i, "productId")] = Dec(i, "reorderLevel");
            var items = branches.Where(b => Bool(b, "isActive")).Select(b => new BranchItem(Int(b, "branchId"), Str(b, "branchCode"), Str(b, "branchName"))).ToArray();
            if (Catalog.Count == 0) { ShowError("No active products. Add a product first."); return; }
            if (items.Length == 0) { ShowError("No active branch. Activate a branch first."); return; }
            SetBranches(items, preselectBranchId ?? 1);   // triggers the branch stock load
        }
        catch (Exception ex) { ShowError("Could not load products or branches: " + ex.Message); }
        finally { loading = false; UpdateSummary(); }
    }

    internal void SetBranches(IEnumerable<BranchItem> branches, int preferredBranchId)
    {
        var list = branches.ToArray();
        branchCombo.Items.Clear();
        branchCombo.Items.AddRange(list.Cast<object>().ToArray());
        branchCombo.SelectedItem = list.FirstOrDefault(b => b.BranchId == preferredBranchId) ?? list.FirstOrDefault();
    }

    private async Task OnBranchChangedAsync()
    {
        var seq = ++loadSeq;
        var branch = SelectedBranch;
        StockLoadedForBranchId = null;
        branchLoadFailed = false;
        HideError();
        ApplyFilter();
        if (branch is null) return;
        try
        {
            var stock = await BranchStockLoader(branch.BranchId);
            if (IsDisposed || seq != loadSeq) return;
            BranchStock.Clear();
            foreach (var entry in stock) BranchStock[entry.Key] = entry.Value;
            StockLoadedForBranchId = branch.BranchId;
        }
        catch (Exception ex)
        {
            if (IsDisposed || seq != loadSeq) return;
            branchLoadFailed = true;
            ShowError("Could not load stock for this branch. Reopen Update Stock to retry. " + ex.Message);
        }
        ApplyFilter();
    }
    private async Task<Dictionary<int, decimal>> LoadBranchStockFromApiAsync(int branchId)
    {
        var rows = await GetArray(prefix + $"branches/{branchId}/inventory");   // all rows, including zero quantities
        return rows.ToDictionary(r => Int(r, "productId"), r => Dec(r, "quantityOnHand"));
    }

    // ------------------------------------------------------------ list + summary
    internal void ApplyFilter()
    {
        var keep = selectedProductId;
        var branchCode = SelectedBranch?.Code ?? "";
        var term = search.Text.Trim();
        var items = StockLoadedForBranchId is null ? Array.Empty<ProductItem>() :
            Catalog.Select(c => new ProductItem(c.Id, c.Code, c.Name, BranchStock.GetValueOrDefault(c.Id), branchCode))
                   .Where(p => p.Matches(term)).ToArray();
        productCombo.BeginUpdate();
        productCombo.Items.Clear();
        productCombo.Items.AddRange(items.Cast<object>().ToArray());
        productCombo.EndUpdate();
        var match = items.FirstOrDefault(p => p.ProductId == keep);
        if (match is not null) productCombo.SelectedItem = match;
        else if (term.Length > 0 && items.Length == 1) productCombo.SelectedIndex = 0;
        else productCombo.SelectedIndex = -1;
        resultCount.Text = branchLoadFailed ? "Branch stock is unavailable."
            : StockLoadedForBranchId is null ? "Loading branch stock…"
            : items.Length == 0 ? $"No active products match \"{term}\"."
            : $"Showing {items.Length:N0} of {Catalog.Count:N0} active products (zero-stock products included).";
        OnProductChanged();
    }

    private void OnProductChanged()
    {
        if (SelectedProduct is ProductItem p)
        {
            selectedProductId = p.ProductId;
            // Reset the inputs only when the product, branch or current figure really changed (re-filtering keeps typed values).
            var key = (p.ProductId, StockLoadedForBranchId, p.Current);
            if (key != populatedFor)
            {
                populatedFor = key;
                newQty.Value = Math.Min(newQty.Maximum, Math.Max(0, p.Current));
                originalReorder = ReorderLevels.GetValueOrDefault(p.ProductId);
                reorder.Value = Math.Min(reorder.Maximum, originalReorder);
            }
        }
        UpdateSummary();
    }
    private (int, int?, decimal)? populatedFor;

    internal decimal Difference => SelectedProduct is ProductItem p ? newQty.Value - p.Current : 0m;

    internal void UpdateSummary()
    {
        var p = SelectedProduct;
        var b = SelectedBranch;
        branchValue.Text = b is null ? "—" : b.ToString();
        currentValue.Text = p is null ? "—" : $"{p.Current:0.##}";
        var diff = Difference;
        diffValue.Text = p is null ? "—" : diff > 0 ? $"+{diff:0.##}" : diff < 0 ? $"{diff:0.##}" : "0 (no change)";
        diffValue.ForeColor = p is null || diff == 0 ? CrmTheme.Muted : diff > 0 ? CrmTheme.Success : CrmTheme.Warning;
        var status = p is null ? "—" : newQty.Value <= 0 ? "OUT OF STOCK" : newQty.Value <= reorder.Value ? "LOW STOCK" : "IN STOCK";
        statusValue.Text = p is null ? "—" : "●  " + status;
        statusValue.ForeColor = p is null ? CrmTheme.Muted : CrmTheme.StatusColor(status);
        branchCombo.Enabled = !saving;
        search.Enabled = productCombo.Enabled = !saving && StockLoadedForBranchId is not null;
        newQty.Enabled = reorder.Enabled = reason.Enabled = !saving && p is not null;
        cancelButton.Enabled = !saving;
        saveButton.Enabled = !loading && !saving && p is not null && b is not null && StockLoadedForBranchId == b.BranchId &&
                             (diff != 0 || reorder.Value != originalReorder);
    }

    // Returns an error message, or null when the adjustment can be saved.
    internal string? ValidateAdjustment()
    {
        if (SelectedBranch is null) return "Choose a branch.";
        if (SelectedProduct is null) return "Choose a product.";
        if (StockLoadedForBranchId != SelectedBranch.BranchId) return "Branch stock is still loading.";
        if (Difference == 0 && reorder.Value == originalReorder) return "Nothing to change: the new quantity equals the current stock.";
        if (Difference != 0 && reason.Text.Trim().Length == 0) return "Enter an adjustment reason; it is saved in the stock history.";
        return null;
    }

    private async Task SaveAsync()
    {
        if (saving) return;
        var problem = ValidateAdjustment();
        if (problem is not null) { ShowError(problem); return; }
        var p = SelectedProduct!; var b = SelectedBranch!;
        var diff = Difference;
        var confirm = $"Set stock of {p.Name} ({p.Code}) at {b.Code}:\n\n" +
                      $"Current: {p.Current:0.##}\nNew: {newQty.Value:0.##}   ({(diff > 0 ? "+" : "")}{diff:0.##})\n" +
                      $"Reorder level: {reorder.Value:0.##}\n" + (diff != 0 ? $"Reason: {reason.Text.Trim()}\n" : "") +
                      "\nThis is an absolute count: the branch quantity becomes exactly the new value.";
        if (MessageBox.Show(this, confirm, "Confirm stock adjustment", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        saving = true;
        HideError();
        UpdateSummary();
        try
        {
            using var resp = await ApiClient.Http.PutAsJsonAsync(prefix + $"inventory/{p.ProductId}?branchId={b.BranchId}", new
            {
                quantityOnHand = newQty.Value,
                reorderLevel = reorder.Value,
                reason = diff != 0 ? reason.Text.Trim() : null,
                expectedQuantity = p.Current
            });
            var body = await resp.Content.ReadAsStringAsync();
            if (resp.IsSuccessStatusCode)
            {
                ResultMessage = diff != 0
                    ? $"Stock for {p.Name} at {b.Code} set to {newQty.Value:0.##} ({(diff > 0 ? "+" : "")}{diff:0.##})."
                    : $"Reorder level for {p.Name} set to {reorder.Value:0.##}.";
                saving = false;
                DialogResult = DialogResult.OK;
                Close();
                return;
            }
            var msg = Phase8Ui.ApiMessage(body) ?? $"HTTP {(int)resp.StatusCode}";
            if ((int)resp.StatusCode == 403) msg = "Your role does not allow stock adjustments (Manager or Admin required).";
            if ((int)resp.StatusCode == 409)
            {
                populatedFor = null;
                await OnBranchChangedAsync();
                if (branchLoadFailed) return;
            }
            ShowError(msg);
        }
        catch (Exception ex) { ShowError("Save failed: " + ex.Message); }
        finally { saving = false; if (!IsDisposed) UpdateSummary(); }
    }

    private void ShowError(string text) { error.Text = "⚠  " + text; error.Visible = true; }
    private void HideError() { error.Visible = false; }

    // ------------------------------------------------------------ JSON helpers
    private static async Task<JsonElement[]> GetArray(string url)
    {
        using var resp = await ApiClient.Http.GetAsync(url);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToArray();
    }
    private static int Int(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    private static decimal Dec(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m;
    private static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";
    private static bool Bool(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
}
