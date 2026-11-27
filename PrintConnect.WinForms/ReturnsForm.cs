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

// Phase 8D: Returns & Rejections.
//   1. Find an order -> 2. order details and lifecycle actions (deliver, dispatch, cancel, return, reject)
//   3. return history  -> 4. selected return: receive, inspect, Manager decision, cancel.
// The API enforces every rule (eligibility, roles, branch stock, duplicates); this page only guides.
public sealed class ReturnsForm : Form
{
    private readonly TextBox orderSearch = new() { PlaceholderText = "Order # or customer name…" };
    private readonly DataGridView orderGrid, lineGrid, returnGrid, detailGrid;
    private readonly Label orderState, lineState, returnState, detailState;
    private readonly Label orderSummary = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f), Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, 6) };
    private readonly Label returnSummary = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f), Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, 6) };
    private readonly Label message = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 10, FontStyle.Bold), Dock = DockStyle.Bottom, Padding = new Padding(0, 8, 0, 0) };
    private readonly ComboBox statusFilter = new();

    private readonly Button searchButton = CrmTheme.Button("Search", true);
    private readonly Button deliverButton = CrmTheme.Button("Mark Delivered");
    private readonly Button dispatchButton = CrmTheme.Button("Out for Delivery");
    private readonly Button cancelOrderButton = CrmTheme.Button("Cancel Order");
    private readonly Button returnButton = CrmTheme.Button("↩  Return Items", true);
    private readonly Button rejectButton = CrmTheme.Button("Reject Delivery");
    private readonly Button receiveButton = CrmTheme.Button("Receive…", true);
    private readonly Button inspectButton = CrmTheme.Button("Inspect…", true);
    private readonly Button decideButton = CrmTheme.Button("Decide…", true);
    private readonly Button cancelReturnButton = CrmTheme.Button("Cancel Return");
    private readonly Button refreshButton = CrmTheme.Button("↻  Refresh");

    private JsonElement? currentOrder;
    private JsonElement[] returns = Array.Empty<JsonElement>();
    private Guid? pendingKey;
    private string? pendingSignature;
    private string Prefix => $"tenant/{ApiClient.CompanyId}/";
    private int S(int v) => CrmTheme.Px(this, v);

    public ReturnsForm()
    {
        Text = "PC Store CRM | Returns & Rejections";
        BackColor = CrmTheme.Background;
        Font = new Font("Segoe UI", 10);
        Size = new Size(1280, 800);

        var outer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(24), S(16), S(24), S(12)), BackColor = CrmTheme.Background };
        var header = PageHeader(this, "Returns & Rejections",
            "Returned goods are received and inspected first; only a Manager decision puts them back on sale or into quarantine.");

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = CrmTheme.Background };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 55));

        // 1. Find order
        var c1 = GridCard(this, "1. Find order");
        (orderGrid, orderState) = (c1.Grid, c1.State);
        var searchRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(50), WrapContents = false, BackColor = CrmTheme.Panel };
        var searchBox = new SearchField(orderSearch) { Width = S(300), Margin = new Padding(0, S(4), S(8), 0) };
        searchRow.Controls.Add(searchBox); searchRow.Controls.Add(searchButton);
        AddAbove(c1.Card, searchRow);
        // Multi-line summaries: fixed height, wrapped text.
        orderSummary.AutoSize = false; orderSummary.Height = S(66);
        returnSummary.AutoSize = false; returnSummary.Height = S(48);

        // 2. Order details
        var c2 = GridCard(this, "2. Order details");
        (lineGrid, lineState) = (c2.Grid, c2.State);
        var orderActions = Toolbar(deliverButton, dispatchButton, cancelOrderButton, returnButton, rejectButton);
        AddAbove(c2.Card, orderSummary);
        AddBelow(c2.Card, orderActions);

        // 3. Returns history
        var c3 = GridCard(this, "3. Returns & rejections");
        (returnGrid, returnState) = (c3.Grid, c3.State);
        CrmTheme.StyleDropDown(statusFilter, "All statuses");
        statusFilter.Width = S(200);
        statusFilter.Items.AddRange(new object[] { "All statuses", "AwaitingReceipt", "Received", "Inspected", "Completed", "Cancelled" });
        statusFilter.SelectedIndex = 0;
        var filterRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = S(50), WrapContents = false, BackColor = CrmTheme.Panel };
        filterRow.Controls.Add(statusFilter); filterRow.Controls.Add(refreshButton);
        AddAbove(c3.Card, filterRow);

        // 4. Selected return
        var c4 = GridCard(this, "4. Selected return");
        (detailGrid, detailState) = (c4.Grid, c4.State);
        AddAbove(c4.Card, returnSummary);
        AddBelow(c4.Card, Toolbar(receiveButton, inspectButton, decideButton, cancelReturnButton));

        foreach (var c in new[] { c1.Card, c2.Card, c3.Card, c4.Card }) c.Margin = new Padding(S(6));
        grid.Controls.Add(c1.Card, 0, 0); grid.Controls.Add(c2.Card, 0, 1);
        grid.Controls.Add(c3.Card, 1, 0); grid.Controls.Add(c4.Card, 1, 1);

        outer.Controls.Add(grid);
        outer.Controls.Add(message);
        outer.Controls.Add(header);
        Controls.Add(outer);

        StatusPills(orderGrid, "Status", OrderColor);
        StatusPills(returnGrid, "Status", ReturnColor);
        StatusPills(detailGrid, "Disposition", DispositionColor);

        // Role hints (the API enforces the real rules).
        cancelOrderButton.Enabled = IsManagerOrAdmin;
        cancelReturnButton.Enabled = IsManagerOrAdmin;
        decideButton.Enabled = IsManagerOrAdmin;

        searchButton.Click += async (_, _) => await SearchOrdersAsync();
        orderSearch.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await SearchOrdersAsync(); } };
        orderGrid.SelectionChanged += async (_, _) => await LoadOrderAsync();
        returnGrid.SelectionChanged += (_, _) => ShowReturnDetail();
        statusFilter.SelectedIndexChanged += async (_, _) => await LoadReturnsAsync();
        refreshButton.Click += async (_, _) => await LoadReturnsAsync();
        deliverButton.Click += async (_, _) => await OrderActionAsync("deliver", "Mark this order as delivered / handed over to the customer?");
        dispatchButton.Click += async (_, _) => await OrderActionAsync("dispatch", "Mark this order as out for delivery?");
        cancelOrderButton.Click += async (_, _) => await CancelOrderAsync();
        returnButton.Click += async (_, _) => await CreateReturnAsync(rejection: false);
        rejectButton.Click += async (_, _) => await CreateReturnAsync(rejection: true);
        receiveButton.Click += async (_, _) => await ReceiveAsync();
        inspectButton.Click += async (_, _) => await InspectAsync();
        decideButton.Click += async (_, _) => await DecideAsync();
        cancelReturnButton.Click += async (_, _) => await CancelReturnAsync();
        Shown += async (_, _) => { UpdateOrderButtons(); UpdateReturnButtons(); await SearchOrdersAsync(); await LoadReturnsAsync(); };
    }

    // ------------------------------------------------------------ layout helpers
    private static void AddAbove(Control card, Control c) { c.Dock = DockStyle.Top; card.Controls.Add(c); ReorderTop(card); }
    private static void AddBelow(Control card, Control c) { c.Dock = DockStyle.Bottom; card.Controls.Add(c); }
    private static void ReorderTop(Control card)
    {
        // Keep the card's title panel first, then the added top controls, then the fill area.
        var title = card.Controls.Cast<Control>().FirstOrDefault(c => c.Dock == DockStyle.Top && c.Controls.ContainsKey("title"));
        title?.SendToBack();
        foreach (var fill in card.Controls.Cast<Control>().Where(c => c.Dock == DockStyle.Fill).ToList()) fill.BringToFront();
    }
    private FlowLayoutPanel Toolbar(params Button[] buttons)
    {
        var bar = new FlowLayoutPanel { Height = S(52), WrapContents = false, AutoScroll = true, BackColor = CrmTheme.Panel, Padding = new Padding(0, S(6), 0, 0) };
        foreach (var b in buttons) bar.Controls.Add(b);
        return bar;
    }

    private void Info(string text, bool error = false)
    {
        message.Text = text;
        message.ForeColor = error ? CrmTheme.Danger : text.StartsWith("✓") ? CrmTheme.Success : CrmTheme.Muted;
    }

    private static Color OrderColor(string s) => s switch
    {
        "Cancelled" or "DeliveryRejected" => CrmTheme.Danger,
        "Pending" => CrmTheme.Warning,
        "OutForDelivery" => CrmTheme.Violet,
        "Delivered" => CrmTheme.Accent,
        _ => CrmTheme.Success
    };
    private static Color ReturnColor(string s) => s switch
    {
        "AwaitingReceipt" => CrmTheme.Warning,
        "Received" or "Inspected" => CrmTheme.Accent,
        "Completed" => CrmTheme.Success,
        "Cancelled" => CrmTheme.Danger,
        _ => CrmTheme.Muted
    };
    private static Color DispositionColor(string s) => s switch
    {
        "AwaitingDecision" or "AwaitingInspection" or "AwaitingReceipt" => CrmTheme.Warning,
        "Restocked" or "Repaired" => CrmTheme.Success,
        "Quarantined" => CrmTheme.Violet,
        "SupplierReturned" => CrmTheme.Secondary,
        "WrittenOff" => CrmTheme.Danger,
        _ => CrmTheme.Muted
    };

    private static string Local(string iso) => DateTime.TryParse(iso, out var d) ? d.ToLocalTime().ToString("MMM d, yyyy h:mm tt") : iso;

    // ------------------------------------------------------------ 1. orders
    private async Task SearchOrdersAsync()
    {
        try
        {
            SetState(orderState, "Searching…");
            var rows = await GetArrayAsync(Prefix + "orders/lookup?take=100&term=" + Uri.EscapeDataString(orderSearch.Text.Trim()));
            var table = new DataTable();
            foreach (var c in new[] { "Order #", "Date", "Customer", "Branch", "Status", "Total (PHP)" }) table.Columns.Add(c);
            foreach (var o in rows)
                table.Rows.Add(Int(o, "orderId"), Local(Str(o, "orderDate")), Str(o, "customerName"), Str(o, "sellingBranchCode"),
                    Str(o, "status"), Dec(o, "totalAmount").ToString("N2"));
            orderGrid.DataSource = table;
            SetState(orderState, rows.Length == 0 ? "No orders match." : null);
        }
        catch (Exception ex) { SetState(orderState, "Orders could not be loaded.\n" + ex.Message, true); }
    }

    private int? SelectedOrderId() =>
        orderGrid.CurrentRow?.Cells["Order #"].Value is object v && int.TryParse(v.ToString(), out var id) ? id : null;

    private int orderLoadSeq;   // only the latest order load may update the panel

    private async Task LoadOrderAsync(int? orderId = null)
    {
        var seq = ++orderLoadSeq;
        orderId ??= SelectedOrderId();
        currentOrder = null;
        UpdateOrderButtons();
        if (orderId is null) { lineGrid.DataSource = null; orderSummary.Text = "Select an order above."; return; }
        try
        {
            using var resp = await ApiClient.Http.GetAsync(Prefix + $"orders/{orderId}/returnable");
            var body = await resp.Content.ReadAsStringAsync();
            if (seq != orderLoadSeq) return;
            if (!resp.IsSuccessStatusCode) { Info("⚠  " + (ApiMessage(body) ?? body), true); return; }
            using var doc = JsonDocument.Parse(body);
            var o = doc.RootElement.GetProperty("data").Clone();
            currentOrder = o;
            var tracked = Bool(o, "stockTracked");
            orderSummary.Text = $"Order #{Int(o, "orderId")}  •  {Str(o, "customerName")}  •  sold at {Str(o, "sellingBranchCode")}  •  {Str(o, "status")}  •  ₱{Dec(o, "totalAmount"):N2}\n" +
                (tracked ? "Stock was deducted at sale: cancellations release it, returns can be received." :
                           "⚠ Sold before stock tracking: no verified deduction. Cancelling changes NO stock; returns into stock are not possible.");
            orderSummary.ForeColor = tracked ? CrmTheme.Muted : CrmTheme.Warning;
            var table = new DataTable();
            foreach (var c in new[] { "Line", "Product", "Sold", "Deducted", "Claimed", "Eligible", "Unit price" }) table.Columns.Add(c);
            foreach (var l in o.GetProperty("lines").EnumerateArray())
                table.Rows.Add(Int(l, "orderItemId"), $"{Str(l, "productCode")} — {Str(l, "productName")}", Int(l, "soldQuantity"),
                    Int(l, "deductedQuantity"), Int(l, "claimedForReturn"), Int(l, "eligibleToReturn"), Dec(l, "unitPrice").ToString("N2"));
            lineGrid.DataSource = table;
            SetState(lineState, null);
            var hist = o.GetProperty("history").EnumerateArray().Select(h => $"{Str(h, "fromStatus")} → {Str(h, "toStatus")} by {Str(h, "changedByName")}").ToList();
            if (hist.Count > 0) orderSummary.Text += "\nHistory: " + string.Join("; ", hist.TakeLast(3));
        }
        catch (Exception ex) { Info("⚠  " + ex.Message, true); }
        UpdateOrderButtons();
    }

    private void UpdateOrderButtons()
    {
        bool Flag(string n) => currentOrder is JsonElement o && Bool(o, n);
        deliverButton.Enabled = Flag("canDeliver");
        dispatchButton.Enabled = Flag("canDispatch");
        cancelOrderButton.Enabled = Flag("canCancel") && IsManagerOrAdmin;
        returnButton.Enabled = Flag("canReturn");
        rejectButton.Enabled = Flag("canReject");
    }

    private async Task OrderActionAsync(string action, string question)
    {
        if (currentOrder is not JsonElement o) return;
        if (MessageBox.Show(this, question, "Order", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        var r = await SendAsync(HttpMethod.Post, Prefix + $"orders/{Int(o, "orderId")}/{action}");
        await AfterActionAsync(r, Int(o, "orderId"));
    }

    private async Task CancelOrderAsync()
    {
        if (currentOrder is not JsonElement o) return;
        var tracked = Bool(o, "stockTracked");
        var reason = new TextBox { MaxLength = 500, PlaceholderText = "Why is the order cancelled?" };
        var effect = new Label
        {
            AutoSize = true,
            ForeColor = tracked ? CrmTheme.Muted : CrmTheme.Warning,
            Text = tracked
                ? $"The verified stock deduction will be released back to {Str(o, "sellingBranchCode")}."
                : "This order never deducted stock (sold before stock tracking). NO stock will be added; only the order status changes. The original order lines, prices and totals are preserved."
        };
        if (!ShowEditor(this, $"Cancel order #{Int(o, "orderId")}", () => reason.Text.Trim().Length == 0 ? "A reason is required." : null,
                ("Reason", reason), ("Stock effect", effect))) return;
        var r = await SendAsync(HttpMethod.Post, Prefix + $"orders/{Int(o, "orderId")}/cancel", new { reason = reason.Text.Trim() });
        await AfterActionAsync(r, Int(o, "orderId"));
    }

    private async Task CreateReturnAsync(bool rejection)
    {
        if (currentOrder is not JsonElement o) return;
        var orderId = Int(o, "orderId");
        var reason = new TextBox { MaxLength = 500, PlaceholderText = rejection ? "Why did the customer reject the delivery?" : "Why is the customer returning it?" };
        object payload;
        string signature;
        if (rejection)
        {
            var note = new Label { AutoSize = true, ForeColor = CrmTheme.Muted, Text = "All eligible units are tracked back as one rejection. Stock changes only when the goods are physically received." };
            if (!ShowEditor(this, $"Reject delivery of order #{orderId}", () => reason.Text.Trim().Length == 0 ? "A reason is required." : null,
                    ("Reason", reason), ("Note", note))) return;
            signature = $"R|{orderId}|{reason.Text.Trim()}";
            payload = new { orderId, returnType = "DeliveryRejection", reason = reason.Text.Trim(), clientRequestId = Key(signature) };
        }
        else
        {
            var lines = o.GetProperty("lines").EnumerateArray().Where(l => Int(l, "eligibleToReturn") > 0)
                .Select(l => new Choice(Int(l, "orderItemId"), $"{Str(l, "productCode")} — {Str(l, "productName")}  (eligible {Int(l, "eligibleToReturn")})", Int(l, "eligibleToReturn"))).ToArray();
            if (lines.Length == 0) { Info("⚠  Nothing on this order is eligible for return.", true); return; }
            var combo = new ComboBox(); CrmTheme.StyleDropDown(combo, "Choose the order line");
            combo.Items.AddRange(lines); combo.SelectedIndex = 0;
            var qty = new NumericUpDown { Minimum = 1, Maximum = (int)lines[0].Value, Value = 1 };
            combo.SelectedIndexChanged += (_, _) => { if (combo.SelectedItem is Choice c) { qty.Maximum = c.Value; } };
            if (!ShowEditor(this, $"Return items from order #{orderId}",
                    () => reason.Text.Trim().Length == 0 ? "A reason is required." : combo.SelectedItem is null ? "Choose a line." : null,
                    ("Order line", combo), ("Quantity returned", qty), ("Reason", reason))) return;
            var line = (Choice)combo.SelectedItem!;
            signature = $"C|{orderId}|{line.Id}|{qty.Value}|{reason.Text.Trim()}";
            payload = new { orderId, returnType = "CustomerReturn", reason = reason.Text.Trim(), clientRequestId = Key(signature),
                            items = new[] { new { orderItemId = line.Id, quantity = (int)qty.Value } } };
        }
        try
        {
            var r = await SendAsync(HttpMethod.Post, Prefix + "returns", payload);
            pendingKey = null; pendingSignature = null;   // definitive server answer
            await AfterActionAsync(r, orderId);
        }
        catch (Exception ex) { Info("Could not submit (retrying the same request is safe): " + ex.Message, true); }
    }

    // Idempotency key reused only for the identical request after a network failure.
    private Guid Key(string signature)
    {
        if (pendingKey is null || pendingSignature != signature) { pendingKey = Guid.NewGuid(); pendingSignature = signature; }
        return pendingKey.Value;
    }

    private async Task AfterActionAsync(ApiResult r, int? orderId = null)
    {
        if (!r.Ok)
        {
            Info("⚠  " + r.Message, true);
            MessageBox.Show(this, r.Message, r.Status == 409 ? "Not possible" : "Request failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        else Info("✓  " + r.Message);
        var keepReturn = SelectedReturnId();
        await SearchOrdersAsync();
        if (orderId is int id) SelectOrder(id);
        await LoadOrderAsync(orderId);
        await LoadReturnsAsync(keepReturn);
        if (r.Ok) Info("✓  " + r.Message);
    }

    private void SelectOrder(int id)
    {
        foreach (DataGridViewRow row in orderGrid.Rows)
            if (row.Cells["Order #"].Value?.ToString() == id.ToString()) { orderGrid.CurrentCell = row.Cells["Customer"]; return; }
    }

    // ------------------------------------------------------------ 3/4. returns
    private int? SelectedReturnId() =>
        returnGrid.CurrentRow?.Cells["ID"].Value is object v && int.TryParse(v.ToString(), out var id) ? id : null;

    private JsonElement? SelectedReturn()
    {
        var id = SelectedReturnId();
        var match = returns.FirstOrDefault(r => Int(r, "salesReturnId") == id);
        return id is null || match.ValueKind == JsonValueKind.Undefined ? null : match;
    }

    private async Task LoadReturnsAsync(int? keep = null)
    {
        keep ??= SelectedReturnId();
        try
        {
            var status = statusFilter.SelectedIndex > 0 ? statusFilter.SelectedItem!.ToString() : "";
            returns = await GetArrayAsync(Prefix + "returns?take=300" + (status!.Length > 0 ? "&status=" + status : ""));
            var table = new DataTable();
            foreach (var c in new[] { "ID", "Return #", "Order #", "Type", "Status", "Customer", "Sold at", "Received at", "Requested", "By" }) table.Columns.Add(c);
            foreach (var r in returns)
                table.Rows.Add(Int(r, "salesReturnId"), Str(r, "returnNumber"), Int(r, "orderId"),
                    Str(r, "returnType") == "DeliveryRejection" ? "Rejected delivery" : "Customer return",
                    Str(r, "status"), Str(r, "customerName"), Str(r, "sellingBranchCode"),
                    Str(r, "receivingBranchCode").Length > 0 ? Str(r, "receivingBranchCode") : "—",
                    Local(Str(r, "requestedAt")), Str(r, "requestedByName"));
            returnGrid.DataSource = table;
            if (returnGrid.Columns.Contains("ID")) returnGrid.Columns["ID"]!.Visible = false;
            SetState(returnState, returns.Length == 0 ? "No returns yet." : null);
            if (keep is int k)
                foreach (DataGridViewRow row in returnGrid.Rows)
                    if (row.Cells["ID"].Value?.ToString() == k.ToString()) { returnGrid.CurrentCell = row.Cells["Return #"]; break; }
        }
        catch (Exception ex) { SetState(returnState, "Returns could not be loaded.\n" + ex.Message, true); }
        ShowReturnDetail();
    }

    private void ShowReturnDetail()
    {
        var table = new DataTable();
        foreach (var c in new[] { "InspectionId", "ItemId", "Product", "Qty", "Condition", "Disposition", "Inspected by", "Decided by" }) table.Columns.Add(c);
        if (SelectedReturn() is not JsonElement r)
        {
            returnSummary.Text = "Select a return to see its items and inspection lines.";
            detailGrid.DataSource = table; UpdateReturnButtons(); return;
        }
        var status = Str(r, "status");
        returnSummary.Text = $"{Str(r, "returnNumber")}  •  order #{Int(r, "orderId")}  •  {Str(r, "status")}  •  reason: {Str(r, "reason")}\n" +
            (status == "AwaitingReceipt" ? "Goods not physically received yet: no stock has changed." :
             $"Received at {Str(r, "receivingBranchCode")} by {Str(r, "receivedByName")} on {Local(Str(r, "receivedAt"))}.");
        foreach (var item in r.GetProperty("items").EnumerateArray())
        {
            var product = $"{Str(item, "productCode")} — {Str(item, "productName")}";
            var inspections = item.GetProperty("inspections").EnumerateArray().ToList();
            if (inspections.Count == 0)
                table.Rows.Add("", Int(item, "salesReturnItemId"), product, Int(item, "quantity"), "—",
                    status == "AwaitingReceipt" ? "AwaitingReceipt" : status == "Cancelled" ? "Cancelled" : "AwaitingInspection", "", "");
            foreach (var x in inspections)
                table.Rows.Add(Int(x, "returnInspectionId"), Int(item, "salesReturnItemId"), product, Int(x, "quantity"), Str(x, "condition"),
                    Str(x, "disposition"), Str(x, "inspectedByName"), Str(x, "decidedByName"));
        }
        detailGrid.DataSource = table;
        foreach (var hidden in new[] { "InspectionId", "ItemId" }) if (detailGrid.Columns.Contains(hidden)) detailGrid.Columns[hidden]!.Visible = false;
        SetState(detailState, null);
        UpdateReturnButtons();
    }

    private string? SelectedDisposition() => detailGrid.CurrentRow?.Cells["Disposition"].Value?.ToString();
    private int? SelectedInspectionId() =>
        detailGrid.CurrentRow?.Cells["InspectionId"].Value is object v && int.TryParse(v.ToString(), out var id) ? id : null;

    private void UpdateReturnButtons()
    {
        var r = SelectedReturn();
        var status = r is JsonElement e ? Str(e, "status") : "";
        receiveButton.Enabled = status == "AwaitingReceipt";
        inspectButton.Enabled = status == "Received";
        decideButton.Enabled = IsManagerOrAdmin && status is "Inspected" or "Received";
        cancelReturnButton.Enabled = IsManagerOrAdmin && status == "AwaitingReceipt" && r is JsonElement x && Str(x, "returnType") == "CustomerReturn";
    }

    private async Task ReceiveAsync()
    {
        if (SelectedReturn() is not JsonElement r) return;
        JsonElement[] branches;
        try { branches = (await GetArrayAsync(Prefix + "branches")).Where(b => Bool(b, "isActive")).ToArray(); }
        catch (Exception ex) { Info("⚠  " + ex.Message, true); return; }
        var combo = new ComboBox(); CrmTheme.StyleDropDown(combo, "Receiving branch");
        var choices = branches.Select(b => new Choice(Int(b, "branchId"), $"{Str(b, "branchCode")} — {Str(b, "branchName")}")).ToArray();
        combo.Items.AddRange(choices);
        combo.SelectedItem = choices.FirstOrDefault(c => c.Id == Int(r, "sellingBranchId")) ?? choices.FirstOrDefault();
        var note = new Label { AutoSize = true, ForeColor = CrmTheme.Muted, Text = "Goods go into PENDING INSPECTION at this branch. They are not sellable until a Manager approves." };
        if (!ShowEditor(this, $"Receive {Str(r, "returnNumber")}", () => combo.SelectedItem is null ? "Choose the receiving branch." : null,
                ("Physically received at", combo), ("Note", note))) return;
        var result = await SendAsync(HttpMethod.Post, Prefix + $"returns/{Int(r, "salesReturnId")}/receive", new { receivingBranchId = ((Choice)combo.SelectedItem!).Id });
        await AfterActionAsync(result, Int(r, "orderId"));
    }

    private async Task InspectAsync()
    {
        if (SelectedReturn() is not JsonElement r) return;
        var items = r.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("inspections").GetArrayLength() == 0).ToList();
        if (items.Count == 0) { Info("All items are already inspected."); return; }
        var fields = new List<(string, Control)>();
        var inputs = new List<(int ItemId, int Qty, NumericUpDown Resellable, Label Defective)>();
        foreach (var item in items)
        {
            var qty = Int(item, "quantity");
            var resellable = new NumericUpDown { Minimum = 0, Maximum = qty, Value = qty };
            var defective = new Label { AutoSize = true, ForeColor = CrmTheme.Muted, Text = "Defective: 0" };
            resellable.ValueChanged += (_, _) => defective.Text = $"Defective: {qty - (int)resellable.Value}";
            fields.Add(($"{Str(item, "productCode")} ×{qty}: resellable units", resellable));
            fields.Add(("", defective));
            inputs.Add((Int(item, "salesReturnItemId"), qty, resellable, defective));
        }
        var notes = new TextBox { MaxLength = 500, PlaceholderText = "Findings (seal intact, scratches, does not power on…)" };
        fields.Add(("Inspection notes", notes));
        if (!ShowEditor(this, $"Inspect {Str(r, "returnNumber")}", () => null, fields.ToArray())) return;
        var payload = new
        {
            items = inputs.Select(i => new
            {
                salesReturnItemId = i.ItemId, resellableQuantity = (int)i.Resellable.Value,
                defectiveQuantity = i.Qty - (int)i.Resellable.Value, notes = notes.Text.Trim()
            }).ToArray()
        };
        var result = await SendAsync(HttpMethod.Post, Prefix + $"returns/{Int(r, "salesReturnId")}/inspect", payload);
        await AfterActionAsync(result, Int(r, "orderId"));
    }

    private async Task DecideAsync()
    {
        if (SelectedReturn() is not JsonElement r) return;
        if (SelectedInspectionId() is not int inspectionId) { Info("Select an inspection line in the lower grid first.", true); return; }
        var disposition = SelectedDisposition();
        var condition = detailGrid.CurrentRow?.Cells["Condition"].Value?.ToString();
        var actions = disposition switch
        {
            "AwaitingDecision" => condition == "Resellable"
                ? new[] { ("Restock", "Restock → Available (sellable)"), ("Quarantine", "Quarantine (not sellable)") }
                : new[] { ("Quarantine", "Quarantine (not sellable)") },
            "Quarantined" => new[] { ("SupplierReturn", "Return to supplier"), ("Repaired", "Repaired → Available"), ("WriteOff", "Write off / scrap") },
            _ => Array.Empty<(string, string)>()
        };
        if (actions.Length == 0) { Info($"This line is {disposition}; no further decision is possible.", true); return; }
        var combo = new ComboBox(); CrmTheme.StyleDropDown(combo, "Decision");
        combo.Items.AddRange(actions.Select((a, i) => (object)new Choice(i, a.Item2)).ToArray()); combo.SelectedIndex = 0;
        var reason = new TextBox { MaxLength = 500, PlaceholderText = "Reason (required for write-off)" };
        var supplier = new ComboBox(); CrmTheme.StyleDropDown(supplier, "Supplier (optional)");
        var reference = new TextBox { MaxLength = 100, PlaceholderText = "RMA / repair / reference number (optional)" };
        if (disposition == "Quarantined")
        {
            try
            {
                var suppliers = await GetArrayAsync(Prefix + "suppliers");
                supplier.Items.Add(new Choice(0, "— none —"));
                supplier.Items.AddRange(suppliers.Select(s => (object)new Choice(Int(s, "supplierId"), $"{Str(s, "supplierCode")} — {Str(s, "supplierName")}")).ToArray());
                supplier.SelectedIndex = 0;
            }
            catch { /* supplier list is optional */ }
        }
        string? Validate() => actions[((Choice)combo.SelectedItem!).Id].Item1 == "WriteOff" && reason.Text.Trim().Length == 0
            ? "A reason is required for a write-off." : null;
        var fields = new List<(string, Control)> { ("Decision", combo), ("Reason", reason) };
        if (disposition == "Quarantined") { fields.Add(("Supplier", supplier)); fields.Add(("Reference", reference)); }
        if (!ShowEditor(this, $"Decide inspection line ({condition}, {disposition})", Validate, fields.ToArray())) return;
        var action = actions[((Choice)combo.SelectedItem!).Id].Item1;
        var supplierId = supplier.SelectedItem is Choice sc && sc.Id > 0 ? sc.Id : (int?)null;
        var result = await SendAsync(HttpMethod.Post, Prefix + $"return-inspections/{inspectionId}/decide",
            new { action, reason = reason.Text.Trim(), supplierId, reference = reference.Text.Trim() });
        await AfterActionAsync(result, Int(r, "orderId"));
    }

    private async Task CancelReturnAsync()
    {
        if (SelectedReturn() is not JsonElement r) return;
        var reason = new TextBox { MaxLength = 500, PlaceholderText = "Why is the return request withdrawn?" };
        if (!ShowEditor(this, $"Cancel {Str(r, "returnNumber")}", () => reason.Text.Trim().Length == 0 ? "A reason is required." : null, ("Reason", reason))) return;
        var result = await SendAsync(HttpMethod.Post, Prefix + $"returns/{Int(r, "salesReturnId")}/cancel", new { reason = reason.Text.Trim() });
        await AfterActionAsync(result, Int(r, "orderId"));
    }
}
