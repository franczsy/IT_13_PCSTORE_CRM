using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using static PrintConnect.WinForms.Phase8Ui;

namespace PrintConnect.WinForms;

// Phase 9: Promotions (Manager/Admin manage; everyone can view) and the Admin "promotion and retention" workflow.
// Promotions are recorded and tracked only: nothing is published externally and order prices are not changed.
internal sealed class PromotionsForm : CrmPage
{
    internal static readonly Option[] Types =
    [
        new("PcBundle", "PC bundle"),
        new("FreeCheckupRepeatClient", "Free PC check-up (repeat client)"),
        new("StudentDiscount", "Student discount"),
        new("SeasonalSale", "Seasonal sale"),
    ];
    private static readonly string[] Statuses = ["Draft", "Active", "Paused", "Ended"];
    private readonly DataGridView promoGrid;
    private readonly Label promoState;
    private readonly DataGridView? retentionGrid;
    private readonly Label? retentionState, retentionTitle;
    private readonly Button newButton, editButton, activateButton, pauseButton, endButton;
    private readonly Button? repeatButton, lapsedButton, outreachButton;
    private JsonElement[] promotions = [];
    private string segment = "Repeat";

    public PromotionsForm() : base("Promotions", IsAdmin
        ? "Manage promotions and run retention outreach to repeat and lapsed customers. Publishing to social media stays manual."
        : "PC bundles, free check-ups for repeat clients, student discounts and seasonal sales. Publishing to social media stays manual.")
    {
        newButton = AddButton("+  New Promotion", true, IsManagerOrAdmin, () => EditAsync(null));
        editButton = AddButton("Edit", false, IsManagerOrAdmin, () => Selected() is JsonElement p ? EditAsync(p) : Hint());
        activateButton = AddButton("Activate", false, IsManagerOrAdmin, () => SetStatusAsync("Active"));
        pauseButton = AddButton("Pause", false, IsManagerOrAdmin, () => SetStatusAsync("Paused"));
        endButton = AddButton("End", false, IsManagerOrAdmin, () => SetStatusAsync("Ended"));
        if (IsAdmin)
        {
            repeatButton = AddButton("Find Repeat Clients", false, true, () => LoadRetentionAsync("Repeat"));
            lapsedButton = AddButton("Find Lapsed Customers", false, true, () => LoadRetentionAsync("Lapsed"));
            outreachButton = AddButton("Create Retention Outreach…", true, true, CreateOutreachAsync);
        }
        AddButton("↻  Refresh", false, true, LoadAsync);

        var top = GridCard(this, "Promotions");
        (promoGrid, promoState) = (top.Grid, top.State);
        StatusPills(promoGrid, "Status", s => s switch { "Active" => CrmTheme.Success, "Paused" => CrmTheme.Warning, "Ended" => CrmTheme.Muted, _ => CrmTheme.Secondary });
        if (!IsAdmin) { content.Controls.Add(top.Card); return; }

        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = CrmTheme.Background };
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var bottom = GridCard(this, "Retention: repeat clients");
        (retentionGrid, retentionState) = (bottom.Grid, bottom.State);
        retentionGrid.MultiSelect = true;
        retentionTitle = (Label)bottom.Card.Controls.Cast<Control>().OfType<Panel>().First(p => p.Dock == DockStyle.Top).Controls["title"]!;
        top.Card.Margin = new Padding(0, 0, 0, S(8));
        bottom.Card.Margin = new Padding(0, S(8), 0, 0);
        split.Controls.Add(top.Card, 0, 0);
        split.Controls.Add(bottom.Card, 0, 1);
        content.Controls.Add(split);
    }

    private Task Hint() { Info("Select a promotion first."); return Task.CompletedTask; }
    private JsonElement? Selected() => Find(promotions, "promotionId", SelectedKey(promoGrid));
    internal static string TypeLabel(string value) => Types.FirstOrDefault(t => t.Value == value)?.Label ?? value;

    protected override async Task LoadAsync()
    {
        SetState(promoState, "Loading promotions…");
        promotions = await GetArrayAsync(Prefix + "promotions");
        var table = Table("ID", "Code", "Name", "Type", "Offer", "Starts", "Ends", "Status", "Outreach (done/total)");
        foreach (var p in promotions)
        {
            var offer = Str(p, "discountPercent").Length > 0 ? $"{Dec(p, "discountPercent"):0.##}% off"
                : Str(p, "discountAmount").Length > 0 ? $"₱{Dec(p, "discountAmount"):N0} off" : Str(p, "description");
            table.Rows.Add(Int(p, "promotionId"), Str(p, "promotionCode"), Str(p, "name"), TypeLabel(Str(p, "promotionType")), offer,
                LocalDate(p, "startDate"), LocalDate(p, "endDate"), Str(p, "status"), $"{Int(p, "outreachCompleted")} / {Int(p, "outreachTotal")}");
        }
        Bind(promoGrid, table, SelectedKey(promoGrid));
        SetState(promoState, promotions.Length == 0 ? "No promotions yet." : null);
        Info($"{promotions.Count(p => Str(p, "status") == "Active")} active promotion(s). Promotions are tracked here; share them on social media manually.");
        if (IsAdmin) await LoadRetentionAsync(segment);
    }

    private static string LocalDate(JsonElement e, string name) => DateTime.TryParse(Str(e, name), out var d) ? d.ToString("MMM d, yyyy") : "";

    private async Task EditAsync(JsonElement? existing)
    {
        string V(string name) => existing is JsonElement e ? Str(e, name) : "";
        var code = new TextBox { Text = V("promotionCode"), MaxLength = 30, CharacterCasing = CharacterCasing.Upper, PlaceholderText = "e.g. BUNDLE-DEC" };
        var name = new TextBox { Text = V("name"), MaxLength = 150 };
        var type = Combo(Types, Types.FirstOrDefault(t => t.Value == V("promotionType")));
        var description = MultiLine(V("description"), 1000, 60);
        var discountKind = Combo(["No discount value", "Percent off", "Fixed amount off (PHP)"],
            V("discountPercent").Length > 0 ? "Percent off" : V("discountAmount").Length > 0 ? "Fixed amount off (PHP)" : "No discount value");
        var discount = new NumericUpDown { Maximum = 10_000_000, DecimalPlaces = 2, ThousandsSeparator = true,
            Value = existing is JsonElement ev ? Math.Max(Dec(ev, "discountPercent"), Dec(ev, "discountAmount")) : 0 };
        var start = DatePicker(DateTime.TryParse(V("startDate"), out var s) ? s : DateTime.Today, withTime: false);
        var end = DatePicker(DateTime.TryParse(V("endDate"), out var en) ? en : DateTime.Today.AddDays(30), withTime: false);
        var status = Combo(Statuses, V("status").Length > 0 ? V("status") : "Draft");
        string? Validate() =>
            code.Text.Trim().Length < 2 ? "Enter a promotion code (2-30 characters)." :
            name.Text.Trim().Length == 0 ? "Enter a promotion name." :
            end.Value.Date < start.Value.Date ? "The end date must be on or after the start date." :
            discountKind.SelectedIndex > 0 && discount.Value <= 0 ? "Enter the discount value." : null;
        if (!ShowEditor(this, existing is null ? "New Promotion" : "Edit Promotion", Validate,
                ("Code", code), ("Name", name), ("Type", type), ("Description / bundle contents", description),
                ("Discount", discountKind), ("Discount value", discount), ("Starts", start), ("Ends", end), ("Status", status))) return;
        var payload = new
        {
            promotionCode = code.Text.Trim(), name = name.Text.Trim(), promotionType = (type.SelectedItem as Option)?.Value,
            description = description.Text.Trim(),
            discountPercent = discountKind.SelectedIndex == 1 ? discount.Value : (decimal?)null,
            discountAmount = discountKind.SelectedIndex == 2 ? discount.Value : (decimal?)null,
            startDate = start.Value.Date, endDate = end.Value.Date, status = status.SelectedItem?.ToString()
        };
        var result = existing is JsonElement ex
            ? await SendAsync(HttpMethod.Put, Prefix + $"promotions/{Int(ex, "promotionId")}", payload)
            : await SendAsync(HttpMethod.Post, Prefix + "promotions", payload);
        if (Report(result)) await LoadAsync();
    }

    private async Task SetStatusAsync(string status)
    {
        if (Selected() is not JsonElement p) { Info("Select a promotion first."); return; }
        if (Report(await SendAsync(HttpMethod.Post, Prefix + $"promotions/{Int(p, "promotionId")}/status", new { status }))) await LoadAsync();
    }

    private async Task LoadRetentionAsync(string which)
    {
        if (retentionGrid is null || retentionState is null || retentionTitle is null) return;
        segment = which;
        SetState(retentionState, "Loading customers…");
        using var response = await ApiClient.Http.GetAsync(Prefix + $"retention/candidates?segment={which}");
        if (!response.IsSuccessStatusCode) { SetState(retentionState, "Retention list unavailable (HTTP " + (int)response.StatusCode + ").", true); return; }
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        retentionTitle.Text = which == "Repeat"
            ? $"Retention: repeat clients ({Int(root, "minOrders")}+ completed orders)"
            : $"Retention: lapsed customers (no order in {Int(root, "lapsedDays")} days)";
        var table = Table("ID", "Customer", "Phone", "Email", "Orders", "Last order", "Total spent", "Open outreach");
        foreach (var c in root.GetProperty("customers").EnumerateArray())
            table.Rows.Add(Int(c, "customerId"), Str(c, "customerName"), Str(c, "phoneNumber"), Str(c, "emailAddress"), Int(c, "orders"),
                LocalTime(c, "lastOrderDate", "MMM d, yyyy"), "₱" + Dec(c, "totalSpent").ToString("N2"), Bool(c, "openRetentionFollowUp") ? "Yes" : "");
        Bind(retentionGrid, table, null);
        retentionGrid.ClearSelection();
        SetState(retentionState, table.Rows.Count == 0 ? "No customers in this segment." : null);
    }

    private async Task CreateOutreachAsync()
    {
        if (retentionGrid is null) return;
        var ids = retentionGrid.SelectedRows.Cast<DataGridViewRow>().Select(r => int.TryParse(r.Cells["ID"].Value?.ToString(), out var id) ? id : 0)
            .Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) { Info("Select one or more customers in the retention list (Ctrl+click for several)."); return; }
        var members = await MembersAsync();
        var activePromotions = promotions.Where(p => Str(p, "status") == "Active")
            .Select(p => new Choice(Int(p, "promotionId"), $"{Str(p, "promotionCode")}  •  {TypeLabel(Str(p, "promotionType"))}")).ToList();
        var promoChoices = new List<object> { new Choice(0, "(no promotion: general check-in)") };
        promoChoices.AddRange(activePromotions);
        var promotion = Combo(promoChoices, activePromotions.FirstOrDefault(c => c.Label.Contains("repeat client")));
        var assignee = Combo(members, members.FirstOrDefault(m => m.Role == "Staff"));
        var due = DatePicker(DateTime.Now.Date.AddDays(2).AddHours(10), withTime: true);
        var subject = new TextBox { MaxLength = 200, PlaceholderText = "Leave blank to use the promotion name" };
        var info = new Label { Text = $"{ids.Length} customer(s) selected. Customers with open outreach for the same promotion are skipped.", AutoSize = true, ForeColor = CrmTheme.Muted };
        if (!ShowEditor(this, "Create Retention Outreach", () => assignee.SelectedItem is null ? "Choose who will contact the customers." : null,
                ("Customers", info), ("Promotion", promotion), ("Assign to", assignee), ("Due", due), ("Subject", subject))) return;
        var result = await SendAsync(HttpMethod.Post, Prefix + "retention/campaigns", new
        {
            customerIds = ids, assignedToUserId = (assignee.SelectedItem as MemberChoice)?.UserId, dueAt = due.Value.ToUniversalTime(),
            promotionId = promotion.SelectedItem is Choice { Id: > 0 } c ? c.Id : (int?)null,
            subject = subject.Text.Trim()
        });
        if (Report(result)) await LoadAsync();
    }
}
