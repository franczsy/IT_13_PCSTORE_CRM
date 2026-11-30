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

// Phase 9: Leads, sales pipeline and follow-ups.
//   Manager/Admin: create, edit and assign leads and follow-ups; see everyone's work ("Mine only" filters it).
//   Staff: see and update only the leads and follow-ups assigned to them; schedule follow-ups for themselves.
internal sealed class LeadsForm : CrmPage
{
    private static readonly string[] Stages = ["New", "Contacted", "Qualified", "Proposal", "Won", "Lost"];
    private static readonly string[] Sources = ["Walk-in", "Facebook", "Phone call", "Website", "Customer inquiry", "Referral"];
    private readonly DataGridView leadGrid, followUpGrid;
    private readonly Label leadState, followUpState;
    private readonly CheckBox mineOnly = new() { Text = "Mine only", AutoSize = true, ForeColor = CrmTheme.Text, Margin = new Padding(12, 14, 8, 0) };
    private readonly Button newLeadButton, editLeadButton, stageButton, newFollowUpButton, progressButton, editFollowUpButton;
    private JsonElement[] leads = [], followUps = [];

    public LeadsForm() : base("Leads & Follow-ups", IsManagerOrAdmin
        ? "Create and assign leads and follow-ups, and track the sales pipeline."
        : "Your assigned leads and follow-ups. Update their progress as you work with customers.")
    {
        newLeadButton = AddButton("+  New Lead", true, IsManagerOrAdmin, () => EditLeadAsync(null));
        editLeadButton = AddButton("Edit / Assign Lead", false, IsManagerOrAdmin, () => SelectedLead() is JsonElement l ? EditLeadAsync(l) : Hint("Select a lead first."));
        stageButton = AddButton("Update Stage", false, true, UpdateStageAsync);
        newFollowUpButton = AddButton("+  Schedule Follow-up", true, true, ScheduleFollowUpAsync);
        progressButton = AddButton("Complete / Reschedule", false, true, ProgressFollowUpAsync);
        editFollowUpButton = AddButton("Edit / Reassign Follow-up", false, IsManagerOrAdmin, EditFollowUpAsync);
        AddButton("↻  Refresh", false, true, LoadAsync);
        if (IsManagerOrAdmin) toolbar.Controls.Add(mineOnly);
        mineOnly.CheckedChanged += async (_, _) => await RunAsync(LoadAsync);

        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = CrmTheme.Background };
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var top = GridCard(this, IsManagerOrAdmin ? "Leads & sales pipeline" : "My assigned leads");
        var bottom = GridCard(this, IsManagerOrAdmin ? "Follow-ups" : "My assigned follow-ups");
        (leadGrid, leadState, followUpGrid, followUpState) = (top.Grid, top.State, bottom.Grid, bottom.State);
        top.Card.Margin = new Padding(0, 0, 0, S(8));
        bottom.Card.Margin = new Padding(0, S(8), 0, 0);
        split.Controls.Add(top.Card, 0, 0);
        split.Controls.Add(bottom.Card, 0, 1);
        content.Controls.Add(split);
        StatusPills(leadGrid, "Stage", s => s switch { "Won" => CrmTheme.Success, "Lost" => CrmTheme.Danger, "New" => CrmTheme.Secondary, _ => CrmTheme.Warning });
        StatusPills(followUpGrid, "Status", s => s switch { "Completed" => CrmTheme.Success, "Cancelled" => CrmTheme.Muted, "Overdue" => CrmTheme.Danger, _ => CrmTheme.Warning });
    }

    private Task Hint(string text) { Info(text); return Task.CompletedTask; }

    private JsonElement? SelectedLead() => Find(leads, "leadId", SelectedKey(leadGrid));
    private JsonElement? SelectedFollowUp() => Find(followUps, "followUpId", SelectedKey(followUpGrid));

    protected override async Task LoadAsync()
    {
        var mine = mineOnly.Checked ? "?mine=true" : "";
        SetState(leadState, "Loading leads…");
        SetState(followUpState, "Loading follow-ups…");
        leads = await GetArrayAsync(Prefix + "leads" + mine);
        followUps = await GetArrayAsync(Prefix + "follow-ups" + mine);

        var leadTable = Table("ID", "Contact", "Interest", "Stage", "Est. value", "Assigned to", "Customer", "Source", "Open follow-ups", "Updated");
        foreach (var l in leads)
            leadTable.Rows.Add(Int(l, "leadId"), Str(l, "contactName"), Str(l, "interest"), Str(l, "stage"),
                Str(l, "estimatedValue").Length > 0 ? "₱" + Dec(l, "estimatedValue").ToString("N0") : "", Str(l, "assignedToName"),
                Str(l, "customerName"), Str(l, "source"), Int(l, "openFollowUps"),
                LocalTime(l, Str(l, "updatedAt").Length > 0 ? "updatedAt" : "createdAt", "MMM d, yyyy"));
        Bind(leadGrid, leadTable, SelectedKey(leadGrid));
        SetState(leadState, leads.Length == 0 ? (IsManagerOrAdmin ? "No leads yet. Use + New Lead to add one." : "No leads are assigned to you.") : null);

        var followTable = Table("ID", "Due", "Subject", "Status", "Type", "Customer / lead", "Assigned to", "Promotion", "Outcome");
        foreach (var f in followUps)
            followTable.Rows.Add(Int(f, "followUpId"), LocalTime(f, "dueAt"), Str(f, "subject"),
                Bool(f, "overdue") ? "Overdue" : Str(f, "status"), Str(f, "followUpType"),
                Str(f, "customerName").Length > 0 ? Str(f, "customerName") : Str(f, "leadContact"),
                Str(f, "assignedToName"), Str(f, "promotionCode"), Str(f, "outcome"));
        Bind(followUpGrid, followTable, SelectedKey(followUpGrid));
        SetState(followUpState, followUps.Length == 0 ? "No follow-ups to show." : null);
        Info($"{leads.Length} lead(s), {followUps.Count(f => Str(f, "status") == "Open")} open follow-up(s). Your role: {ApiClient.TenantRole}.");
    }

    private async Task EditLeadAsync(JsonElement? existing)
    {
        var members = await MembersAsync();
        var customers = await CustomersAsync();
        string V(string name) => existing is JsonElement e ? Str(e, name) : "";
        var contact = new TextBox { Text = V("contactName"), MaxLength = 150, PlaceholderText = "Leave blank to use the customer's name" };
        var email = new TextBox { Text = V("emailAddress"), MaxLength = 150 };
        var phone = new TextBox { Text = V("phoneNumber"), MaxLength = 50 };
        var currentSource = V("source").Length > 0 ? V("source") : "Walk-in";
        var sourceOptions = Sources.Contains(currentSource) ? Sources : Sources.Append(currentSource).ToArray();
        var source = Combo(sourceOptions, currentSource);
        var interest = new TextBox { Text = V("interest"), MaxLength = 300, PlaceholderText = "e.g. Gaming PC build under ₱60,000" };
        var value = new NumericUpDown { Maximum = 100_000_000, DecimalPlaces = 2, ThousandsSeparator = true, Value = existing is JsonElement ev ? Dec(ev, "estimatedValue") : 0 };
        var customerChoices = new List<object> { NoCustomer }; customerChoices.AddRange(customers);
        var customer = Combo(customerChoices, customers.FirstOrDefault(c => c.Id.ToString() == V("customerId")) ?? (object)NoCustomer);
        var memberChoices = new List<object> { Unassigned }; memberChoices.AddRange(members);
        var assignee = Combo(memberChoices, members.FirstOrDefault(m => m.UserId == V("assignedToUserId")) ?? (object)Unassigned);
        var stage = Combo(Stages, V("stage") is { Length: > 0 } st ? st : "New");
        var notes = MultiLine(V("notes"));
        string? Validate() => interest.Text.Trim().Length == 0 ? "Describe what the customer is interested in." :
            contact.Text.Trim().Length == 0 && Equals(customer.SelectedItem, NoCustomer) ? "Enter a contact name or link a customer." : null;
        if (!ShowEditor(this, existing is null ? "New Lead" : "Edit / Assign Lead", Validate,
                ("Contact name", contact), ("Email", email), ("Phone", phone), ("Linked customer", customer), ("Source", source),
                ("Interest", interest), ("Estimated value (PHP)", value), ("Stage", stage), ("Assigned to", assignee), ("Notes", notes))) return;
        var payload = new
        {
            contactName = contact.Text.Trim(), emailAddress = email.Text.Trim(), phoneNumber = phone.Text.Trim(),
            source = source.SelectedItem?.ToString(), interest = interest.Text.Trim(),
            estimatedValue = value.Value > 0 ? value.Value : (decimal?)null, notes = notes.Text.Trim(),
            customerId = customer.SelectedItem is Choice { Id: > 0 } c ? c.Id : (int?)null,
            assignedToUserId = assignee.SelectedItem is MemberChoice { UserId.Length: > 0 } m ? m.UserId : null,
            stage = stage.SelectedItem?.ToString()
        };
        var result = existing is JsonElement ex
            ? await SendAsync(HttpMethod.Put, Prefix + $"leads/{Int(ex, "leadId")}", payload)
            : await SendAsync(HttpMethod.Post, Prefix + "leads", payload);
        if (Report(result)) await LoadAsync();
    }

    private async Task UpdateStageAsync()
    {
        if (SelectedLead() is not JsonElement lead) { Info("Select a lead first."); return; }
        var stage = Combo(Stages, Str(lead, "stage"));
        var value = new NumericUpDown { Maximum = 100_000_000, DecimalPlaces = 2, ThousandsSeparator = true, Value = Dec(lead, "estimatedValue") };
        var notes = MultiLine(Str(lead, "notes"));
        if (!ShowEditor(this, $"Update lead: {Str(lead, "contactName")}", () => null,
                ("Stage", stage), ("Estimated value (PHP)", value), ("Notes", notes))) return;
        var result = await SendAsync(HttpMethod.Post, Prefix + $"leads/{Int(lead, "leadId")}/progress",
            new { stage = stage.SelectedItem?.ToString(), estimatedValue = value.Value > 0 ? value.Value : (decimal?)null, notes = notes.Text.Trim() });
        if (Report(result)) await LoadAsync();
    }

    private async Task ScheduleFollowUpAsync()
    {
        var customers = await CustomersAsync();
        var members = IsManagerOrAdmin ? await MembersAsync() : [];
        var subject = new TextBox { MaxLength = 200, PlaceholderText = "e.g. Call about RTX 4060 availability" };
        var due = DatePicker(DateTime.Now.Date.AddDays(1).AddHours(10), withTime: true);
        var leadChoices = new List<object> { new Choice(0, "(no linked lead)") };
        leadChoices.AddRange(leads.Where(l => Str(l, "stage") is not ("Won" or "Lost"))
            .Select(l => new Choice(Int(l, "leadId"), $"#{Int(l, "leadId")}  {Str(l, "contactName")}  •  {Str(l, "interest")}")));
        var selectedLead = SelectedLead() is JsonElement sl ? leadChoices.OfType<Choice>().FirstOrDefault(c => c.Id == Int(sl, "leadId")) : null;
        var lead = Combo(leadChoices, selectedLead);
        var customerChoices = new List<object> { NoCustomer }; customerChoices.AddRange(customers);
        var customer = Combo(customerChoices, NoCustomer);
        var notes = MultiLine();
        var fields = new List<(string, Control)> { ("Subject", subject), ("Due", due), ("Lead", lead), ("Customer", customer) };
        ComboBox? assignee = null;
        if (IsManagerOrAdmin)
        {
            assignee = Combo(members, members.FirstOrDefault(m => m.Role == "Staff"));
            fields.Add(("Assigned to", assignee));
        }
        else fields.Add(("Assigned to", new Label { Text = "You (Staff schedule follow-ups for themselves)", AutoSize = true, ForeColor = CrmTheme.Muted }));
        fields.Add(("Notes", notes));
        if (!ShowEditor(this, "Schedule Follow-up", () => subject.Text.Trim().Length == 0 ? "Enter a subject." : null, fields.ToArray())) return;
        var result = await SendAsync(HttpMethod.Post, Prefix + "follow-ups", new
        {
            subject = subject.Text.Trim(), notes = notes.Text.Trim(), dueAt = due.Value.ToUniversalTime(),
            leadId = lead.SelectedItem is Choice { Id: > 0 } l ? l.Id : (int?)null,
            customerId = customer.SelectedItem is Choice { Id: > 0 } c ? c.Id : (int?)null,
            assignedToUserId = (assignee?.SelectedItem as MemberChoice)?.UserId
        });
        if (Report(result)) await LoadAsync();
    }

    private async Task ProgressFollowUpAsync()
    {
        if (SelectedFollowUp() is not JsonElement f) { Info("Select a follow-up first."); return; }
        var statuses = IsManagerOrAdmin ? new[] { "Completed", "Open", "Cancelled" } : new[] { "Completed", "Open" };
        var status = Combo(statuses, "Completed");
        var outcome = MultiLine(Str(f, "outcome"), 500, 60);
        var due = DatePicker(DateTime.TryParse(Str(f, "dueAt"), out var d) ? d.ToLocalTime() : DateTime.Now, withTime: true);
        var info = new Label { Text = $"{Str(f, "subject")}\nAssigned to {Str(f, "assignedToName")}", AutoSize = true, ForeColor = CrmTheme.Muted };
        string? Validate() => status.SelectedItem?.ToString() == "Completed" && outcome.Text.Trim().Length == 0 ? "Record the outcome before completing." : null;
        if (!ShowEditor(this, "Complete / Reschedule Follow-up", Validate,
                ("Follow-up", info), ("Status", status), ("Outcome", outcome), ("Due (to reschedule keep status Open)", due))) return;
        var result = await SendAsync(HttpMethod.Post, Prefix + $"follow-ups/{Int(f, "followUpId")}/progress", new
        {
            status = status.SelectedItem?.ToString(), outcome = outcome.Text.Trim(),
            dueAt = status.SelectedItem?.ToString() == "Open" ? due.Value.ToUniversalTime() : (DateTime?)null
        });
        if (Report(result)) await LoadAsync();
    }

    private async Task EditFollowUpAsync()
    {
        if (SelectedFollowUp() is not JsonElement f) { Info("Select a follow-up first."); return; }
        var members = await MembersAsync();
        var subject = new TextBox { Text = Str(f, "subject"), MaxLength = 200 };
        var due = DatePicker(DateTime.TryParse(Str(f, "dueAt"), out var d) ? d.ToLocalTime() : DateTime.Now, withTime: true);
        var assignee = Combo(members, members.FirstOrDefault(m => m.UserId == Str(f, "assignedToUserId")));
        var notes = MultiLine(Str(f, "notes"));
        if (!ShowEditor(this, "Edit / Reassign Follow-up", () => subject.Text.Trim().Length == 0 ? "Enter a subject." : null,
                ("Subject", subject), ("Due", due), ("Assigned to", assignee), ("Notes", notes))) return;
        var result = await SendAsync(HttpMethod.Put, Prefix + $"follow-ups/{Int(f, "followUpId")}", new
        {
            subject = subject.Text.Trim(), notes = notes.Text.Trim(), dueAt = due.Value.ToUniversalTime(),
            assignedToUserId = (assignee.SelectedItem as MemberChoice)?.UserId
        });
        if (Report(result)) await LoadAsync();
    }
}
