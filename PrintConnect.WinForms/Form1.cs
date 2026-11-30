using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Drawing;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PrintConnect.WinForms
{
    public partial class Form1 : Form
    {
        private static readonly HttpClient client = ApiClient.Http;

        // UI-only additions: rounded field wrappers, inline status line, read-only recent-inquiries table.
        private readonly Dictionary<Control, InputField> fieldWrappers = new();
        private readonly Label formMessage = new() { AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), ForeColor = CrmTheme.Muted };
        private readonly DataGridView recentGrid = new() { Dock = DockStyle.Fill };
        private readonly TextBox recentSearch = new() { PlaceholderText = "Search customer, subject, type or status…" };
        private readonly Label recentCount = new() { AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f) };
        private readonly Label recentState = CrmTheme.EmptyState("");
        private List<InquiryRow> recentRows = new();
        private bool recentLoaded;
        private readonly FilterBar recentFilters = new();
        private ComboBox typeFilter = null!;
        private ComboBox statusFilter = null!;
        private DateRangeFilter dateFilter = null!;

        private sealed record InquiryRow(int InquiryId, string Customer, string Subject, string Type, string Rating, string Status, DateTime Date, string Email, string Message);

        // Phase 10: optional 1-5 star rating, shown only for Feedback.
        private readonly StarRating rating = new() { Dock = DockStyle.Top, Margin = new Padding(0, 0, 6, 0) };
        private Label ratingCaption = null!;
        internal static bool IsFeedback(string? type) => string.Equals(type, "Feedback", StringComparison.OrdinalIgnoreCase);

        private int S(int value) => CrmTheme.Px(this, value);

        public Form1()
        {
            InitializeComponent();
            ApplyModernLayout();
        }

        private void ApplyModernLayout()
        {
            SuspendLayout();
            Controls.Clear();
            Text = "PC Store CRM | Customer Inquiries";
            MinimumSize = new Size(960, 680);
            Size = new Size(1090, 730);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = CrmTheme.Background;
            Font = new Font("Segoe UI", 10);

            var outer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(24), S(16), S(24), S(20)), BackColor = CrmTheme.Background };
            var header = new Panel { Dock = DockStyle.Top, Height = S(76) };
            header.Controls.Add(new Label { Text = "Customer Inquiries", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 22, FontStyle.Bold), Location = new Point(0, 0) });
            header.Controls.Add(new Label { Text = "Log product questions, customer feedback, and complaints.", AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 10), Location = new Point(S(3), S(46)) });

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var formCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(0, 0, S(8), 0), Padding = new Padding(S(20), S(16), S(20), S(14)), AutoScroll = true };
            var listCard = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(S(8), 0, 0, 0), Padding = new Padding(S(16), S(14), S(12), S(10)) };
            layout.Controls.Add(formCard, 0, 0);
            layout.Controls.Add(listCard, 1, 0);

            // ---- Entry form: two compact columns, full-width message ----
            var fields = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, BackColor = CrmTheme.Panel, Margin = Padding.Empty };
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            void Span(Control c) { fields.Controls.Add(c); fields.SetColumnSpan(c, 2); }
            Span(new Label { Text = "New Inquiry", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 15, FontStyle.Bold), Margin = Padding.Empty });
            Span(new Label { Text = "Fields marked * are required. Complaints are filed in Complaints Management.", AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9.5f), Margin = new Padding(0, S(2), 0, S(2)) });

            Control Wrap(TextBox box, int height = 40)
            {
                var wrapper = new InputField(box, height) { Dock = DockStyle.Top, Margin = new Padding(0, 0, S(6), 0) };
                fieldWrappers[box] = wrapper;
                return wrapper;
            }
            fields.Controls.Add(Caption("CUSTOMER NAME *"));
            fields.Controls.Add(Caption("EMAIL ADDRESS"));
            textBox1.PlaceholderText = "e.g. Juan Dela Cruz";
            textBox2.PlaceholderText = "name@example.com";
            fields.Controls.Add(Wrap(textBox1));
            fields.Controls.Add(Wrap(textBox2));
            fields.Controls.Add(Caption("SUBJECT *"));
            fields.Controls.Add(Caption("TYPE *"));
            textBox3.PlaceholderText = "Short summary";
            fields.Controls.Add(Wrap(textBox3));
            CrmTheme.StyleDropDown(comboBox1, "Select type…");
            comboBox1.ItemHeight = S(34);   // closed height ≈ the 40px text fields
            comboBox1.Dock = DockStyle.Top;
            comboBox1.Margin = new Padding(0, 0, S(6), 0);
            fields.Controls.Add(comboBox1);

            // Phase 10: optional customer rating (only meaningful for feedback).
            ratingCaption = Caption("CUSTOMER RATING (OPTIONAL)");
            Span(ratingCaption);
            Span(rating);
            void SyncRating()
            {
                bool feedback = IsFeedback(comboBox1.Text);
                ratingCaption.Visible = rating.Visible = feedback;
                if (!feedback) rating.Value = null;
            }
            comboBox1.SelectedIndexChanged += (_, _) => SyncRating();
            SyncRating();

            Span(Caption("MESSAGE *"));
            textBox4.Multiline = true;
            textBox4.AcceptsReturn = true;
            textBox4.ScrollBars = ScrollBars.None;   // shown only when the text is longer than the box
            textBox4.PlaceholderText = "Describe the question or feedback…";
            textBox4.TextChanged += (_, _) => UpdateMessageScroll();
            textBox4.Resize += (_, _) => UpdateMessageScroll();
            Span(Wrap(textBox4, 168));

            button1.Text = "Submit Inquiry";
            StyleButton(button1, true);
            button1.Margin = new Padding(0, S(16), 0, 0);
            var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, FlowDirection = FlowDirection.LeftToRight, Margin = Padding.Empty, BackColor = CrmTheme.Panel };
            actions.Controls.Add(button1);
            Span(actions);
            formMessage.Margin = new Padding(0, S(10), 0, 0);
            Span(formMessage);

            // Quick actions navigate inside the dashboard (see button2_Click / button3_Click).
            var divider = new Panel { Height = 1, Dock = DockStyle.Top, BackColor = CrmTheme.Border, Margin = new Padding(0, S(18), 0, S(12)) };
            Span(divider);
            Span(Caption("QUICK ACTIONS"));
            button3.Text = "⚑  View Complaints";
            button2.Text = "▣  PC Store Sales";
            StyleButton(button3, false);
            StyleButton(button2, false);
            var quick = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = Padding.Empty, BackColor = CrmTheme.Panel };
            quick.Controls.Add(button3);
            quick.Controls.Add(button2);
            Span(quick);
            formCard.Controls.Add(fields);
            formCard.Layout += (_, _) => formMessage.MaximumSize = new Size(Math.Max(S(120), formCard.ClientSize.Width - formCard.Padding.Horizontal), 0);

            // ---- Recent inquiries (read-only) ----
            var listHeader = new Panel { Dock = DockStyle.Top, Height = S(58), BackColor = CrmTheme.Panel };
            listHeader.Controls.Add(new Label { Text = "Recent Inquiries", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 15, FontStyle.Bold), Location = new Point(0, 0) });
            recentCount.Location = new Point(S(2), S(32));
            listHeader.Controls.Add(recentCount);
            var searchRow = new Panel { Dock = DockStyle.Top, Height = S(52), BackColor = CrmTheme.Panel, Padding = new Padding(0, 0, S(4), S(12)) };
            searchRow.Controls.Add(new SearchField(recentSearch) { Dock = DockStyle.Fill });
            recentSearch.TextChanged += (_, _) => ShowRecent();

            CrmTheme.ModernGrid(recentGrid);
            recentGrid.RowTemplate.Height = S(44);
            recentGrid.DataBindingComplete += (_, _) => TidyRecentColumns();
            // Narrow card: drop ID, then Type, before the Date column would be cut off.
            CrmTheme.AutoHideColumns(recentGrid, "InquiryId", "Type", "Rating");
            recentGrid.CellPainting += (_, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && recentGrid.Columns[e.ColumnIndex].DataPropertyName == "Status")
                    CrmTheme.PaintStatusPill(e, CrmTheme.StatusColor(e.FormattedValue?.ToString()));
            };
            recentGrid.CellFormatting += (_, e) =>
            {
                if (e.RowIndex < 0 || e.CellStyle == null || recentGrid.Columns[e.ColumnIndex].DataPropertyName != "Type") return;
                e.CellStyle.ForeColor = string.Equals(e.Value?.ToString(), "Feedback", StringComparison.OrdinalIgnoreCase) ? CrmTheme.Violet : CrmTheme.Secondary;
            };
            recentGrid.CellToolTipTextNeeded += (_, e) =>
            {
                if (e.RowIndex < 0 || e.RowIndex >= recentGrid.RowCount || recentGrid.Rows[e.RowIndex].DataBoundItem is not InquiryRow row) return;
                var prop = recentGrid.Columns[e.ColumnIndex].DataPropertyName;
                e.ToolTipText = prop switch
                {
                    "Subject" => row.Subject + (string.IsNullOrWhiteSpace(row.Message) ? "" : "\n\n" + row.Message),
                    "Customer" => row.Customer + (string.IsNullOrWhiteSpace(row.Email) ? "" : "\n" + row.Email),
                    _ => ""
                };
            };
            var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = CrmTheme.Panel };
            var bar = DarkScrollBar.AttachTo(recentGrid);
            bar.Width = S(12);
            recentState.Font = new Font("Segoe UI", 10.5f);
            gridHost.Controls.Add(recentGrid);
            gridHost.Controls.Add(recentState);
            gridHost.Controls.Add(bar);
            SetRecentState("Loading recent inquiries…");
            // Filters for the recent list (client-side; combine with the search box).
            recentFilters.FiltersChanged += (_, _) => ShowRecent();
            typeFilter = recentFilters.AddChoice("Type", new[] { "All types", "Inquiry", "Feedback" }, 120);
            statusFilter = recentFilters.AddChoice("Status", new[] { "All statuses" }, 130);
            dateFilter = recentFilters.AddDateRange("Date");
            recentFilters.AddResetAction(() => recentSearch.Clear());
            recentFilters.AddResetButton();

            listCard.Controls.Add(gridHost);
            listCard.Controls.Add(recentFilters);
            listCard.Controls.Add(searchRow);
            listCard.Controls.Add(listHeader);

            outer.Controls.Add(layout);
            outer.Controls.Add(header);
            Controls.Add(outer);
            Shown += async (_, _) => await LoadRecentAsync();
            ResumeLayout(true);
        }

        private Label Caption(string text) => new()
        {
            Text = text, AutoSize = true, ForeColor = CrmTheme.Muted,
            Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Margin = new Padding(0, S(14), 0, S(6))
        };

        private static void StyleButton(Button button, bool primary)
        {
            int Px(int v) => CrmTheme.Px(button, v);
            CrmTheme.StyleButton(button, primary ? CrmTheme.ButtonKind.Primary : CrmTheme.ButtonKind.Secondary);
            button.Font = new Font("Segoe UI Semibold", primary ? 11 : 10);
            button.Size = primary ? new Size(Px(200), Px(44)) : new Size(Px(180), Px(40));
            button.Margin = new Padding(0, 0, Px(10), Px(8));
            button.Cursor = Cursors.Hand;
        }

        // Native scrollbar only appears when the message is longer than the box.
        private void UpdateMessageScroll()
        {
            int lineHeight = TextRenderer.MeasureText("Ag", textBox4.Font).Height;
            int lines = textBox4.GetLineFromCharIndex(Math.Max(0, textBox4.TextLength)) + 1;
            var wanted = lines * lineHeight > textBox4.ClientSize.Height ? ScrollBars.Vertical : ScrollBars.None;
            if (textBox4.ScrollBars != wanted) textBox4.ScrollBars = wanted;
        }

        private void ShowFormMessage(string text, Color color)
        {
            formMessage.Text = text;
            formMessage.ForeColor = color;
        }

        private void MarkRequired()
        {
            foreach (var box in new[] { textBox1, textBox3, textBox4 })
                if (fieldWrappers.TryGetValue(box, out var wrapper)) wrapper.HasError = string.IsNullOrWhiteSpace(box.Text);
            if (string.IsNullOrWhiteSpace(comboBox1.Text)) comboBox1.Focus();
            var first = new[] { textBox1, textBox3, textBox4 }.FirstOrDefault(b => string.IsNullOrWhiteSpace(b.Text));
            first?.Focus();
        }

        private void SetSubmitting(bool busy)
        {
            button1.Enabled = !busy;
            button1.Text = busy ? "Submitting…" : "Submit Inquiry";
            if (busy) ShowFormMessage("◌  Sending to the API…", CrmTheme.Muted);
        }

        // 1. Submit Complaint / Inquiry Button
        private async void button1_Click(object sender, EventArgs e)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(textBox1.Text) || string.IsNullOrWhiteSpace(textBox3.Text) ||
                    string.IsNullOrWhiteSpace(textBox4.Text) || string.IsNullOrWhiteSpace(comboBox1.Text))
                {
                    // Inline validation (previously a pop-up): highlight the missing fields.
                    MarkRequired();
                    ShowFormMessage("⚠  Please enter customer name, subject, type, and message.", CrmTheme.Warning);
                    return;
                }
                SetSubmitting(true);
                var inquiryData = new
                {
                    customerName = textBox1.Text,
                    emailAddress = textBox2.Text,
                    subject = textBox3.Text,
                    message = textBox4.Text,
                    type = comboBox1.Text,
                    status = "Open",
                    rating = IsFeedback(comboBox1.Text) ? rating.Value : null   // Phase 10: unrated feedback stays null
                };

                var path = string.Equals(comboBox1.Text, "Complaint", StringComparison.OrdinalIgnoreCase)
                    ? $"tenant/{ApiClient.CompanyId}/complaints"
                    : $"tenant/{ApiClient.CompanyId}/inquiries";
                var response = await client.PostAsJsonAsync(path, inquiryData);

                if (response.IsSuccessStatusCode)
                {
                    var submittedType = comboBox1.Text;
                    MessageBox.Show("Inquiry submitted successfully!", "Success", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    textBox1.Clear(); textBox2.Clear(); textBox3.Clear(); textBox4.Clear();
                    comboBox1.SelectedIndex = -1;
                    rating.Value = null;
                    ShowFormMessage(string.Equals(submittedType, "Complaint", StringComparison.OrdinalIgnoreCase)
                        ? "✓  Complaint submitted. It is listed in Complaints Management."
                        : $"✓  {submittedType} submitted successfully.", CrmTheme.Success);
                    await LoadRecentAsync();
                }
                else
                {
                    var reason = await ApiClient.DescribeFailureAsync(response);
                    ShowFormMessage("✕  Submission failed: " + reason, CrmTheme.Danger);
                    MessageBox.Show(reason, "Not submitted", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                ShowFormMessage("✕  Could not connect to the API.", CrmTheme.Danger);
                MessageBox.Show("Could not connect to API. Is the API running?\n" + ex.Message, "Connection Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (!IsDisposed) SetSubmittingDone();
            }
        }

        private void SetSubmittingDone()
        {
            button1.Enabled = true;
            button1.Text = "Submit Inquiry";
        }

        // Finds the dashboard this page is embedded in (null when opened as its own window).
        private DashboardForm? HostDashboard()
        {
            for (Control? c = Parent; c != null; c = c.Parent)
                if (c is DashboardForm dashboard) return dashboard;
            return null;
        }

        // 2. Go to Cashier Button
        private void button2_Click(object sender, EventArgs e)
        {
            // Embedded: switch the dashboard content area instead of opening a second window.
            if (HostDashboard()?.NavigateTo("Sales Orders") == true) return;
            OrderForm orderScreen = new OrderForm();
            orderScreen.Show();
        }

        // 3. View Complaints Button
        private void button3_Click(object sender, EventArgs e)
        {
            if (HostDashboard()?.NavigateTo("Complaints") == true) return;
            ViewComplaintsForm complaintsScreen = new ViewComplaintsForm();
            complaintsScreen.Show();
        }

        // ---- Recent inquiries: GET tenant/{id}/inquiries (existing endpoint, read-only) ----
        private async Task LoadRecentAsync()
        {
            if (!recentLoaded) SetRecentState("Loading recent inquiries…");
            try
            {
                using var response = await client.GetAsync($"tenant/{ApiClient.CompanyId}/inquiries");
                response.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                recentRows = doc.RootElement.EnumerateArray().Select(x => new InquiryRow(
                    Int(x, "inquiryId"), Str(x, "customerName"), Str(x, "subject"), Str(x, "type"),
                    StarRating.Stars(x.TryGetProperty("rating", out var r) && r.ValueKind == JsonValueKind.Number &&
                        r.TryGetInt32(out var stars) ? stars : null), Str(x, "status"),
                    DateTime.TryParse(Str(x, "createdAt"), out var d) ? d : DateTime.MinValue,
                    Str(x, "emailAddress"), Str(x, "message"))).ToList();
                recentLoaded = true;
                recentFilters.SetChoices(statusFilter, new[] { "All statuses" }.Concat(recentRows.Select(r => r.Status)
                    .Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s)));
                dateFilter.SuggestRange(recentRows.Select(r => r.Date));
                ShowRecent();
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                recentCount.Text = "Could not load inquiries";
                if (recentRows.Count == 0)
                    SetRecentState("Recent inquiries could not be loaded.\nCheck that the API is running and you are signed in.\n\n" + ex.Message, true);
            }
        }

        private void ShowRecent()
        {
            if (!recentLoaded) return;
            var f = recentSearch.Text.Trim();
            var type = typeFilter != null && typeFilter.SelectedIndex > 0 ? typeFilter.SelectedItem?.ToString() : null;
            var status = statusFilter != null && statusFilter.SelectedIndex > 0 ? statusFilter.SelectedItem?.ToString() : null;
            var shown = recentRows.Where(r =>
                (string.IsNullOrEmpty(f) ||
                 r.Customer.Contains(f, StringComparison.OrdinalIgnoreCase) || r.Subject.Contains(f, StringComparison.OrdinalIgnoreCase) ||
                 r.Type.Contains(f, StringComparison.OrdinalIgnoreCase) || r.Status.Contains(f, StringComparison.OrdinalIgnoreCase)) &&
                (type == null || string.Equals(r.Type, type, StringComparison.OrdinalIgnoreCase)) &&
                (status == null || string.Equals(r.Status, status, StringComparison.OrdinalIgnoreCase)) &&
                (dateFilter == null || dateFilter.Matches(r.Date))).ToList();
            recentGrid.DataSource = shown;
            int open = recentRows.Count(r => r.Status.Equals("Open", StringComparison.OrdinalIgnoreCase));
            recentCount.Text = $"Showing {shown.Count:N0} of {recentRows.Count:N0} records  •  {open:N0} open in total";
            if (recentRows.Count == 0) SetRecentState("No inquiries or feedback yet.\nSubmitted inquiries will appear here.");
            else if (shown.Count == 0) SetRecentState("No inquiries match the current search and filters.\nPress Reset Filters to show all records.");
            else SetRecentState(null);
        }

        private void TidyRecentColumns()
        {
            void Col(string name, string header, float weight, int min, DataGridViewContentAlignment align = DataGridViewContentAlignment.MiddleLeft)
            {
                if (!recentGrid.Columns.Contains(name)) return;
                var c = recentGrid.Columns[name]!;
                c.HeaderText = header; c.FillWeight = weight; c.MinimumWidth = S(min);
                c.SortMode = DataGridViewColumnSortMode.NotSortable;
                c.DefaultCellStyle.Alignment = align; c.HeaderCell.Style.Alignment = align;
            }
            Col("InquiryId", "ID", 6, 48, DataGridViewContentAlignment.MiddleCenter);
            Col("Customer", "Customer", 24, 140);
            Col("Subject", "Subject", 32, 160);
            Col("Type", "Type", 10, 80);
            Col("Rating", "Rating", 11, 86);   // Phase 10: stars for rated feedback; blank when unrated
            Col("Status", "Status", 12, 108);
            Col("Date", "Date", 14, 118);
            foreach (var hidden in new[] { "Email", "Message" })
                if (recentGrid.Columns.Contains(hidden)) recentGrid.Columns[hidden]!.Visible = false;
            if (recentGrid.Columns.Contains("Date")) recentGrid.Columns["Date"]!.DefaultCellStyle.Format = "MMM d, yyyy";
            if (recentGrid.Columns.Contains("Customer")) recentGrid.Columns["Customer"]!.DefaultCellStyle.Font = new Font("Segoe UI Semibold", 10.5f);
            if (recentGrid.Columns.Contains("Subject"))
            {
                recentGrid.Columns["Subject"]!.DefaultCellStyle.Font = new Font("Segoe UI", 10.5f);
                recentGrid.Columns["Subject"]!.DefaultCellStyle.ForeColor = CrmTheme.Text;
            }
            if (recentGrid.Columns.Contains("Rating"))
            {
                recentGrid.Columns["Rating"]!.DefaultCellStyle.ForeColor = StarRating.StarColor;
                recentGrid.Columns["Rating"]!.DefaultCellStyle.SelectionForeColor = StarRating.StarColor;
                recentGrid.Columns["Rating"]!.DefaultCellStyle.Font = new Font("Segoe UI Symbol", 10f);
            }
            if (recentGrid.Columns.Contains("Date")) recentGrid.Columns["Date"]!.DefaultCellStyle.ForeColor = CrmTheme.Muted;
        }

        private void SetRecentState(string? text, bool error = false)
        {
            recentState.Text = text ?? "";
            recentState.ForeColor = error ? CrmTheme.Warning : CrmTheme.Muted;
            recentState.Visible = !string.IsNullOrEmpty(text);
            if (recentState.Visible) recentState.BringToFront();
        }

        private static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";
        private static int Int(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.TryGetInt32(out var i) ? i : 0;

        // This empty method fixes a Visual Studio designer bug
        private void label2_Click(object sender, EventArgs e)
        {
        }
    }
}
