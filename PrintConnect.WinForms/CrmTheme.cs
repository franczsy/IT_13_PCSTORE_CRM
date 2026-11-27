using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PrintConnect.WinForms;

internal static class CrmTheme
{
    // Design palette (navy + electric blue).
    internal static readonly Color Background = Color.FromArgb(7, 20, 39);      // #071427
    internal static readonly Color Sidebar = Color.FromArgb(11, 30, 58);        // #0B1E3A
    internal static readonly Color Panel = Color.FromArgb(16, 38, 71);          // #102647
    internal static readonly Color Header = Color.FromArgb(23, 51, 95);
    internal static readonly Color Accent = Color.FromArgb(22, 139, 255);       // #168BFF primary
    internal static readonly Color Secondary = Color.FromArgb(56, 189, 248);    // #38BDF8
    internal static readonly Color Text = Color.FromArgb(248, 250, 252);        // #F8FAFC
    internal static readonly Color Muted = Color.FromArgb(148, 163, 184);       // #94A3B8
    internal static readonly Color Border = Color.FromArgb(31, 59, 102);
    internal static readonly Color Input = Color.FromArgb(11, 27, 51);
    internal static readonly Color Hover = Color.FromArgb(20, 48, 90);
    internal static readonly Color Success = Color.FromArgb(34, 197, 94);       // #22C55E
    internal static readonly Color Warning = Color.FromArgb(245, 158, 11);      // #F59E0B
    internal static readonly Color Danger = Color.FromArgb(239, 68, 68);        // #EF4444
    internal static readonly Color Violet = Color.FromArgb(167, 139, 250);      // processing / in-progress

    // Scales a 96-DPI pixel value to the control's current DPI.
    internal static int Px(Control control, int value) => (int)Math.Round(value * control.DeviceDpi / 96.0);

    // Maps a textual status coming from the API to a semantic colour.
    internal static Color StatusColor(string? status)
    {
        var s = (status ?? "").Trim().ToUpperInvariant();
        if (s.Length == 0) return Muted;
        if (s.Contains("OUT") || s.Contains("CANCEL") || s.Contains("REJECT") || s.Contains("FAIL") || s.Contains("ARCHIV")) return Danger;
        if (s.Contains("LOW") || s.Contains("PENDING") || s.Contains("OPEN")) return Warning;
        if (s.Contains("PROGRESS")) return Accent;          // complaints "In Progress" = blue
        if (s.Contains("PROCESS")) return Violet;           // orders "Processing" = violet
        if (s.Contains("DELIVER")) return Accent;
        if (s.Contains("PAID") || s.Contains("IN STOCK") || s.Contains("ACTIVE") || s.Contains("COMPLETE") || s.Contains("RESOLV") || s.Contains("CLOSED")) return Success;
        return Secondary;
    }

    // Mixes 'over' into 'baseColor' (amount 0..1) - used for subtle row tints.
    internal static Color Blend(Color baseColor, Color over, float amount) => Color.FromArgb(
        (int)(baseColor.R + (over.R - baseColor.R) * amount),
        (int)(baseColor.G + (over.G - baseColor.G) * amount),
        (int)(baseColor.B + (over.B - baseColor.B) * amount));

    // Standard (managed) way to reduce DataGridView flicker; DoubleBuffered is protected on Control.
    internal static void DoubleBuffer(Control control) =>
        typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.SetValue(control, true);

    // Highlights the row under the mouse. Attach once per grid.
    internal static void EnableRowHover(DataGridView grid)
    {
        int hoverRow = -1;
        grid.CellMouseEnter += (_, e) =>
        {
            if (e.RowIndex == hoverRow) return;
            int old = hoverRow; hoverRow = e.RowIndex;
            if (old >= 0 && old < grid.RowCount) grid.InvalidateRow(old);
            if (hoverRow >= 0 && hoverRow < grid.RowCount) grid.InvalidateRow(hoverRow);
        };
        grid.MouseLeave += (_, _) =>
        {
            int old = hoverRow; hoverRow = -1;
            if (old >= 0 && old < grid.RowCount) grid.InvalidateRow(old);
        };
        grid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.RowIndex == hoverRow && e.CellStyle != null) e.CellStyle.BackColor = Hover;
        };
    }

    // Paints a rounded status "pill" inside a grid cell. Call from CellPainting.
    internal static void PaintStatusPill(DataGridViewCellPaintingEventArgs e, Color color)
    {
        if (e.Graphics == null || e.CellStyle == null) return;
        e.PaintBackground(e.CellBounds, (e.State & DataGridViewElementStates.Selected) != 0);
        var text = e.FormattedValue?.ToString() ?? "";
        if (text.Length == 0) { e.Handled = true; return; }
        using var font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        var size = TextRenderer.MeasureText(e.Graphics, text, font, Size.Empty, TextFormatFlags.NoPadding);
        int padX = (int)(10 * e.Graphics.DpiX / 96f), dot = (int)(7 * e.Graphics.DpiX / 96f), gap = (int)(6 * e.Graphics.DpiX / 96f);
        int height = size.Height + (int)(8 * e.Graphics.DpiY / 96f);
        int width = Math.Min(e.CellBounds.Width - 8, padX * 2 + dot + gap + size.Width);
        var pill = new RectangleF(e.CellBounds.X + 6, e.CellBounds.Y + (e.CellBounds.Height - height) / 2f, width, height);
        var g = e.Graphics;
        var oldMode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = RoundedPath(pill, height / 2f))
        using (var fill = new SolidBrush(Color.FromArgb(40, color)))
        using (var border = new Pen(Color.FromArgb(110, color)))
        { g.FillPath(fill, path); g.DrawPath(border, path); }
        using (var dotBrush = new SolidBrush(color))
            g.FillEllipse(dotBrush, pill.X + padX, pill.Y + (height - dot) / 2f, dot, dot);
        g.SmoothingMode = oldMode;
        TextRenderer.DrawText(g, text, font, new Rectangle((int)(pill.X + padX + dot + gap), (int)pill.Y, (int)(pill.Width - padX * 2 - dot - gap) + padX, (int)height),
            color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        e.Handled = true;
    }

    // Dark, owner-drawn drop-down list (items + closed face). Attach once per ComboBox.
    internal static void StyleDropDown(ComboBox combo, string placeholder = "Select…")
    {
        combo.DropDownStyle = ComboBoxStyle.DropDownList;
        combo.FlatStyle = FlatStyle.Flat;
        combo.DrawMode = DrawMode.OwnerDrawFixed;
        combo.BackColor = Input;
        combo.ForeColor = Text;
        combo.Font = new Font("Segoe UI", 10.5f);
        combo.ItemHeight = Px(combo, 30);
        combo.DrawItem += (_, e) =>
        {
            bool face = (e.State & DrawItemState.ComboBoxEdit) != 0;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var back = !face && selected ? Blend(Input, Accent, 0.45f) : Input;
            using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, e.Bounds);
            bool empty = e.Index < 0;
            var text = empty ? placeholder : combo.GetItemText(combo.Items[e.Index]);
            var bounds = new Rectangle(e.Bounds.X + Px(combo, 8), e.Bounds.Y, e.Bounds.Width - Px(combo, 10), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, text, combo.Font, bounds, empty ? Muted : Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        };
    }

    // Shared column-header / row styling for the dark tables on modern pages.
    internal static void ModernGrid(DataGridView grid)
    {
        Grid(grid);
        grid.BackgroundColor = Panel;
        grid.DefaultCellStyle.BackColor = Panel;
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(19, 44, 82);
        grid.ColumnHeadersDefaultCellStyle.BackColor = Panel;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Panel;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 9, FontStyle.Bold);
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = Px(grid, 40);
        grid.RowTemplate.Height = Px(grid, 40);
        grid.DefaultCellStyle.Padding = new Padding(Px(grid, 6), 0, Px(grid, 6), 0);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(Px(grid, 6), 0, Px(grid, 6), 0);
        grid.AllowUserToResizeRows = false;
        grid.ShowCellToolTips = true;
        DoubleBuffer(grid);
        EnableRowHover(grid);
    }

    // When the grid is too narrow for every column's minimum width, hide low-priority columns
    // (in the given order) instead of letting the right-most column be cut off. Restores them when wide.
    // Attach after the page's own DataBindingComplete handler (so minimum widths are already set).
    internal static void AutoHideColumns(DataGridView grid, params string[] hideOrder)
    {
        void Apply()
        {
            if (grid.Columns.Count == 0) return;
            foreach (var name in hideOrder)
                if (grid.Columns.Contains(name)) grid.Columns[name]!.Visible = true;
            int available = grid.ClientSize.Width;
            foreach (var name in hideOrder)
            {
                int needed = grid.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible).Sum(c => c.MinimumWidth);
                if (needed <= available) break;
                if (grid.Columns.Contains(name)) grid.Columns[name]!.Visible = false;
            }
        }
        grid.DataBindingComplete += (_, _) => Apply();
        grid.Resize += (_, _) => Apply();
    }

    // Dark styling for small modal editor dialogs.
    internal static void DialogStyle(Form form)
    {
        form.BackColor = Panel;
        form.ForeColor = Text;
        form.Font = new Font("Segoe UI", 10);
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
        form.MaximizeBox = false;
        form.MinimizeBox = false;
        form.ShowInTaskbar = false;
        form.StartPosition = FormStartPosition.CenterParent;
    }

    internal static GraphicsPath RoundedPath(RectangleF r, float radius)
    {
        float d = Math.Max(1f, Math.Min(radius * 2f, Math.Min(r.Width, r.Height)));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static Panel Card() => new() { BackColor = Panel, Padding = new Padding(18), Dock = DockStyle.Fill, Margin = new Padding(8) };
    internal static Label Label(string text, int size = 11, bool bold = false) => new()
    {
        Text = text, ForeColor = Text, AutoSize = true,
        Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
        Margin = new Padding(3, 5, 3, 5)
    };
    internal static Label EmptyState(string text) => new()
    {
        Text = text, ForeColor = Muted, BackColor = Color.Transparent, Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 10), Visible = false
    };
    internal static Button Button(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text, Height = 39, MinimumSize = new Size(116, 39), AutoSize = true,
            FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Margin = new Padding(5),
            ForeColor = Text, BackColor = primary ? Accent : Header,
            Font = new Font("Segoe UI", 10, FontStyle.Bold)
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(59, 158, 255) : Hover;
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(14, 110, 215) : Border;
        return button;
    }
    internal static void InputStyle(Control control)
    {
        control.BackColor = Input; control.ForeColor = Text;
        control.Font = new Font("Segoe UI", 11);
        control.Margin = new Padding(4, 5, 4, 13);
        if (control is TextBox text) text.BorderStyle = BorderStyle.FixedSingle;
        if (control is ComboBox combo) combo.FlatStyle = FlatStyle.Flat;
    }
    internal static void Grid(DataGridView grid)
    {
        grid.BackgroundColor = Input;
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.ReadOnly = true; grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.MultiSelect = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Header;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Text;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Header;
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 10, FontStyle.Bold);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
        grid.ColumnHeadersHeight = 42;
        grid.DefaultCellStyle.BackColor = Input;
        grid.DefaultCellStyle.ForeColor = Text;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(24, 86, 170);
        grid.DefaultCellStyle.SelectionForeColor = Color.White;
        grid.DefaultCellStyle.Font = new Font("Segoe UI", 10);
        grid.DefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
        grid.AlternatingRowsDefaultCellStyle.BackColor = Panel;
        grid.RowHeadersVisible = false;
        grid.RowTemplate.Height = 37;
        grid.GridColor = Border;
    }
    internal static Panel Banner(string title, string subtitle)
    {
        var panel = new Panel { Dock = DockStyle.Top, Height = 102, BackColor = Background, Padding = new Padding(22) };
        panel.Controls.Add(new Label { Text = title, ForeColor = Text, Font = new Font("Segoe UI", 23, FontStyle.Bold), AutoSize = true, Location = new Point(22, 10) });
        panel.Controls.Add(new Label { Text = subtitle, ForeColor = Muted, Font = new Font("Segoe UI", 10), AutoSize = true, Location = new Point(24, 60) });
        return panel;
    }
}
