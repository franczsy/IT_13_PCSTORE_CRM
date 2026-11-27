using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Forms;

namespace PrintConnect.WinForms
{
    public partial class ViewComplaintsForm : Form
    {
        private static readonly HttpClient client = ApiClient.Http;
        private List<InquiryData> _allInquiries = new List<InquiryData>(); // Hold all data in memory

        // Status filter values (the API's complaint statuses).
        private const string AllStatuses = "All statuses";

        public ViewComplaintsForm()
        {
            InitializeComponent();
            ApplyModernLayout();

            // Dedicated Complaints screen, no mixing inquiry/feedback categories.
            comboBox1.Items.Clear();
            comboBox1.Items.AddRange(new object[] { AllStatuses, "Open", "In Progress", "Resolved" });
            comboBox1.SelectedIndex = 0;

            // Automatically load the data when the form opens
            this.Shown += async (s, e) => await LoadData();
        }

        private TextBox searchBox = new TextBox();
        private Label countLabel = CrmTheme.Label("Loading complaints...");
        private readonly Label stateLabel = CrmTheme.EmptyState("");
        private readonly Dictionary<string, Label> stats = new();
        private bool loadedOnce;
        private bool loadingData;
        private readonly FilterBar complaintFilters = new();
        private DateRangeFilter? dateFilter;

        private int S(int value) => CrmTheme.Px(this, value);

        private void ApplyModernLayout()
        {
            SuspendLayout();
            Controls.Clear();
            Text = "PC Store CRM | Complaints Management";
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(890, 550);
            Size = new Size(1100, 710);
            BackColor = CrmTheme.Background;
            Font = new Font("Segoe UI", 10);

            var outer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(S(24), S(16), S(24), S(20)), BackColor = CrmTheme.Background };
            var header = new Panel { Dock = DockStyle.Top, Height = S(76) };
            header.Controls.Add(new Label { Text = "Complaints Management", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 22, FontStyle.Bold), Location = new Point(0, 0) });
            header.Controls.Add(new Label { Text = "Review customer concerns and track their status.", AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 10), Location = new Point(S(3), S(46)) });

            // Summary cards (counted from the complaints returned by the API).
            var statDefs = new[]
            {
                ("TOTAL COMPLAINTS", "total", CrmTheme.Secondary),
                ("OPEN", "open", CrmTheme.Warning),
                ("IN PROGRESS", "progress", CrmTheme.Accent),
                ("RESOLVED", "resolved", CrmTheme.Success),
            };
            var statRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(94), RowCount = 1, ColumnCount = statDefs.Length, Padding = new Padding(0, 0, 0, S(12)) };
            for (int i = 0; i < statDefs.Length; i++)
            {
                statRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / statDefs.Length));
                statRow.Controls.Add(StatCard(statDefs[i].Item1, statDefs[i].Item2, statDefs[i].Item3, i == 0, i == statDefs.Length - 1), i, 0);
            }

            var card = new RoundedCard { Dock = DockStyle.Fill, Padding = new Padding(S(16), S(14), S(12), S(8)) };
            var toolbar = new TableLayoutPanel { Dock = DockStyle.Top, Height = S(66), ColumnCount = 3, RowCount = 1, BackColor = CrmTheme.Panel, Padding = new Padding(0, 0, 0, S(14)) };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(360)));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(190)));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            toolbar.Paint += (_, e) => { using var pen = new Pen(CrmTheme.Border); e.Graphics.DrawLine(pen, 0, toolbar.Height - S(4), toolbar.Width, toolbar.Height - S(4)); };
            searchBox.PlaceholderText = "Search customer, subject or status…";
            searchBox.TextChanged += (_, _) => ApplyFilter();
            toolbar.Controls.Add(new SearchField(searchBox) { Dock = DockStyle.Top, Margin = new Padding(0, 0, S(12), 0) }, 0, 0);
            CrmTheme.StyleDropDown(comboBox1, AllStatuses);
            comboBox1.ItemHeight = S(34);
            comboBox1.Dock = DockStyle.Top;
            comboBox1.Margin = new Padding(0, 0, S(12), 0);
            toolbar.Controls.Add(comboBox1, 1, 0);
            button1.Text = "↻  Refresh List";
            button1.BackColor = CrmTheme.Accent;
            button1.ForeColor = Color.White;
            button1.FlatStyle = FlatStyle.Flat;
            button1.FlatAppearance.BorderSize = 0;
            button1.FlatAppearance.MouseOverBackColor = Color.FromArgb(59, 158, 255);
            button1.FlatAppearance.MouseDownBackColor = Color.FromArgb(14, 110, 215);
            button1.Size = new Size(S(146), S(40));
            button1.Font = new Font("Segoe UI", 10, FontStyle.Bold);
            button1.Cursor = Cursors.Hand;
            button1.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            button1.Margin = Padding.Empty;
            toolbar.Controls.Add(button1, 2, 0);

            CrmTheme.ModernGrid(dataGridView1);
            dataGridView1.Dock = DockStyle.Fill;
            dataGridView1.DataBindingComplete += (_, _) => TidyColumns();
            dataGridView1.CellPainting += (_, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && dataGridView1.Columns[e.ColumnIndex].DataPropertyName == "Status")
                    CrmTheme.PaintStatusPill(e, CrmTheme.StatusColor(e.FormattedValue?.ToString()));
            };
            dataGridView1.CellToolTipTextNeeded += ComplaintTooltip;
            var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = CrmTheme.Panel };
            var bar = DarkScrollBar.AttachTo(dataGridView1);
            bar.Width = S(12);
            stateLabel.Font = new Font("Segoe UI", 10.5f);
            gridHost.Controls.Add(dataGridView1);
            gridHost.Controls.Add(stateLabel);
            gridHost.Controls.Add(bar);
            SetState("Loading complaints…");

            var footer = new Panel { Dock = DockStyle.Bottom, Height = S(32), Padding = new Padding(S(2), S(8), S(8), 0), BackColor = CrmTheme.Panel };
            countLabel.ForeColor = CrmTheme.Muted;
            countLabel.Font = new Font("Segoe UI", 9.5f);
            countLabel.Dock = DockStyle.Left;
            countLabel.Margin = Padding.Empty;
            footer.Controls.Add(countLabel);

            // Date filter + Reset (status filter and search stay in the toolbar above).
            complaintFilters.FiltersChanged += (_, _) => ApplyFilter();
            dateFilter = complaintFilters.AddDateRange("Date filed");
            complaintFilters.AddResetAction(() => { searchBox.Clear(); if (comboBox1.Items.Count > 0) comboBox1.SelectedIndex = 0; });
            complaintFilters.AddResetButton();

            card.Controls.Add(gridHost);
            card.Controls.Add(footer);
            card.Controls.Add(complaintFilters);
            card.Controls.Add(toolbar);
            outer.Controls.Add(card);
            outer.Controls.Add(statRow);
            outer.Controls.Add(header);
            Controls.Add(outer);
            ResumeLayout(true);
        }

        private Control StatCard(string caption, string key, Color accent, bool first, bool last)
        {
            var card = new RoundedCard { Dock = DockStyle.Fill, Margin = new Padding(first ? 0 : S(6), 0, last ? 0 : S(6), 0), Padding = new Padding(S(18), S(10), S(12), S(8)) };
            var value = new Label { Text = "—", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = CrmTheme.Text, BackColor = Color.Transparent, Font = new Font("Segoe UI", 18, FontStyle.Bold) };
            var cap = new Label { Text = "●  " + caption, Dock = DockStyle.Top, Height = S(20), ForeColor = accent, BackColor = Color.Transparent, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold) };
            card.Controls.Add(value);
            card.Controls.Add(cap);
            stats[key] = value;
            return card;
        }

        private void TidyColumns()
        {
            void Col(string name, string header, float weight, int min, DataGridViewContentAlignment align = DataGridViewContentAlignment.MiddleLeft)
            {
                if (!dataGridView1.Columns.Contains(name)) return;
                var c = dataGridView1.Columns[name]!;
                c.HeaderText = header; c.FillWeight = weight; c.MinimumWidth = S(min);
                c.SortMode = DataGridViewColumnSortMode.NotSortable;
                c.DefaultCellStyle.Alignment = align; c.HeaderCell.Style.Alignment = align;
            }
            Col("ComplaintId", "Complaint #", 9, 96, DataGridViewContentAlignment.MiddleCenter);
            Col("CustomerName", "Customer Name", 22, 170);
            Col("EmailAddress", "Email", 20, 160);
            Col("Subject", "Subject", 28, 200);
            Col("Status", "Status", 13, 130);
            Col("CreatedAt", "Date Filed", 16, 150);
            if (dataGridView1.Columns.Contains("Message")) dataGridView1.Columns["Message"]!.Visible = false;   // shown as a tooltip
            if (dataGridView1.Columns.Contains("CreatedAt")) dataGridView1.Columns["CreatedAt"]!.DefaultCellStyle.Format = "MMM d, yyyy  h:mm tt";
            if (dataGridView1.Columns.Contains("CustomerName")) dataGridView1.Columns["CustomerName"]!.DefaultCellStyle.Font = new Font("Segoe UI Semibold", 10);
            if (dataGridView1.Columns.Contains("EmailAddress")) dataGridView1.Columns["EmailAddress"]!.DefaultCellStyle.ForeColor = CrmTheme.Secondary;
        }

        // Full text for truncated cells; the subject tooltip also shows the complaint message.
        private void ComplaintTooltip(object? sender, DataGridViewCellToolTipTextNeededEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || e.RowIndex >= dataGridView1.RowCount) return;
            if (dataGridView1.Rows[e.RowIndex].DataBoundItem is not InquiryData row) return;
            var column = dataGridView1.Columns[e.ColumnIndex];
            if (column.DataPropertyName == "Subject")
                e.ToolTipText = row.Subject + (string.IsNullOrWhiteSpace(row.Message) ? "" : "\n\n" + row.Message);
            else if (column.DataPropertyName is "CustomerName" or "EmailAddress")
            {
                var cell = dataGridView1[e.ColumnIndex, e.RowIndex];
                if (cell.PreferredSize.Width > column.Width) e.ToolTipText = cell.FormattedValue?.ToString() ?? "";
            }
        }

        private void SetState(string? text, bool error = false)
        {
            stateLabel.Text = text ?? "";
            stateLabel.ForeColor = error ? CrmTheme.Warning : CrmTheme.Muted;
            stateLabel.Visible = !string.IsNullOrEmpty(text);
            if (stateLabel.Visible) stateLabel.BringToFront();
        }

        private void SetStat(string key, int value) { if (stats.TryGetValue(key, out var l)) l.Text = value.ToString("N0"); }

        private async void button1_Click(object sender, EventArgs e)
        {
            await LoadData();
        }

        private async System.Threading.Tasks.Task LoadData()
        {
            if (loadingData) return;
            loadingData = true;
            button1.Enabled = false;
            if (!loadedOnce) SetState("Loading complaints…");
            countLabel.Text = "Loading…";
            try
            {
                var response = await client.GetAsync($"tenant/{ApiClient.CompanyId}/complaints");

                if (response.IsSuccessStatusCode)
                {
                    var json = await response.Content.ReadAsStringAsync();

                    _allInquiries = JsonSerializer.Deserialize<List<InquiryData>>(json, new JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true
                    }) ?? new List<InquiryData>();

                    loadedOnce = true;
                    dateFilter?.SuggestRange(_allInquiries.Select(x => x.CreatedAt));
                    ApplyFilter(); // Display the data
                }
                else
                {
                    // Inline error state (previously a pop-up).
                    countLabel.Text = "Failed to load data from API.";
                    if (_allInquiries.Count == 0) SetState($"Failed to load complaints from the API ({(int)response.StatusCode}).\nPress Refresh List to try again.", true);
                }
            }
            catch (Exception ex)
            {
                countLabel.Text = "Could not connect to API.";
                if (_allInquiries.Count == 0)
                    SetState("Could not connect to the API. Is it running?\nPress Refresh List to try again.\n\n" + ex.Message, true);
            }
            finally
            {
                loadingData = false;
                if (!IsDisposed) button1.Enabled = true;
            }
        }

        // This runs when you change the ComboBox dropdown
        private void comboBox1_SelectedIndexChanged(object sender, EventArgs e)
        {
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            var filter = searchBox.Text.Trim();
            var statusFilter = comboBox1.SelectedItem?.ToString();
            bool anyStatus = string.IsNullOrEmpty(statusFilter) || statusFilter == AllStatuses;
            var filtered = _allInquiries.Where(x =>
                (anyStatus || string.Equals(x.Status, statusFilter, StringComparison.OrdinalIgnoreCase)) &&
                (dateFilter == null || dateFilter.Matches(x.CreatedAt)) &&
                (string.IsNullOrWhiteSpace(filter) ||
                x.CustomerName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                x.Subject.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                x.Status.Contains(filter, StringComparison.OrdinalIgnoreCase))).ToList();
            dataGridView1.DataSource = filtered;
            countLabel.Text = $"Showing {filtered.Count} of {_allInquiries.Count} records";
            if (!loadedOnce) return;   // keep "—" in the cards until the API has answered

            SetStat("total", _allInquiries.Count);
            SetStat("open", _allInquiries.Count(x => string.Equals(x.Status, "Open", StringComparison.OrdinalIgnoreCase)));
            SetStat("progress", _allInquiries.Count(x => string.Equals(x.Status, "In Progress", StringComparison.OrdinalIgnoreCase)));
            SetStat("resolved", _allInquiries.Count(x => string.Equals(x.Status, "Resolved", StringComparison.OrdinalIgnoreCase)));

            if (_allInquiries.Count == 0) SetState("No complaints recorded yet.");
            else if (filtered.Count == 0) SetState("No complaints match the current search and filters.\nPress Reset Filters to show all complaints.");
            else SetState(null);
        }

        // --- This empty method fixes the Visual Studio Designer error ---
        private void dataGridView1_CellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            // Do nothing when a cell is clicked
        }

        public class InquiryData
        {
            public int ComplaintId { get; set; }
            public string CustomerName { get; set; } = string.Empty;
            public string EmailAddress { get; set; } = string.Empty;
            public string Subject { get; set; } = string.Empty;
            public string Status { get; set; } = string.Empty;
            public DateTime CreatedAt { get; set; }
            // Display-only: read from the existing API response, shown as a tooltip.
            public string Message { get; set; } = string.Empty;
        }
    }
}
