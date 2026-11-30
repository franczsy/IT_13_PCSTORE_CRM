using System;
using System.Drawing;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PrintConnect.WinForms;

// Phase 8C: shared building blocks for the new pages (Branches, Stock Transfers), using the existing
// CrmTheme colours, RoundedCard and DarkScrollBar so they match the modern dark UI.
internal static class Phase8Ui
{
    internal sealed record ApiResult(bool Ok, int Status, string Body)
    {
        public string Message => ApiMessage(Body) ?? (Body.Length > 0 ? Body : $"HTTP {Status}");
    }

    internal static async Task<ApiResult> SendAsync(HttpMethod method, string url, object? payload = null)
    {
        using var req = new HttpRequestMessage(method, url);
        if (payload != null) req.Content = JsonContent.Create(payload);
        using var resp = await ApiClient.Http.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        var status = (int)resp.StatusCode;
        // Phase 9: keep the API's specific 403 reason (e.g. "customer not assigned to you") when it gives one.
        if (status == 403 && string.IsNullOrWhiteSpace(ApiMessage(body)))
            body = "{\"message\":\"Your role does not allow this action. Ask a Manager or Admin.\"}";
        return new ApiResult(resp.IsSuccessStatusCode, status, body);
    }

    internal static async Task<JsonElement[]> GetArrayAsync(string url)
    {
        using var resp = await ApiClient.Http.GetAsync(url);
        if ((int)resp.StatusCode == 403) throw new UnauthorizedAccessException("Your role does not allow viewing this information.");
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException(await ApiClient.DescribeFailureAsync(resp));   // Phase 9
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var list = new System.Collections.Generic.List<JsonElement>();
        foreach (var e in doc.RootElement.EnumerateArray()) list.Add(e.Clone());
        return list.ToArray();
    }

    internal static string? ApiMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        }
        catch (JsonException) { return string.IsNullOrWhiteSpace(body) ? null : body.Trim('"'); }
    }

    internal static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    internal static decimal Dec(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : 0m;
    internal static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";
    internal static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    internal static bool IsAdmin => string.Equals(ApiClient.TenantRole, "Admin", StringComparison.OrdinalIgnoreCase);
    internal static bool IsManagerOrAdmin => IsAdmin || string.Equals(ApiClient.TenantRole, "Manager", StringComparison.OrdinalIgnoreCase);

    internal static Panel PageHeader(Control owner, string title, string subtitle)
    {
        int S(int v) => CrmTheme.Px(owner, v);
        var header = new Panel { Dock = DockStyle.Top, Height = S(76), BackColor = CrmTheme.Background };
        header.Controls.Add(new Label { Text = title, UseMnemonic = false, AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 22, FontStyle.Bold), Location = new Point(0, 0) });
        // Phase 10: the subtitle follows the header width and ends with "…" (full text in the tooltip) instead of being cut mid-word.
        var sub = new Label
        {
            Text = subtitle, AutoSize = false, AutoEllipsis = true, UseMnemonic = false, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 10),
            Location = new Point(S(3), S(46)), Size = new Size(Math.Max(10, header.Width - S(3)), S(24)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
        };
        new ToolTip().SetToolTip(sub, subtitle);
        header.Controls.Add(sub);
        return header;
    }

    internal static Label Caption(Control owner, string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = CrmTheme.Muted,
        Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Margin = new Padding(0, CrmTheme.Px(owner, 12), 0, CrmTheme.Px(owner, 5))
    };

    internal static Label SectionTitle(string text) => new()
    {
        Text = text, AutoSize = true, ForeColor = CrmTheme.Text, BackColor = Color.Transparent,
        Font = new Font("Segoe UI", 14, FontStyle.Bold), Dock = DockStyle.Top
    };

    // A rounded card containing a dark grid with the custom scrollbar and an empty-state overlay.
    internal static (RoundedCard Card, DataGridView Grid, Label State) GridCard(Control owner, string title)
    {
        int S(int v) => CrmTheme.Px(owner, v);
        var card = new RoundedCard { Dock = DockStyle.Fill, Padding = new Padding(S(16), S(12), S(12), S(10)) };
        var grid = new DataGridView { Dock = DockStyle.Fill };
        CrmTheme.ModernGrid(grid);
        var host = new Panel { Dock = DockStyle.Fill, BackColor = CrmTheme.Panel };
        var bar = DarkScrollBar.AttachTo(grid);
        bar.Width = S(12);
        var state = CrmTheme.EmptyState("");
        host.Controls.Add(grid);
        host.Controls.Add(state);
        host.Controls.Add(bar);
        state.BringToFront();
        var heading = new Panel { Dock = DockStyle.Top, Height = S(36), BackColor = CrmTheme.Panel };
        heading.Controls.Add(new Label { Text = title, UseMnemonic = false, AutoSize = true, ForeColor = CrmTheme.Text, BackColor = Color.Transparent, Font = new Font("Segoe UI", 13, FontStyle.Bold), Location = new Point(0, 0), Name = "title" });
        card.Controls.Add(host);
        card.Controls.Add(heading);
        return (card, grid, state);
    }

    internal static void SetState(Label state, string? text, bool error = false)
    {
        state.Text = text ?? "";
        state.ForeColor = error ? CrmTheme.Warning : CrmTheme.Muted;
        state.Visible = !string.IsNullOrEmpty(text);
        if (state.Visible) state.BringToFront();
    }

    // Paints Active/Inactive (or any status) pills with explicit colours.
    internal static void StatusPills(DataGridView grid, string column, Func<string, Color> color)
    {
        grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && grid.Columns[e.ColumnIndex].Name == column)
                CrmTheme.PaintStatusPill(e, color(e.FormattedValue?.ToString() ?? ""));
        };
    }

    internal static void StyleCombo(ComboBox combo, string placeholder = "Select…")
    {
        CrmTheme.StyleDropDown(combo, placeholder);
        combo.Dock = DockStyle.Top;
        combo.Margin = Padding.Empty;
    }

    internal static void StyleNumber(NumericUpDown number)
    {
        CrmTheme.InputStyle(number);
        number.BorderStyle = BorderStyle.FixedSingle;
        number.Dock = DockStyle.Top;
        number.Margin = Padding.Empty;
    }

    // Themed modal editor. 'validate' returns an error message or null when acceptable.
    internal static bool ShowEditor(IWin32Window owner, string title, Func<string?> validate, params (string Label, Control Input)[] fields)
    {
        using var form = new Form { Text = title };
        CrmTheme.DialogStyle(form);
        int S(int v) => CrmTheme.Px(form, v);
        int width = S(400);
        var layout = new TableLayoutPanel
        {
            ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(S(24), S(18), S(24), S(18)), BackColor = CrmTheme.Panel
        };
        layout.Controls.Add(new Label { Text = title, UseMnemonic = false, AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 15, FontStyle.Bold), Margin = new Padding(0, 0, 0, S(6)) });
        foreach (var (label, input) in fields)
        {
            layout.Controls.Add(new Label { Text = label.ToUpperInvariant(), AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Margin = new Padding(0, S(12), 0, S(5)) });
            if (input is Label info)
            {
                info.BackColor = CrmTheme.Panel; info.Margin = Padding.Empty; info.MaximumSize = new Size(width, 0);
                layout.Controls.Add(info);
                continue;
            }
            input.BackColor = CrmTheme.Input; input.ForeColor = CrmTheme.Text; input.Font = new Font("Segoe UI", 11);
            input.Width = width; input.Margin = Padding.Empty; input.Dock = DockStyle.None;
            if (input is TextBox t) t.BorderStyle = BorderStyle.FixedSingle;
            if (input is NumericUpDown n) n.BorderStyle = BorderStyle.FixedSingle;
            layout.Controls.Add(input);
        }
        var error = new Label { AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = CrmTheme.Danger, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Margin = new Padding(0, S(12), 0, 0), Visible = false };
        layout.Controls.Add(error);
        var save = CrmTheme.Button("Save", true);
        var cancel = CrmTheme.Button("Cancel");
        cancel.DialogResult = DialogResult.Cancel;
        save.Click += (_, _) =>
        {
            var problem = validate();
            if (problem == null) { form.DialogResult = DialogResult.OK; return; }
            error.Text = "⚠  " + problem; error.Visible = true;
        };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Width = width, Margin = new Padding(0, S(18), 0, 0), BackColor = CrmTheme.Panel };
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        layout.Controls.Add(buttons);
        form.Controls.Add(layout);
        form.AcceptButton = save; form.CancelButton = cancel;
        form.AutoSize = true; form.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    internal sealed record Choice(int Id, string Label, decimal Value = 0m)
    {
        public override string ToString() => Label;
    }
}
