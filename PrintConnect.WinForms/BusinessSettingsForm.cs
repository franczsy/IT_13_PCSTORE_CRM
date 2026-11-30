using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using static PrintConnect.WinForms.Phase8Ui;

namespace PrintConnect.WinForms;

// Phase 9 (Admin): "Manage Business Settings" / "Store Settings and Data Privacy", plus acceptance of the
// platform terms and conditions on behalf of the company. Values are validated by the API.
internal sealed class BusinessSettingsForm : CrmPage
{
    private readonly DataGridView grid;
    private readonly Label state;
    private readonly Label termsStatus = new() { AutoSize = true, ForeColor = CrmTheme.Text, BackColor = Color.Transparent, Font = new Font("Segoe UI", 10.5f), Dock = DockStyle.Top, Padding = new Padding(0, 4, 0, 8) };
    private readonly Button editButton, termsButton;
    private JsonElement[] settings = [];
    private JsonElement? terms;

    public BusinessSettingsForm() : base("Business Settings", "Store details, privacy notice, retention rules and Staff customer access for your company.")
    {
        editButton = AddButton("Edit Setting…", true, IsAdmin, EditAsync);
        termsButton = AddButton("Review Terms & Conditions…", false, IsAdmin, ReviewTermsAsync);
        AddButton("↻  Refresh", false, true, LoadAsync);
        var card = GridCard(this, "Settings");
        (grid, state) = (card.Grid, card.State);
        grid.CellDoubleClick += async (_, e) => { if (e.RowIndex >= 0 && IsAdmin) await RunAsync(EditAsync); };
        var termsCard = new RoundedCard { Dock = DockStyle.Bottom, Height = S(110), Padding = new Padding(S(16), S(12), S(12), S(10)), Margin = new Padding(0, S(8), 0, 0) };
        termsCard.Controls.Add(termsStatus);
        termsCard.Controls.Add(new Label { Text = "Platform terms and conditions", AutoSize = true, ForeColor = CrmTheme.Text, BackColor = Color.Transparent, Font = new Font("Segoe UI", 13, FontStyle.Bold), Dock = DockStyle.Top });
        content.Controls.Add(card.Card);
        content.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = S(10), BackColor = CrmTheme.Background });
        content.Controls.Add(termsCard);
    }

    protected override async Task LoadAsync()
    {
        SetState(state, "Loading settings…");
        settings = await GetArrayAsync(Prefix + "settings");
        var table = Table("Setting", "Value", "Description", "Last changed by", "Key");   // hidden key column last
        foreach (var s in settings)
        {
            var value = Str(s, "value");
            table.Rows.Add(Str(s, "label"), value.Length > 80 ? value[..80] + "…" : value.Length == 0 ? "(not set)" : value,
                Str(s, "description"), Str(s, "updatedByName").Length > 0 ? $"{Str(s, "updatedByName")}, {LocalTime(s, "updatedAt", "MMM d, yyyy")}" : "default",
                Str(s, "key"));
        }
        Bind(grid, table, SelectedKey(grid, "Key"), "Key", hideId: true);
        SetState(state, null);
        await LoadTermsAsync();
        Info("Settings apply to your company only. Secrets and connection details are never stored here.");
    }

    private async Task LoadTermsAsync()
    {
        terms = null;
        using var response = await ApiClient.Http.GetAsync(Prefix + "terms/current");
        if (!response.IsSuccessStatusCode) { termsStatus.Text = "Terms status unavailable (HTTP " + (int)response.StatusCode + ")."; return; }
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement.Clone();
        if (!Bool(root, "published")) { termsStatus.Text = "The platform has not published terms and conditions yet."; termsStatus.ForeColor = CrmTheme.Muted; return; }
        terms = root;
        var accepted = Bool(root, "accepted");
        termsStatus.Text = $"Version {Str(root, "versionLabel")}: {Str(root, "title")}\n" + (accepted
            ? $"✓  Accepted by {Str(root, "acceptedByName")} on {LocalTime(root, "acceptedAt")}."
            : "●  Not yet accepted for your company. Review and accept it.");
        termsStatus.ForeColor = accepted ? CrmTheme.Success : CrmTheme.Warning;
    }

    private async Task EditAsync()
    {
        if (Find(settings, "key", SelectedKey(grid, "Key")) is not JsonElement s) { Info("Select a setting first."); return; }
        var key = Str(s, "key");
        Control input = key switch
        {
            "StaffCustomerAccess" => Combo(new[] { new Option("AssignedOnly", "AssignedOnly: Staff see only assigned customers (recommended)"),
                                                    new Option("AllCustomers", "AllCustomers: transition mode, Staff see every customer") }),
            "PrivacyNotice" => MultiLine(Str(s, "value"), 2000, 140),
            _ => new TextBox { Text = Str(s, "value"), MaxLength = 300 }
        };
        if (input is ComboBox combo) combo.SelectedIndex = Str(s, "value") == "AllCustomers" ? 1 : 0;
        var help = new Label { Text = Str(s, "description"), AutoSize = true, ForeColor = CrmTheme.Muted };
        if (!ShowEditor(this, Str(s, "label"), () => null, ("About", help), ("Value", input))) return;
        var value = input is ComboBox c ? (c.SelectedItem as Option)?.Value : input.Text.Trim();
        var result = await SendAsync(HttpMethod.Put, Prefix + "settings", new { values = new Dictionary<string, string?> { [key] = value } });
        if (Report(result)) await LoadAsync();
    }

    private async Task ReviewTermsAsync()
    {
        await LoadTermsAsync();
        if (terms is not JsonElement t) { Info("No terms and conditions are published yet."); return; }
        var text = new TextBox { Text = Str(t, "content"), Multiline = true, ReadOnly = true, Height = S(260), ScrollBars = ScrollBars.Vertical };
        var accepted = Bool(t, "accepted");
        var note = new Label { AutoSize = true, ForeColor = accepted ? CrmTheme.Success : CrmTheme.Warning,
            Text = accepted ? "Already accepted for your company." : "Press Save to accept these terms on behalf of your company." };
        if (!ShowEditor(this, $"Terms {Str(t, "versionLabel")}: {Str(t, "title")}", () => null, ("Terms", text), ("Acceptance", note)) || accepted) return;
        if (Report(await SendAsync(HttpMethod.Post, Prefix + $"terms/{Int(t, "termsVersionId")}/accept"))) await LoadTermsAsync();
    }
}
