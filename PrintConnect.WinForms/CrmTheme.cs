using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PrintConnect.WinForms;

// Shared WinForms theme: the approved "white and purple" design (pc-store-crm-screen-gallery /
// inventory-stock-workspace previews). Light surfaces, deep navy text, purple primary actions,
// pale purple selection, and readable green / amber / red status labels.
// Every page reads its colours from here; avoid hard-coded colours in pages.
internal static class CrmTheme
{
    // ---- Surfaces ----
    internal static readonly Color Background = Color.FromArgb(245, 247, 251);  // #F5F7FB workspace behind cards
    internal static readonly Color Sidebar = Color.White;                       // navigation rail
    internal static readonly Color Panel = Color.White;                         // cards, dialogs, tables
    internal static readonly Color Header = Color.FromArgb(241, 237, 251);      // #F1EDFB quiet secondary surface
    internal static readonly Color Input = Color.White;                         // text boxes, drop-downs
    internal static readonly Color AltRow = Color.FromArgb(251, 252, 254);      // alternating table rows
    internal static readonly Color Border = Color.FromArgb(220, 228, 240);      // #DCE4F0
    internal static readonly Color Hover = Color.FromArgb(247, 243, 253);       // #F7F3FD row / button hover

    // ---- Brand ----
    internal static readonly Color Accent = Color.FromArgb(109, 40, 217);       // #6D28D9 purple primary
    internal static readonly Color AccentHover = Color.FromArgb(91, 33, 182);   // #5B21B6
    internal static readonly Color AccentPressed = Color.FromArgb(76, 29, 149); // #4C1D95
    internal static readonly Color AccentDeep = Color.FromArgb(62, 33, 138);    // #3E218A gradient start / brand panel
    internal static readonly Color Tint = Color.FromArgb(239, 231, 251);        // #EFE7FB pale purple selection
    internal static readonly Color OnAccent = Color.White;                      // text on purple
    internal static readonly Color Secondary = Color.FromArgb(91, 33, 182);     // purple text / links on light surfaces

    // ---- Text ----
    internal static readonly Color Text = Color.FromArgb(23, 35, 60);           // #17233C deep navy ink
    internal static readonly Color Muted = Color.FromArgb(82, 98, 122);         // #52627A

    // ---- Status (text colour + background), readable on white ----
    internal static readonly Color Success = Color.FromArgb(22, 104, 67);       // #166843
    internal static readonly Color SuccessBg = Color.FromArgb(230, 246, 236);   // #E6F6EC
    internal static readonly Color Warning = Color.FromArgb(136, 72, 13);       // #88480D
    internal static readonly Color WarningBg = Color.FromArgb(255, 241, 216);   // #FFF1D8
    internal static readonly Color Danger = Color.FromArgb(157, 36, 56);        // #9D2438
    internal static readonly Color DangerBg = Color.FromArgb(255, 232, 237);    // #FFE8ED
    internal static readonly Color Violet = Accent;                             // "processing / in progress"

    // ---- Disabled (kept readable: dark grey text on a light grey surface) ----
    internal static readonly Color DisabledBack = Color.FromArgb(238, 241, 246);
    internal static readonly Color DisabledText = Color.FromArgb(91, 102, 120);     // ≈5:1 on DisabledBack

    // WCAG contrast ratio between two colours (used by the UI checks to keep text readable).
    internal static double Contrast(Color a, Color b)
    {
        static double Channel(int c) { double s = c / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    // Scales a 96-DPI pixel value to the control's current DPI.
    internal static int Px(Control control, int value) => (int)Math.Round(value * control.DeviceDpi / 96.0);

    // Maps a textual status coming from the API to a semantic colour.
    internal static Color StatusColor(string? status)
    {
        var s = (status ?? "").Trim().ToUpperInvariant();
        if (s.Length == 0) return Muted;
        if (s.Contains("OUT") || s.Contains("CANCEL") || s.Contains("REJECT") || s.Contains("FAIL") || s.Contains("ARCHIV") ||
            s.Contains("SUSPEND") || s.Contains("OVERDUE") || s.Contains("INACTIVE") || s.Contains("LOST")) return Danger;
        if (s.Contains("LOW") || s.Contains("PENDING") || s.Contains("OPEN") || s.Contains("AWAIT") || s.Contains("DRAFT") || s.Contains("PAST")) return Warning;
        if (s.Contains("PROGRESS") || s.Contains("PROCESS") || s.Contains("DELIVER") || s.Contains("TRIAL") || s.Contains("RECEIV")) return Accent;
        if (s.Contains("PAID") || s.Contains("IN STOCK") || s.Contains("ACTIVE") || s.Contains("COMPLETE") || s.Contains("RESOLV") ||
            s.Contains("CLOSED") || s.Contains("WON") || s.Contains("PUBLISHED") || s.Contains("SUCCESS") || s.Contains("RESTOCK")) return Success;
        return Secondary;
    }

    // Background that pairs with a status colour (green / amber / red / purple chips).
    internal static Color StatusBack(Color status) =>
        status == Success ? SuccessBg : status == Warning ? WarningBg : status == Danger ? DangerBg :
        status == Muted ? Background : Tint;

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

    // Paints a status label ("chip") inside a grid cell: tinted background, readable status text. Call from CellPainting.
    internal static void PaintStatusPill(DataGridViewCellPaintingEventArgs e, Color color)
    {
        if (e.Graphics == null || e.CellStyle == null) return;
        e.PaintBackground(e.CellBounds, (e.State & DataGridViewElementStates.Selected) != 0);
        var text = e.FormattedValue?.ToString() ?? "";
        if (text.Length == 0) { e.Handled = true; return; }
        float k = e.Graphics.DpiX / 96f;
        using var font = new Font("Segoe UI Semibold", 8.75f);
        var size = TextRenderer.MeasureText(e.Graphics, text, font, Size.Empty, TextFormatFlags.NoPadding);
        int padX = (int)(8 * k);
        int height = size.Height + (int)(7 * k);
        int width = Math.Min(e.CellBounds.Width - (int)(10 * k), padX * 2 + size.Width);
        var pill = new RectangleF(e.CellBounds.X + 6 * k, e.CellBounds.Y + (e.CellBounds.Height - height) / 2f, width, height);
        var g = e.Graphics;
        var oldMode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = RoundedPath(pill, 5 * k))
        using (var fill = new SolidBrush(StatusBack(color)))
            g.FillPath(fill, path);
        g.SmoothingMode = oldMode;
        TextRenderer.DrawText(g, text, font, Rectangle.Round(pill), color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        e.Handled = true;
    }

    // Owner-drawn drop-down list (items + closed face) in the light theme. Attach once per ComboBox.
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
            var back = !combo.Enabled ? DisabledBack : !face && selected ? Tint : Input;
            using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, e.Bounds);
            bool empty = e.Index < 0;
            var text = empty ? placeholder : combo.GetItemText(combo.Items[e.Index]);
            var bounds = new Rectangle(e.Bounds.X + Px(combo, 8), e.Bounds.Y, e.Bounds.Width - Px(combo, 10), e.Bounds.Height);
            var color = !combo.Enabled ? DisabledText : empty ? Muted : !face && selected ? Accent : Text;
            TextRenderer.DrawText(e.Graphics, text, combo.Font, bounds, color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        };
    }

    // Shared table styling for the modern pages.
    internal static void ModernGrid(DataGridView grid)
    {
        Grid(grid);
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = Px(grid, 40);
        grid.RowTemplate.Height = Px(grid, 40);
        grid.DefaultCellStyle.Padding = new Padding(Px(grid, 6), 0, Px(grid, 6), 0);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(Px(grid, 6), 0, Px(grid, 6), 0);
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9);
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
            // Margin for fill-mode rounding and cell padding, so the last visible column is never cut off.
            int available = grid.ClientSize.Width - Px(grid, 24);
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

    // Light styling for small modal editor dialogs.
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
        Text = text, ForeColor = Text, AutoSize = true, UseMnemonic = false,
        Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
        Margin = new Padding(3, 5, 3, 5)
    };
    internal static Label EmptyState(string text) => new()
    {
        Text = text, ForeColor = Muted, BackColor = Color.Transparent, Dock = DockStyle.Fill, UseMnemonic = false,
        TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 10), Visible = false
    };

    internal enum ButtonKind { Primary, Secondary, Danger }

    internal static Button Button(string text, bool primary = false)
    {
        var button = new Button { Text = text, Height = 39, MinimumSize = new Size(116, 39), AutoSize = true, Margin = new Padding(5) };
        StyleButton(button, primary ? ButtonKind.Primary : ButtonKind.Secondary);
        return button;
    }

    // One button style for the whole app. Primary = purple with white text; Secondary = white with a border;
    // Danger = white with red text. Disabled buttons switch to a light grey surface so their text stays readable.
    internal static void StyleButton(Button button, ButtonKind kind)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.Cursor = Cursors.Hand;
        button.UseMnemonic = false;
        button.UseVisualStyleBackColor = false;
        button.Font = new Font("Segoe UI Semibold", 10);
        ButtonKinds.AddOrUpdate(button, kind);   // not Button.Tag: pages use Tag for their own data
        ApplyButtonState(button);
        button.EnabledChanged -= ButtonEnabledChanged;
        button.EnabledChanged += ButtonEnabledChanged;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Button, object> ButtonKinds = new();

    internal static ButtonKind KindOf(Button button) => ButtonKinds.TryGetValue(button, out var k) ? (ButtonKind)k : ButtonKind.Secondary;

    private static void ButtonEnabledChanged(object? sender, EventArgs e) { if (sender is Button b) ApplyButtonState(b); }

    private static void ApplyButtonState(Button button)
    {
        var kind = KindOf(button);
        if (!button.Enabled)
        {
            button.BackColor = DisabledBack;
            button.ForeColor = DisabledText;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = Border;
            button.Cursor = Cursors.Default;
            return;
        }
        button.Cursor = Cursors.Hand;
        bool primary = kind == ButtonKind.Primary;
        button.BackColor = primary ? Accent : Panel;
        button.ForeColor = primary ? OnAccent : kind == ButtonKind.Danger ? Danger : Text;
        button.FlatAppearance.BorderSize = primary ? 0 : 1;
        button.FlatAppearance.BorderColor = kind == ButtonKind.Danger ? Blend(Border, Danger, 0.35f) : Border;
        button.FlatAppearance.MouseOverBackColor = primary ? AccentHover : kind == ButtonKind.Danger ? DangerBg : Hover;
        button.FlatAppearance.MouseDownBackColor = primary ? AccentPressed : Tint;
    }

    internal static void InputStyle(Control control)
    {
        control.BackColor = Input; control.ForeColor = Text;
        control.Font = new Font("Segoe UI", 11);
        control.Margin = new Padding(4, 5, 4, 13);
        if (control is TextBox text) text.BorderStyle = BorderStyle.FixedSingle;
        if (control is ComboBox combo) combo.FlatStyle = FlatStyle.Flat;
    }

    // Base table look: white rows, quiet header, pale purple selection with navy text.
    internal static void Grid(DataGridView grid)
    {
        grid.BackgroundColor = Panel;
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.ReadOnly = true; grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.MultiSelect = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Background;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Background;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Muted;
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9.5f);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
        grid.ColumnHeadersHeight = 42;
        grid.DefaultCellStyle.BackColor = Panel;
        grid.DefaultCellStyle.ForeColor = Text;
        grid.DefaultCellStyle.SelectionBackColor = Tint;
        grid.DefaultCellStyle.SelectionForeColor = Text;
        grid.DefaultCellStyle.Font = new Font("Segoe UI", 10);
        grid.DefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
        grid.AlternatingRowsDefaultCellStyle.BackColor = AltRow;
        grid.AlternatingRowsDefaultCellStyle.SelectionBackColor = Tint;
        grid.AlternatingRowsDefaultCellStyle.SelectionForeColor = Text;
        grid.RowHeadersVisible = false;
        grid.RowTemplate.Height = 37;
        grid.GridColor = Border;
    }

    internal static Panel Banner(string title, string subtitle)
    {
        var panel = new Panel { Dock = DockStyle.Top, Height = 102, BackColor = Background, Padding = new Padding(22) };
        panel.Controls.Add(new Label { Text = title, ForeColor = Text, Font = new Font("Segoe UI", 23, FontStyle.Bold), AutoSize = true, Location = new Point(22, 10), UseMnemonic = false });
        panel.Controls.Add(new Label { Text = subtitle, ForeColor = Muted, Font = new Font("Segoe UI", 10), AutoSize = true, Location = new Point(24, 60), UseMnemonic = false });
        return panel;
    }
}
