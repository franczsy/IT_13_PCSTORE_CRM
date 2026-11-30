using System;
using System.Drawing;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PrintConnect.WinForms;

// Phase 10: review one complaint. Everyone sees the full record; any role can move it between
// Open / In Progress / Resolved (existing PUT complaints/{id}/status); Manager/Admin can also correct the
// customer, email, subject and message (PUT complaints/{id}, validated, refused if someone else saved first).
// The API enforces every rule; read-only fields are only a hint.
internal sealed class ComplaintReviewDialog : Form
{
    internal static readonly string[] Statuses = ["Open", "In Progress", "Resolved"];

    private readonly ViewComplaintsForm.InquiryData original;
    private readonly TextBox customer = new() { MaxLength = 100 };
    private readonly TextBox email = new() { MaxLength = 150 };
    private readonly TextBox subject = new() { MaxLength = 200 };
    private readonly TextBox message = new() { MaxLength = 4000, Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
    private readonly ComboBox status = new();
    private readonly Label error = new() { AutoSize = true, Visible = false, UseMnemonic = false };
    private readonly Button save = new() { Text = "Save changes" };
    private readonly Button cancel = new() { Text = "Close", DialogResult = DialogResult.Cancel };

    /// <summary>The complaint as last saved on the server (null if nothing was saved).</summary>
    internal ViewComplaintsForm.InquiryData? Saved { get; private set; }
    internal bool CanEditDetails { get; }

    private int S(int v) => CrmTheme.Px(this, v);

    internal ComplaintReviewDialog(ViewComplaintsForm.InquiryData complaint, bool canEditDetails)
    {
        original = complaint;
        CanEditDetails = canEditDetails;
        Text = $"Complaint #{complaint.ComplaintId}";
        CrmTheme.DialogStyle(this);
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        ClientSize = new Size(S(620), S(640));
        MinimumSize = new Size(S(460), S(520));

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(S(24), S(18), S(24), S(16)), BackColor = CrmTheme.Panel, AutoScroll = true };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        void Span(Control c, int top = 0) { c.Margin = new Padding(0, top, 0, 0); layout.Controls.Add(c); layout.SetColumnSpan(c, 2); }
        void SpanCaption(string text) { var l = Caption(text); layout.Controls.Add(l); layout.SetColumnSpan(l, 2); }   // keeps the caption's own spacing
        Label Caption(string text) => new() { Text = text.ToUpperInvariant(), AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI Semibold", 8.5f), Margin = new Padding(0, S(12), 0, S(4)), UseMnemonic = false };

        // Heading: number, status chip, date filed.
        var heading = new FlowLayoutPanel { AutoSize = true, WrapContents = true, BackColor = CrmTheme.Panel, Margin = Padding.Empty };
        heading.Controls.Add(new Label { Text = $"Complaint #{complaint.ComplaintId}", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 16, FontStyle.Bold), Margin = new Padding(0, 0, S(10), 0) });
        var color = CrmTheme.StatusColor(complaint.Status);
        heading.Controls.Add(new Label
        {
            Text = complaint.Status, AutoSize = true, ForeColor = color, BackColor = CrmTheme.StatusBack(color), Font = new Font("Segoe UI Semibold", 9),
            Padding = new Padding(S(6), S(3), S(6), S(3)), Margin = new Padding(0, S(7), 0, 0), UseMnemonic = false
        });
        Span(heading);
        var filed = complaint.CreatedAt == default ? "Date filed not recorded" : $"Filed {Local(complaint.CreatedAt):MMMM d, yyyy  h:mm tt}";
        var updated = complaint.UpdatedAt is DateTime u ? $"   •   Last updated {Local(u):MMM d, h:mm tt}" + (string.IsNullOrWhiteSpace(complaint.UpdatedByName) ? "" : $" by {complaint.UpdatedByName}") : "";
        Span(new Label { Text = filed + updated, AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f), UseMnemonic = false, MaximumSize = new Size(S(560), 0) }, S(4));

        customer.Text = complaint.CustomerName;
        email.Text = complaint.EmailAddress;
        subject.Text = complaint.Subject;
        message.Text = complaint.Message.Replace("\r\n", "\n").Replace("\n", "\r\n");   // show line breaks
        foreach (var box in new[] { customer, email, subject, message })
        {
            box.BorderStyle = BorderStyle.FixedSingle;
            box.Font = new Font("Segoe UI", 10.5f);
            box.Dock = DockStyle.Fill;
            box.ReadOnly = !canEditDetails;
            box.BackColor = canEditDetails ? CrmTheme.Input : CrmTheme.Background;   // read-only stays readable (navy on light grey)
            box.ForeColor = CrmTheme.Text;
            box.TextChanged += (_, _) => { error.Visible = false; SyncSave(); };
        }
        message.Height = S(170);

        var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoSize = true, BackColor = CrmTheme.Panel, Margin = new Padding(0, 0, S(8), 0) };
        left.Controls.Add(Caption("Customer"));
        left.Controls.Add(customer);
        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoSize = true, BackColor = CrmTheme.Panel, Margin = new Padding(S(8), 0, 0, 0) };
        right.Controls.Add(Caption("Email"));
        right.Controls.Add(email);
        layout.Controls.Add(left);
        layout.Controls.Add(right);
        SpanCaption("Subject");
        Span(subject);
        SpanCaption("Message");
        Span(message);

        CrmTheme.StyleDropDown(status);
        status.Items.AddRange(Statuses);
        status.SelectedItem = Array.Find(Statuses, s => string.Equals(s, complaint.Status, StringComparison.OrdinalIgnoreCase)) ?? "Open";
        status.Width = S(220);
        status.SelectedIndexChanged += (_, _) => { error.Visible = false; SyncSave(); };
        SpanCaption("Status");
        Span(status);
        if (!canEditDetails)
            Span(new Label { Text = "Only a Manager or Admin can edit complaint details. You can update the status.", AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f), MaximumSize = new Size(S(560), 0) }, S(8));

        error.ForeColor = CrmTheme.Danger;
        error.BackColor = CrmTheme.DangerBg;
        error.Padding = new Padding(S(8), S(6), S(8), S(6));
        error.MaximumSize = new Size(S(560), 0);
        Span(error, S(12));

        CrmTheme.StyleButton(save, CrmTheme.ButtonKind.Primary);
        CrmTheme.StyleButton(cancel, CrmTheme.ButtonKind.Secondary);
        save.Size = new Size(S(140), S(40));
        cancel.Size = new Size(S(110), S(40));
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = S(64), Padding = new Padding(S(24), S(12), S(24), S(12)), BackColor = CrmTheme.Background };
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        Controls.Add(layout);
        Controls.Add(buttons);
        ActiveControl = status;   // start on the most common action; no pre-selected text
        AcceptButton = save;
        CancelButton = cancel;
        save.Click += async (_, _) => await SaveAsync();
        SyncSave();
    }

    private static DateTime Local(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();

    internal string SelectedStatus => status.SelectedItem?.ToString() ?? original.Status;

    private static string Normalize(string? text) => (text ?? "").Replace("\r\n", "\n").Trim();

    internal bool DetailsChanged => CanEditDetails && (
        customer.Text.Trim() != original.CustomerName || email.Text.Trim() != original.EmailAddress ||
        subject.Text.Trim() != original.Subject || Normalize(message.Text) != Normalize(original.Message));

    internal bool StatusChanged => !string.Equals(SelectedStatus, original.Status, StringComparison.OrdinalIgnoreCase);

    private void SyncSave() => save.Enabled = DetailsChanged || StatusChanged;

    // Client-side checks mirror the API's; the API remains the authority.
    internal string? ValidateDetails()
    {
        if (!DetailsChanged) return null;
        if (customer.Text.Trim().Length == 0) return "Enter the customer's name.";
        if (subject.Text.Trim().Length == 0) return "Enter a subject.";
        var e = email.Text.Trim();
        if (e.Length > 0 && !System.Net.Mail.MailAddress.TryCreate(e, out _)) return "Enter a valid email address or leave it blank.";
        return null;
    }

    private void ShowError(string text) { error.Text = "⚠  " + text; error.Visible = true; }

    private async Task SaveAsync()
    {
        if (ValidateDetails() is { } problem) { ShowError(problem); return; }
        save.Enabled = cancel.Enabled = false;
        save.Text = "Saving…";
        var prefix = $"tenant/{ApiClient.CompanyId}/complaints/{original.ComplaintId}";
        var current = Saved ?? original;
        try
        {
            if (DetailsChanged)
            {
                using var response = await ApiClient.Http.PutAsJsonAsync(prefix, new
                {
                    customerName = customer.Text.Trim(), emailAddress = email.Text.Trim(), subject = subject.Text.Trim(),
                    message = Normalize(message.Text), expectedUpdatedAt = current.UpdatedAt
                });
                if (!response.IsSuccessStatusCode) { ShowError("Details not saved: " + await ApiClient.DescribeFailureAsync(response)); return; }
                Saved = current = await Read(response) ?? current;
                CopyBack(current);
            }
            if (StatusChanged)
            {
                using var response = await ApiClient.Http.PutAsJsonAsync(prefix + "/status", new { status = SelectedStatus });
                if (!response.IsSuccessStatusCode)
                {
                    ShowError((Saved is null ? "" : "Details were saved, but ") + "the status was not changed: " + await ApiClient.DescribeFailureAsync(response));
                    return;
                }
                Saved = await Read(response) ?? current;
            }
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) { ShowError(ApiClient.Describe(ex)); }
        finally
        {
            if (!IsDisposed && DialogResult != DialogResult.OK) { save.Text = "Save changes"; cancel.Enabled = true; SyncSave(); }
        }
    }

    // After a partial save, compare against what the server now holds.
    private void CopyBack(ViewComplaintsForm.InquiryData saved)
    {
        original.CustomerName = saved.CustomerName; original.EmailAddress = saved.EmailAddress;
        original.Subject = saved.Subject; original.Message = saved.Message; original.UpdatedAt = saved.UpdatedAt; original.UpdatedByName = saved.UpdatedByName;
    }

    private static async Task<ViewComplaintsForm.InquiryData?> Read(HttpResponseMessage response) =>
        JsonSerializer.Deserialize<ViewComplaintsForm.InquiryData>(await response.Content.ReadAsStringAsync(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
}
