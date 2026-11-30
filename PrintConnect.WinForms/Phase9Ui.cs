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

// Phase 9: shared layout for the CRM workflow pages (Leads & Follow-ups, Promotions, Team, Business Settings).
// Same look as the Phase 8 pages: page header, wrapping toolbar, rounded grid cards, status line.
// Buttons are role hints only; the API enforces every rule.
internal abstract class CrmPage : Form
{
    protected readonly Label message = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Dock = DockStyle.Bottom, Padding = new Padding(0, 6, 0, 0) };
    protected readonly FlowLayoutPanel toolbar;
    protected readonly Panel content = new() { Dock = DockStyle.Fill, BackColor = CrmTheme.Background };
    private bool busy;

    protected static string Prefix => $"tenant/{ApiClient.CompanyId}/";
    protected int S(int v) => CrmTheme.Px(this, v);

    protected CrmPage(string title, string subtitle)
    {
        Text = "PC Store CRM | " + title;
        BackColor = CrmTheme.Background;
        Font = new Font("Segoe UI", 10);
        Size = new Size(1170, 760);
        var outer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(24), S(16), S(24), S(16)), BackColor = CrmTheme.Background };
        toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, BackColor = CrmTheme.Background, Padding = new Padding(0, 0, 0, S(6)) };
        outer.Controls.Add(content);
        outer.Controls.Add(message);
        outer.Controls.Add(toolbar);
        outer.Controls.Add(PageHeader(this, title, subtitle));
        Controls.Add(outer);
        Shown += async (_, _) => await RunAsync(LoadAsync);
    }

    protected abstract Task LoadAsync();

    protected Button AddButton(string text, bool primary, bool allowed, Func<Task> action)
    {
        var button = CrmTheme.Button(text, primary);
        button.UseMnemonic = false;      // "&" is literal text ("Terms & Conditions")
        button.Enabled = allowed;
        button.Visible = allowed;        // actions the role can never use are hidden, not shown as a misleading button
        button.Click += async (_, _) => await RunAsync(action);
        toolbar.Controls.Add(button);
        return button;
    }

    protected void Info(string text, bool error = false)
    {
        message.Text = text;
        message.ForeColor = error ? CrmTheme.Danger : CrmTheme.Muted;
    }

    // One action at a time; failures are shown in the status line instead of crashing the page.
    protected async Task RunAsync(Func<Task> action)
    {
        if (busy || IsDisposed) return;
        busy = true;
        try { await action(); }
        catch (Exception ex) when (!IsDisposed) { Info("⚠  " + ApiClient.Describe(ex), true); }
        finally { busy = false; }
    }

    // Shows the API result; returns true when it succeeded.
    protected bool Report(ApiResult result)
    {
        if (result.Ok) { Info("✓  " + result.Message); return true; }
        Info("⚠  " + result.Message, true);
        MessageBox.Show(this, result.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    protected static DataTable Table(params string[] columns)
    {
        var table = new DataTable();
        foreach (var c in columns) table.Columns.Add(c);
        return table;
    }

    // Binds, optionally hides the ID column, and keeps the previously selected row (by ID) selected,
    // falling back to the first row so a current row always exists after a reload.
    protected static void Bind(DataGridView grid, DataTable table, string? keepId, string idColumn = "ID", bool hideId = false)
    {
        grid.DataSource = table;
        if (grid.Columns.Contains(idColumn))
        {
            if (hideId) grid.Columns[idColumn]!.Visible = false;
            else grid.Columns[idColumn]!.FillWeight = 30;
        }
        var target = keepId is null ? null
            : grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Cells[idColumn].Value?.ToString() == keepId);
        target ??= grid.Rows.Count > 0 ? grid.Rows[0] : null;
        var cell = target?.Cells.Cast<DataGridViewCell>().FirstOrDefault(c => c.Visible);
        if (cell is not null) grid.CurrentCell = cell;
    }

    protected static string? SelectedKey(DataGridView grid, string idColumn = "ID") => grid.CurrentRow?.Cells[idColumn].Value?.ToString();

    protected static JsonElement? Find(IEnumerable<JsonElement> rows, string property, string? key)
    {
        if (key is null) return null;
        foreach (var row in rows) if (Str(row, property) == key) return row;
        return null;
    }

    protected static string LocalTime(JsonElement e, string name, string format = "MMM d, yyyy h:mm tt") =>
        DateTime.TryParse(Str(e, name), null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var utc)
            ? DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime().ToString(format) : "";

    protected static ComboBox Combo(IEnumerable<object> items, object? selected = null)
    {
        var combo = new ComboBox();
        CrmTheme.StyleDropDown(combo);
        combo.Items.AddRange(items.ToArray());
        if (selected is not null) combo.SelectedItem = selected;
        if (combo.SelectedIndex < 0 && combo.Items.Count > 0) combo.SelectedIndex = 0;
        return combo;
    }

    protected static TextBox MultiLine(string text = "", int maxLength = 1000, int height = 80) =>
        new() { Text = text, Multiline = true, Height = height, MaxLength = maxLength, ScrollBars = ScrollBars.Vertical };

    protected static DateTimePicker DatePicker(DateTime value, bool withTime)
    {
        var picker = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = withTime ? "MMM d, yyyy  h:mm tt" : "MMM d, yyyy" };
        picker.Value = value < picker.MinDate ? DateTime.Now : value;
        return picker;
    }

    // Active company members (Manager/Admin only; GET team). Used for assignee pickers.
    protected static async Task<List<MemberChoice>> MembersAsync()
    {
        var rows = await GetArrayAsync(Prefix + "team");
        return rows.Where(r => Bool(r, "isActive") && Str(r, "role").Length > 0)
            .Select(r => new MemberChoice(Str(r, "userId"), Str(r, "displayName"), Str(r, "role")))
            .OrderBy(m => m.Name).ToList();
    }

    // Customers the caller may see (Staff: authorized customers only).
    protected static async Task<List<Choice>> CustomersAsync() =>
        (await GetArrayAsync(Prefix + "customers"))
            .Select(c => new Choice(Int(c, "customerId"), $"{Str(c, "customerName")}  •  ID {Int(c, "customerId")}"))
            .OrderBy(c => c.Label).ToList();

    internal sealed record MemberChoice(string UserId, string Name, string Role)
    {
        public override string ToString() => UserId.Length == 0 ? Name : $"{Name}  •  {Role}";
    }

    internal sealed record Option(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    protected static readonly MemberChoice Unassigned = new("", "(unassigned)", "—");
    protected static readonly Choice NoCustomer = new(0, "(no linked customer)");
}
