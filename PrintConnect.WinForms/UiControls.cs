using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace PrintConnect.WinForms;

// Native GDI+ building blocks for the modern look. No third-party packages.

/// <summary>Panel with anti-aliased rounded corners and a thin border.</summary>
internal class RoundedCard : Panel
{
    private Color borderColor = CrmTheme.Border;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Radius { get; set; } = 12;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor { get => borderColor; set { borderColor = value; Invalidate(); } }

    public RoundedCard()
    {
        DoubleBuffered = true;
        BackColor = CrmTheme.Panel;
        ResizeRedraw = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? CrmTheme.Background);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0.5f, 0.5f, Width - 2, Height - 2);
        using var path = CrmTheme.RoundedPath(rect, Radius * DeviceDpi / 96f);
        using var fill = new SolidBrush(BackColor);
        using var border = new Pen(borderColor);
        g.FillPath(fill, path);
        g.DrawPath(border, path);
    }
}

/// <summary>Small tinted rounded square holding an icon glyph.</summary>
internal sealed class IconBadge : Control
{
    private const string IconFont = "Segoe MDL2 Assets";
    private readonly string glyph;
    private readonly bool symbolFont;
    private readonly Color accent;

    public IconBadge(string glyph, Color accent, bool symbolFont = true)
    {
        this.glyph = glyph; this.accent = accent; this.symbolFont = symbolFont;
        DoubleBuffered = true;
        SetStyle(ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0, 0, Width - 1, Height - 1);
        using var path = CrmTheme.RoundedPath(rect, 9f * DeviceDpi / 96f);
        using var fill = new SolidBrush(CrmTheme.Blend(Color.White, accent, 0.12f));   // pale tint of the accent
        g.FillPath(fill, path);
        using var font = symbolFont ? new Font(IconFont, Height * 0.46f, GraphicsUnit.Pixel)
                                    : new Font("Segoe UI", Height * 0.40f, FontStyle.Bold, GraphicsUnit.Pixel);
        TextRenderer.DrawText(g, glyph, font, new Rectangle(0, 0, Width, Height), accent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

/// <summary>Owner-drawn sidebar entry with icon, hover and active states.</summary>
internal sealed class NavButton : Button
{
    private bool hover;
    private bool active;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Glyph { get; set; } = "";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Active { get => active; set { if (active == value) return; active = value; Invalidate(); } }

    public NavButton()
    {
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint |ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? CrmTheme.Sidebar);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = DeviceDpi / 96f;
        var rect = new RectangleF(0, 0, Width - 1, Height - 1);
        rect.Inflate(-2 * k, -2 * k);
        // Light rail: active = pale purple with a purple accent bar and purple text; hover = faint purple.
        if (active || hover)
        {
            using var path = CrmTheme.RoundedPath(rect, 8 * k);
            using var fill = new SolidBrush(active ? CrmTheme.Tint : CrmTheme.Hover);
            g.FillPath(fill, path);
        }
        if (active)
        {
            using var bar = new SolidBrush(CrmTheme.Accent);
            using var barPath = CrmTheme.RoundedPath(new RectangleF(0, Height * 0.22f, 4 * k, Height * 0.56f), 2 * k);
            g.FillPath(bar, barPath);
        }
        var color = active ? CrmTheme.Accent : hover ? CrmTheme.Text : CrmTheme.Muted;
        int iconBox = (int)(42 * k);
        using (var icon = new Font("Segoe MDL2 Assets", 15 * k, GraphicsUnit.Pixel))
            TextRenderer.DrawText(g, Glyph, icon, new Rectangle((int)(8 * k), 0, iconBox, Height), color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        using (var font = new Font(active ? "Segoe UI Semibold" : "Segoe UI", 10f))
            TextRenderer.DrawText(g, Text, font, new Rectangle((int)(8 * k) + iconBox, 0, Width - iconBox - (int)(14 * k), Height), color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding |
                TextFormatFlags.NoPrefix); // Phase 8D: show "&" literally ("Returns & Rejections")
        if (Focused && ShowFocusCues)
        {
            using var pen = new Pen(CrmTheme.Accent) { DashStyle = DashStyle.Dot };
            using var path = CrmTheme.RoundedPath(rect, 10 * k);
            g.DrawPath(pen, path);
        }
    }
}

/// <summary>
/// Thin dark scrollbar drawn with GDI+. It drives a DataGridView or ListBox whose native
/// scrollbar is hidden, so no Win32 hooks or scrollbar recolouring are needed.
/// </summary>
internal sealed class DarkScrollBar : Control
{
    private int total, visible, value;
    private bool hover, dragging;
    private float dragOffset;

    public event EventHandler? ValueChanged;

    /// <summary>Re-reads the target's scroll position (call after changing its items).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action? Resync { get; private set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Value => value;

    private int MaxValue => Math.Max(0, total - visible);
    private bool Scrollable => visible > 0 && total > visible;
    private int Px(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    public DarkScrollBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = CrmTheme.Panel;
        Dock = DockStyle.Right;
        Width = Px(12);
        TabStop = false;
    }

    public void SetRange(int totalItems, int visibleItems, int first)
    {
        totalItems = Math.Max(0, totalItems);
        visibleItems = Math.Max(1, visibleItems);
        first = Math.Clamp(first, 0, Math.Max(0, totalItems - visibleItems));
        if (totalItems == total && visibleItems == visible && first == value) return;
        total = totalItems; visible = visibleItems; value = first;
        Invalidate();
    }

    public void ScrollBy(int delta) => SetValue(value + delta);

    private void SetValue(int v)
    {
        v = Math.Clamp(v, 0, MaxValue);
        if (v == value) return;
        value = v;
        Invalidate();
        ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    private static int WheelStep(MouseEventArgs e) =>
        -Math.Sign(e.Delta) * Math.Clamp(SystemInformation.MouseWheelScrollLines, 1, 10);

    private RectangleF Track => new(0, Px(4), Width, Math.Max(1, Height - Px(8)));

    private RectangleF Thumb()
    {
        var t = Track;
        float h = Math.Min(t.Height, Math.Max(Px(28), t.Height * visible / Math.Max(1f, total)));
        float y = t.Top + (t.Height - h) * (MaxValue == 0 ? 0 : value / (float)MaxValue);
        float w = (hover || dragging) ? Px(8) : Px(6);
        return new RectangleF((Width - w) / 2f, y, w, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? BackColor);
        if (!Scrollable) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var t = Track;
        float tw = Px(6);
        using (var trackPath = CrmTheme.RoundedPath(new RectangleF((Width - tw) / 2f, t.Top, tw, t.Height), tw / 2))
        using (var trackBrush = new SolidBrush(CrmTheme.Background)) g.FillPath(trackBrush, trackPath);
        var thumb = Thumb();
        using var thumbPath = CrmTheme.RoundedPath(thumb, thumb.Width / 2);
        using var thumbBrush = new SolidBrush(dragging ? CrmTheme.Accent : hover ? CrmTheme.Muted : Color.FromArgb(196, 205, 220));   // light thumb
        g.FillPath(thumbBrush, thumbPath);
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Scrollable || e.Button != MouseButtons.Left) return;
        var thumb = Thumb();
        if (e.Y >= thumb.Top && e.Y <= thumb.Bottom) { dragging = true; dragOffset = e.Y - thumb.Top; Capture = true; Invalidate(); }
        else SetValue(value + (e.Y < thumb.Top ? -visible : visible));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!dragging) return;
        var t = Track;
        var thumb = Thumb();
        float room = Math.Max(1, t.Height - thumb.Height);
        SetValue((int)Math.Round((e.Y - dragOffset - t.Top) / room * MaxValue));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!dragging) return;
        dragging = false; Capture = false; Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollBy(WheelStep(e));
    }

    /// <summary>Hides the grid's native scrollbars and lets this bar drive vertical scrolling.</summary>
    public static DarkScrollBar AttachTo(DataGridView grid)
    {
        var bar = new DarkScrollBar();
        grid.ScrollBars = ScrollBars.None;
        void Sync()
        {
            if (grid.IsDisposed) return;
            bar.SetRange(grid.RowCount, grid.DisplayedRowCount(false), Math.Max(0, grid.FirstDisplayedScrollingRowIndex));
        }
        void Later() { if (grid.IsHandleCreated && !grid.IsDisposed) grid.BeginInvoke((Action)Sync); }
        bar.Resync = Sync;
        grid.Scroll += (_, _) => Sync();
        grid.DataBindingComplete += (_, _) => Later();
        grid.RowsAdded += (_, _) => Later();
        grid.RowsRemoved += (_, _) => Later();
        grid.SizeChanged += (_, _) => Later();
        grid.CurrentCellChanged += (_, _) => Later();   // keyboard navigation scrolls the grid
        grid.MouseWheel += (_, e) =>
        {
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            bar.ScrollBy(WheelStep(e));
        };
        bar.ValueChanged += (_, _) =>
        {
            if (grid.RowCount == 0) return;
            try { grid.FirstDisplayedScrollingRowIndex = Math.Min(bar.Value, grid.RowCount - 1); }
            catch (InvalidOperationException) { }
            Sync();
        };
        return bar;
    }

    /// <summary>Lets this bar drive a ListBox (use ThemedListBox so no native bar is drawn).</summary>
    public static DarkScrollBar AttachTo(ListBox list)
    {
        var bar = new DarkScrollBar();
        void Sync()
        {
            if (list.IsDisposed) return;
            bar.SetRange(list.Items.Count, list.ClientSize.Height / Math.Max(1, list.ItemHeight), list.TopIndex);
        }
        void Later() { if (list.IsHandleCreated && !list.IsDisposed) list.BeginInvoke((Action)Sync); }
        bar.Resync = Sync;
        list.SizeChanged += (_, _) => Later();
        list.SelectedIndexChanged += (_, _) => Later();
        list.KeyUp += (_, _) => Later();
        list.MouseWheel += (_, e) =>
        {
            if (e is HandledMouseEventArgs handled) handled.Handled = true;
            bar.ScrollBy(WheelStep(e));
        };
        bar.ValueChanged += (_, _) =>
        {
            if (list.Items.Count > 0) list.TopIndex = Math.Min(bar.Value, list.Items.Count - 1);
            Sync();
        };
        return bar;
    }
}

/// <summary>ListBox created without the native (white) scrollbar; pair it with a DarkScrollBar.</summary>
internal sealed class ThemedListBox : ListBox
{
    private const int WS_VSCROLL = 0x00200000;
    private const int WS_HSCROLL = 0x00100000;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style &= ~(WS_VSCROLL | WS_HSCROLL);
            return cp;
        }
    }
}

/// <summary>Phase 10: rounded panel with the brand gradient (deep purple to purple), e.g. the Stock watch banner.</summary>
internal sealed class GradientPanel : Panel
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int Radius { get; set; } = 10;

    public GradientPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = CrmTheme.AccentDeep;
        ForeColor = Color.White;
    }

    // Painted in OnPaintBackground so transparent child labels show the gradient behind them.
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? CrmTheme.Background);
        if (Width <= 1 || Height <= 1) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0, 0, Width - 1, Height - 1);
        using var path = CrmTheme.RoundedPath(rect, Radius * DeviceDpi / 96f);
        using var brush = new LinearGradientBrush(new Rectangle(0, 0, Width, Height), CrmTheme.AccentDeep, CrmTheme.Accent, 24f);
        g.FillPath(brush, path);
    }
}

/// <summary>Phase 10: thin stock meter (on hand compared with the reorder level).</summary>
internal sealed class StockMeter : Control
{
    private float fraction;
    private Color fill = CrmTheme.Accent;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float Fraction { get => fraction; set { fraction = Math.Clamp(value, 0f, 1f); Invalidate(); } }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color Fill { get => fill; set { fill = value; Invalidate(); } }

    public StockMeter()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = (int)Math.Round(6 * DeviceDpi / 96.0);
        AccessibleRole = AccessibleRole.ProgressBar;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? CrmTheme.Background);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float r = Height / 2f;
        using (var track = CrmTheme.RoundedPath(new RectangleF(0, 0, Width - 1, Height - 1), r))
        using (var trackBrush = new SolidBrush(CrmTheme.Border)) g.FillPath(trackBrush, track);
        if (fraction <= 0) return;
        using var bar = CrmTheme.RoundedPath(new RectangleF(0, 0, Math.Max(Height, (Width - 1) * fraction), Height - 1), r);
        using var barBrush = new SolidBrush(fill);
        g.FillPath(barBrush, bar);
    }
}

/// <summary>
/// Phase 10: optional 1-5 star rating input. Click a star to rate, click the same star again (or press Delete)
/// to clear. Keyboard: Left/Right, 1-5. Value null = not rated.
/// </summary>
internal sealed class StarRating : Control
{
    private int? value;
    private int hover;
    internal static readonly Color StarColor = Color.FromArgb(202, 111, 13);   // amber, readable on white

    public event EventHandler? ValueChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int? Value
    {
        get => value;
        set
        {
            var next = value is >= 1 and <= 5 ? value : null;
            if (next == this.value) return;
            this.value = next;
            Invalidate();
            AccessibleDescription = Describe(next);
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal static string Describe(int? rating) => rating is int r ? $"{r} of 5 stars" : "Not rated";
    internal static string Stars(int? rating) => rating is int r ? new string('★', r) + new string('☆', 5 - r) : "";

    public StarRating()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.Slider;
        AccessibleName = "Customer rating";
        AccessibleDescription = Describe(null);
        Height = (int)Math.Round(34 * DeviceDpi / 96.0);
        Width = (int)Math.Round(300 * DeviceDpi / 96.0);
    }

    private float StarSize => Height * 0.82f;
    private int StarAt(int x) { int i = (int)(x / (StarSize + 4)) + 1; return i is >= 1 and <= 5 ? i : 0; }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int s = StarAt(e.X); if (s != hover) { hover = s; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = 0; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        int s = StarAt(e.X);
        if (s > 0) Value = Value == s ? null : s;
    }
    protected override bool IsInputKey(Keys keyData) => keyData is Keys.Left or Keys.Right || base.IsInputKey(keyData);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Right) Value = Math.Min(5, (Value ?? 0) + 1);
        else if (e.KeyCode == Keys.Left) Value = (Value ?? 0) <= 1 ? null : Value - 1;
        else if (e.KeyCode is Keys.Delete or Keys.Back or Keys.D0 or Keys.NumPad0) Value = null;
        else if (e.KeyCode is >= Keys.D1 and <= Keys.D5) Value = e.KeyCode - Keys.D0;
        else if (e.KeyCode is >= Keys.NumPad1 and <= Keys.NumPad5) Value = e.KeyCode - Keys.NumPad0;
    }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? CrmTheme.Panel);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        int shown = hover > 0 ? hover : value ?? 0;
        using var font = new Font("Segoe UI Symbol", StarSize * 0.78f, GraphicsUnit.Pixel);
        for (int i = 1; i <= 5; i++)
        {
            var rect = new RectangleF((i - 1) * (StarSize + 4), (Height - StarSize) / 2f, StarSize, StarSize);
            TextRenderer.DrawText(g, i <= shown ? "★" : "☆", font, Rectangle.Round(rect),
                i <= shown ? StarColor : CrmTheme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        float textX = 5 * (StarSize + 4) + 6;
        using var caption = new Font("Segoe UI", 9.5f);
        TextRenderer.DrawText(g, hover > 0 ? Describe(hover) : Describe(value) + (value is null ? "" : "  ·  click again to clear"), caption,
            new Rectangle((int)textX, 0, Math.Max(0, Width - (int)textX), Height), CrmTheme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        if (Focused && ShowFocusCues)
        {
            using var pen = new Pen(CrmTheme.Accent) { DashStyle = DashStyle.Dot };
            g.DrawRectangle(pen, 0, 0, (int)(5 * (StarSize + 4)), Height - 1);
        }
    }
}

/// <summary>Rounded input wrapper for an existing TextBox: focus (blue) and error (red) borders.</summary>
internal sealed class InputField : RoundedCard
{
    private readonly TextBox input;
    private bool hasError;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool HasError { get => hasError; set { hasError = value; UpdateBorder(); } }

    public InputField(TextBox input, int heightPx = 40)
    {
        int Px(int v) => (int)Math.Round(v * DeviceDpi / 96.0);
        this.input = input;
        BackColor = CrmTheme.Input;
        Radius = 9;
        Cursor = Cursors.IBeam;
        Padding = input.Multiline ? new Padding(Px(12), Px(10), Px(8), Px(8)) : new Padding(Px(12), Px(10), Px(10), Px(4));
        input.BorderStyle = BorderStyle.None;
        input.BackColor = CrmTheme.Input;
        input.ForeColor = CrmTheme.Text;
        input.Font = new Font("Segoe UI", 10.5f);
        input.Dock = DockStyle.Fill;
        input.Margin = Padding.Empty;
        Controls.Add(input);
        Height = Px(heightPx);
        input.GotFocus += (_, _) => UpdateBorder();
        input.LostFocus += (_, _) => UpdateBorder();
        input.TextChanged += (_, _) => { if (hasError && input.Text.Trim().Length > 0) HasError = false; };
        Click += (_, _) => input.Focus();
    }

    private void UpdateBorder() => BorderColor = hasError ? CrmTheme.Danger : input.Focused ? CrmTheme.Accent : CrmTheme.Border;
}

/// <summary>Rounded search box: magnifier glyph + borderless TextBox. Wraps an existing TextBox.</summary>
internal sealed class SearchField : RoundedCard
{
    public SearchField(TextBox input)
    {
        int Px(int v) => (int)Math.Round(v * DeviceDpi / 96.0);
        BackColor = CrmTheme.Input;
        Radius = 10;
        Cursor = Cursors.IBeam;
        Padding = new Padding(Px(38), Px(9), Px(10), Px(5));
        input.BorderStyle = BorderStyle.None;
        input.BackColor = CrmTheme.Input;
        input.ForeColor = CrmTheme.Text;
        input.Font = new Font("Segoe UI", 10.5f);
        input.Dock = DockStyle.Fill;
        input.Margin = Padding.Empty;
        Controls.Add(input);
        Height = Px(40);
        input.GotFocus += (_, _) => BorderColor = CrmTheme.Accent;
        input.LostFocus += (_, _) => BorderColor = CrmTheme.Border;
        Click += (_, _) => input.Focus();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        float k = DeviceDpi / 96f;
        using var icon = new Font("Segoe MDL2 Assets", 13 * k, GraphicsUnit.Pixel);
        TextRenderer.DrawText(e.Graphics, "", icon, new Rectangle((int)(10 * k), 0, (int)(22 * k), Height), CrmTheme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}
