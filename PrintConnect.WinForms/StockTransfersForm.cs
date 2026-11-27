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

// Phase 8C: move stock between branches (Manager/Admin) and review transfer history.
// The API validates stock atomically; this screen only shows availability as a hint.
public sealed class StockTransfersForm : Form
{
    private readonly ComboBox fromPicker = new();
    private readonly ComboBox toPicker = new();
    private readonly ComboBox productPicker = new();
    private readonly NumericUpDown quantity = new() { Minimum = 1, Maximum = 100000, Value = 1 };
    private readonly TextBox notes = new() { PlaceholderText = "Optional reason, e.g. restock for weekend sale", MaxLength = 500 };
    private readonly Label availability = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f), Margin = new Padding(0, 8, 0, 0) };
    private readonly Label message = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Margin = new Padding(0, 10, 0, 0) };
    private readonly Button transferButton = CrmTheme.Button("⇄  Transfer Stock", true);
    private readonly Button refreshButton = CrmTheme.Button("↻  Refresh");
    private readonly DataGridView historyGrid;
    private readonly Label historyState;
    private readonly Dictionary<int, decimal> fromStock = new();
    private Guid? pendingKey;
    private string? pendingSignature;
    private string Prefix => $"tenant/{ApiClient.CompanyId}/";
    private int S(int v) => CrmTheme.Px(this, v);

    public StockTransfersForm()
    {
        Text = "PC Store CRM | Stock Transfers";
        BackColor = CrmTheme.Background;
        Font = new Font("Segoe UI", 10);
        Size = new Size(1170, 750);

        var outer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(24), S(16), S(24), S(16)), BackColor = CrmTheme.Background };
        var header = PageHeader(this, "Stock Transfers", "Move stock between branches. Every transfer is recorded in the stock movement history.");

        var workspace = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = CrmTheme.Background };
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
        workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var left = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, S(8), 0), Padding = new Padding(S(20), S(16), S(20), S(14)), AutoScroll = true };
        var form = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, BackColor = CrmTheme.Panel };
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        form.Controls.Add(new Label { Text = "New Transfer", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 15, FontStyle.Bold), Margin = Padding.Empty });
        foreach (var c in new[] { fromPicker, toPicker, productPicker }) StyleCombo(c);
        StyleNumber(quantity);
        CrmTheme.InputStyle(notes); notes.Dock = DockStyle.Top; notes.Margin = Padding.Empty;
        form.Controls.Add(Caption(this, "FROM BRANCH")); form.Controls.Add(fromPicker);
        form.Controls.Add(Caption(this, "TO BRANCH")); form.Controls.Add(toPicker);
        form.Controls.Add(Caption(this, "PRODUCT (STOCK AT SOURCE BRANCH)")); form.Controls.Add(productPicker);
        form.Controls.Add(Caption(this, "QUANTITY")); form.Controls.Add(quantity);
        form.Controls.Add(availability);
        form.Controls.Add(Caption(this, "NOTES")); form.Controls.Add(notes);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Margin = new Padding(0, S(14), 0, 0), BackColor = CrmTheme.Panel };
        buttons.Controls.Add(transferButton); buttons.Controls.Add(refreshButton);
        form.Controls.Add(buttons);
        form.Controls.Add(message);
        left.Controls.Add(form);
        left.Layout += (_, _) =>
        {
            var w = new Size(Math.Max(S(120), left.ClientSize.Width - left.Padding.Horizontal - S(4)), 0);
            message.MaximumSize = w; availability.MaximumSize = w;
        };

        var history = GridCard(this, "Transfer history");
        (historyGrid, historyState) = (history.Grid, history.State);
        history.Card.Margin = new Padding(S(8), 0, 0, 0);
        StatusPills(historyGrid, "Status", s => CrmTheme.StatusColor(s));

        workspace.Controls.Add(left, 0, 0);
        workspace.Controls.Add(history.Card, 1, 0);
        outer.Controls.Add(workspace);
        outer.Controls.Add(header);
        Controls.Add(outer);

        fromPicker.SelectedIndexChanged += async (_, _) => await LoadSourceStockAsync();
        productPicker.SelectedIndexChanged += (_, _) => UpdateAvailability();
        quantity.ValueChanged += (_, _) => UpdateAvailability();
        transferButton.Click += async (_, _) => await TransferAsync();
        refreshButton.Click += async (_, _) => await LoadAsync();
        Shown += async (_, _) => await LoadAsync();
    }

    private void Info(string text, bool error = false)
    {
        message.Text = text;
        message.ForeColor = error ? CrmTheme.Danger : text.StartsWith("✓") ? CrmTheme.Success : CrmTheme.Muted;
    }

    private async Task LoadAsync()
    {
        if (!IsManagerOrAdmin)
        {
            transferButton.Enabled = false;
            Info("Stock transfers require a Manager or Admin account.", true);
            SetState(historyState, "Transfer history is available to Managers and Admins.");
            return;
        }
        try
        {
            var keepFrom = (fromPicker.SelectedItem as Choice)?.Id;
            var keepTo = (toPicker.SelectedItem as Choice)?.Id;
            var branches = (await GetArrayAsync(Prefix + "branches")).Where(b => Bool(b, "isActive"))
                .Select(b => new Choice(Int(b, "branchId"), $"{Str(b, "branchCode")} — {Str(b, "branchName")}")).ToArray();
            fromPicker.Items.Clear(); fromPicker.Items.AddRange(branches);
            toPicker.Items.Clear(); toPicker.Items.AddRange(branches);
            fromPicker.SelectedItem = branches.FirstOrDefault(b => b.Id == keepFrom) ?? branches.FirstOrDefault();
            toPicker.SelectedItem = branches.FirstOrDefault(b => b.Id == keepTo) ?? branches.FirstOrDefault(b => b.Id != (fromPicker.SelectedItem as Choice)?.Id);
            if (branches.Length < 2) Info("Create a second active branch (Branches page) before transferring stock.", true);
            await LoadSourceStockAsync();
            await LoadHistoryAsync();
        }
        catch (Exception ex) { Info("⚠  " + ex.Message, true); }
    }

    private async Task LoadSourceStockAsync()
    {
        fromStock.Clear();
        productPicker.Items.Clear();
        if (fromPicker.SelectedItem is not Choice from) { UpdateAvailability(); return; }
        try
        {
            var rows = await GetArrayAsync(Prefix + $"branches/{from.Id}/inventory");
            foreach (var r in rows.Where(r => Bool(r, "isActive")))
            {
                fromStock[Int(r, "productId")] = Dec(r, "quantityOnHand");
                if (Dec(r, "quantityOnHand") > 0)
                    productPicker.Items.Add(new Choice(Int(r, "productId"), $"{Str(r, "productCode")} — {Str(r, "productName")}  ({Dec(r, "quantityOnHand"):0.##} available)"));
            }
            if (productPicker.Items.Count > 0) productPicker.SelectedIndex = 0;
        }
        catch (Exception ex) { Info("⚠  " + ex.Message, true); }
        UpdateAvailability();
    }

    private void UpdateAvailability()
    {
        if (productPicker.SelectedItem is not Choice p || fromPicker.SelectedItem is not Choice from)
        {
            availability.Text = fromPicker.SelectedItem is null ? "" : "This branch has no stock to transfer.";
            transferButton.Enabled = false;
            return;
        }
        var available = fromStock.GetValueOrDefault(p.Id);
        var over = quantity.Value > available;
        availability.Text = $"Available at source: {available:0.##}" + (over ? "  — exceeds available stock" : "");
        availability.ForeColor = over ? CrmTheme.Warning : CrmTheme.Muted;
        transferButton.Enabled = IsManagerOrAdmin;
    }

    private async Task TransferAsync()
    {
        if (fromPicker.SelectedItem is not Choice from || toPicker.SelectedItem is not Choice to || productPicker.SelectedItem is not Choice product)
        { Info("Choose source, destination and product.", true); return; }
        if (from.Id == to.Id) { Info("⚠  Source and destination must be different branches.", true); return; }
        var qty = (int)quantity.Value;
        var signature = $"{from.Id}|{to.Id}|{product.Id}|{qty}";
        if (pendingKey is null || pendingSignature != signature) { pendingKey = Guid.NewGuid(); pendingSignature = signature; }
        transferButton.Enabled = false;
        try
        {
            var result = await SendAsync(HttpMethod.Post, Prefix + "stock-transfers", new
            {
                fromBranchId = from.Id, toBranchId = to.Id, notes = notes.Text.Trim(), clientRequestId = pendingKey,
                items = new[] { new { productId = product.Id, quantity = qty } }
            });
            pendingKey = null; pendingSignature = null;   // definitive answer from the server
            if (result.Status == 409)
            {
                Info("⚠  " + result.Message, true);
                MessageBox.Show(this, result.Message, "Insufficient Stock", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                await LoadSourceStockAsync();
                Info("⚠  " + result.Message, true);
                return;
            }
            if (!result.Ok)
            {
                Info("⚠  " + result.Message, true);
                MessageBox.Show(this, result.Message, "Transfer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            MessageBox.Show(this, result.Message, "Transfer", MessageBoxButtons.OK, MessageBoxIcon.Information);
            quantity.Value = 1; notes.Clear();
            await LoadSourceStockAsync();
            await LoadHistoryAsync();
            Info("✓  " + result.Message);
        }
        catch (Exception ex)
        {
            // Network failure: the key is kept, so retrying the same transfer cannot move stock twice.
            Info("Transfer could not be submitted. " + ex.Message + " Retrying the same transfer is safe.", true);
        }
        finally { UpdateAvailability(); }
    }

    private async Task LoadHistoryAsync()
    {
        try
        {
            SetState(historyState, "Loading transfers…");
            var rows = await GetArrayAsync(Prefix + "stock-transfers?take=300");
            var table = new DataTable();
            foreach (var c in new[] { "Transfer #", "Date", "From", "To", "Items", "Units", "By", "Status" }) table.Columns.Add(c);
            foreach (var t in rows)
            {
                var items = t.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? string.Join(", ", arr.EnumerateArray().Select(i => $"{Str(i, "productCode")} × {Int(i, "quantity")}")) : "";
                var date = DateTime.TryParse(Str(t, "createdAt"), out var d) ? d.ToLocalTime().ToString("MMM d, yyyy  h:mm tt") : Str(t, "createdAt");
                table.Rows.Add(Str(t, "transferNumber"), date, Str(t, "fromBranchCode"), Str(t, "toBranchCode"), items,
                    Int(t, "totalUnits").ToString("N0"), Str(t, "createdByName"), Str(t, "status"));
            }
            historyGrid.DataSource = table;
            SetState(historyState, rows.Length == 0 ? "No transfers yet." : null);
        }
        catch (Exception ex) { SetState(historyState, "Transfer history could not be loaded.\n" + ex.Message, true); }
    }
}
