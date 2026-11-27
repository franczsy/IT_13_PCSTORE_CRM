using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace PrintConnect.WinForms;

// Shared client-side filter UI. Filters only narrow down rows the page already received from the API;
// no new endpoints, and the original row order is preserved by the pages.

/// <summary>Wrapping row of labelled filters with a Reset button (and optional Apply button).</summary>
internal sealed class FilterBar : FlowLayoutPanel
{
    private readonly List<Action> resetters = new();
    private bool suppress;

    /// <summary>Raised when any live filter changes (not raised for Apply-mode pages until Apply).</summary>
    public event EventHandler? FiltersChanged;

    private int Px(int v) => (int)Math.Round(v * DeviceDpi / 96.0);

    public FilterBar()
    {
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        WrapContents = true;
        FlowDirection = FlowDirection.LeftToRight;
        BackColor = CrmTheme.Panel;
        Margin = Padding.Empty;
        Padding = new Padding(0, Px(8), 0, Px(4));
    }

    internal void Raise() { if (!suppress) FiltersChanged?.Invoke(this, EventArgs.Empty); }

    /// <summary>Adds a caption + controls as one group that wraps as a unit.</summary>
    internal FlowLayoutPanel Group(string caption, params Control[] controls)
    {
        var group = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, Px(16), Px(8)), BackColor = BackColor };
        group.Controls.Add(new Label
        {
            Text = caption.ToUpperInvariant(), AutoSize = true, ForeColor = CrmTheme.Muted, BackColor = BackColor,
            Font = new Font("Segoe UI", 8, FontStyle.Bold), Margin = new Padding(0, Px(10), Px(8), 0)
        });
        foreach (var c in controls) { c.Margin = new Padding(0, 0, Px(6), 0); group.Controls.Add(c); }
        Controls.Add(group);
        return group;
    }

    /// <summary>Dropdown filter; option 0 is the "all" choice.</summary>
    internal ComboBox AddChoice(string caption, IEnumerable<string> options, int widthPx = 150)
    {
        var combo = new ComboBox();
        CrmTheme.StyleDropDown(combo);
        combo.ItemHeight = Px(28);
        combo.Width = Px(widthPx);
        combo.Items.AddRange(options.Cast<object>().ToArray());
        if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        combo.SelectedIndexChanged += (_, _) => Raise();
        resetters.Add(() => { if (combo.Items.Count > 0) combo.SelectedIndex = 0; });
        Group(caption, combo);
        return combo;
    }

    /// <summary>Replaces a dropdown's options (e.g. statuses found in the data), keeping the current choice when possible.</summary>
    internal void SetChoices(ComboBox combo, IEnumerable<string> options)
    {
        var current = combo.SelectedItem?.ToString();
        var list = options.ToList();
        if (combo.Items.Cast<object>().Select(o => o.ToString()).SequenceEqual(list)) return;
        suppress = true;
        combo.Items.Clear();
        combo.Items.AddRange(list.Cast<object>().ToArray());
        int index = current == null ? 0 : list.IndexOf(current);
        combo.SelectedIndex = index < 0 ? 0 : index;
        suppress = false;
    }

    internal DateRangeFilter AddDateRange(string caption = "Date")
    {
        var range = new DateRangeFilter(this);
        Group(caption, range.Preset, range.From, range.To);
        resetters.Add(range.Reset);
        return range;
    }

    internal NumberRangeFilter AddNumberRange(string caption, string unit = "₱")
    {
        var range = new NumberRangeFilter(this, unit);
        Group(caption, range.MinField, range.Dash, range.MaxField);
        resetters.Add(range.Reset);
        return range;
    }

    /// <summary>Also clears an external control (e.g. the page's search box) on Reset.</summary>
    internal void AddResetAction(Action action) => resetters.Add(action);

    internal Button AddButton(string text, bool primary, Action click)
    {
        var button = CrmTheme.Button(text, primary);
        button.AutoSize = false;
        button.MinimumSize = Size.Empty;
        button.Size = new Size(Px(primary ? 96 : 130), Px(36));
        button.Margin = new Padding(0, 0, Px(8), Px(8));
        button.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        button.Click += (_, _) => click();
        Controls.Add(button);
        return button;
    }

    /// <summary>Reset every filter to "All". Raises FiltersChanged once (live mode).</summary>
    internal Button AddResetButton(Action? afterReset = null) => AddButton("↺  Reset Filters", false, () =>
    {
        ResetAll();
        Raise();
        afterReset?.Invoke();
    });

    internal void ResetAll()
    {
        suppress = true;
        foreach (var reset in resetters) reset();
        suppress = false;
    }
}

/// <summary>Date filter: preset list (default "All time") plus a custom From/To range.</summary>
internal sealed class DateRangeFilter
{
    private static readonly string[] Presets = { "All time", "Today", "Last 7 days", "Last 30 days", "Last 90 days", "This year", "Custom range…" };
    private const int Custom = 6;
    private readonly FilterBar owner;
    private bool customTouched;

    public ComboBox Preset { get; } = new();
    public DateTimePicker From { get; } = new();
    public DateTimePicker To { get; } = new();

    public DateRangeFilter(FilterBar owner)
    {
        this.owner = owner;
        CrmTheme.StyleDropDown(Preset);
        Preset.ItemHeight = CrmTheme.Px(owner, 28);
        Preset.Width = CrmTheme.Px(owner, 140);
        Preset.Items.AddRange(Presets);
        Preset.SelectedIndex = 0;
        foreach (var picker in new[] { From, To })
        {
            picker.Format = DateTimePickerFormat.Custom;
            picker.CustomFormat = "MMM d, yyyy";
            picker.Width = CrmTheme.Px(owner, 126);
            picker.Font = new Font("Segoe UI", 10);
            picker.CalendarMonthBackground = CrmTheme.Panel;
            picker.CalendarForeColor = CrmTheme.Text;
            picker.CalendarTitleBackColor = CrmTheme.Header;
            picker.CalendarTitleForeColor = CrmTheme.Text;
            picker.CalendarTrailingForeColor = CrmTheme.Muted;
            picker.Visible = false;
            picker.ValueChanged += (_, _) => { customTouched = true; if (Preset.SelectedIndex == Custom) owner.Raise(); };
        }
        From.Value = DateTime.Today.AddDays(-30);
        To.Value = DateTime.Today;
        customTouched = false;
        Preset.SelectedIndexChanged += (_, _) =>
        {
            bool custom = Preset.SelectedIndex == Custom;
            From.Visible = custom; To.Visible = custom;
            owner.Raise();
        };
    }

    public bool IsActive => Preset.SelectedIndex > 0;

    /// <summary>Pre-fills the custom range with the real data range (until the user edits it).</summary>
    public void SuggestRange(IEnumerable<DateTime> dates)
    {
        if (customTouched) return;
        var valid = dates.Where(d => d != DateTime.MinValue).ToList();
        if (valid.Count == 0) return;
        From.Value = valid.Min().Date;
        To.Value = valid.Max().Date;
        customTouched = false;
    }

    public bool Matches(DateTime value) => MatchesWith(Preset.SelectedIndex, From.Value.Date, To.Value.Date, value);

    /// <summary>Freezes the current selection (for pages with an Apply button).</summary>
    public Func<DateTime, bool> Snapshot()
    {
        int preset = Preset.SelectedIndex;
        var from = From.Value.Date;
        var to = To.Value.Date;
        return v => MatchesWith(preset, from, to, v);
    }

    private static bool MatchesWith(int preset, DateTime from, DateTime to, DateTime value)
    {
        if (preset <= 0) return true;
        if (value == DateTime.MinValue) return false;
        var d = value.Date;
        var today = DateTime.Today;
        return preset switch
        {
            1 => d == today,
            2 => d >= today.AddDays(-6) && d <= today,
            3 => d >= today.AddDays(-29) && d <= today,
            4 => d >= today.AddDays(-89) && d <= today,
            5 => d.Year == today.Year,
            Custom => d >= from && d <= to,
            _ => true,
        };
    }

    public string Describe() => Preset.SelectedIndex == Custom
        ? $"{From.Value:MMM d, yyyy} – {To.Value:MMM d, yyyy}"
        : Presets[Math.Max(0, Preset.SelectedIndex)];

    public void Reset()
    {
        Preset.SelectedIndex = 0;
        From.Visible = To.Visible = false;
    }
}

/// <summary>Min / max number filter (e.g. ₱ price or order amount). Invalid input is flagged and ignored.</summary>
internal sealed class NumberRangeFilter
{
    public TextBox Min { get; } = new() { PlaceholderText = "Min" };
    public TextBox Max { get; } = new() { PlaceholderText = "Max" };
    public InputField MinField { get; }
    public InputField MaxField { get; }
    public Label Dash { get; } = new() { Text = "–", AutoSize = true, ForeColor = CrmTheme.Muted };

    public NumberRangeFilter(FilterBar owner, string unit)
    {
        Min.PlaceholderText = $"Min {unit}".Trim();
        Max.PlaceholderText = $"Max {unit}".Trim();
        MinField = new InputField(Min, 36) { Width = CrmTheme.Px(owner, 104) };
        MaxField = new InputField(Max, 36) { Width = CrmTheme.Px(owner, 104) };
        Dash.Padding = new Padding(0, CrmTheme.Px(owner, 9), 0, 0);
        Min.TextChanged += (_, _) => owner.Raise();
        Max.TextChanged += (_, _) => owner.Raise();
    }

    private static decimal? Parse(TextBox box, InputField field)
    {
        var text = box.Text.Replace("₱", "").Replace(",", "").Trim();
        if (text.Length == 0) { field.HasError = false; return null; }
        bool ok = decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) && value >= 0;
        field.HasError = !ok;
        return ok ? value : null;
    }

    public bool IsActive => Min.Text.Trim().Length > 0 || Max.Text.Trim().Length > 0;

    /// <summary>Returns a predicate for the current bounds (min &gt; max is flagged and ignored).</summary>
    public Func<decimal, bool> Predicate()
    {
        var lo = Parse(Min, MinField);
        var hi = Parse(Max, MaxField);
        if (lo.HasValue && hi.HasValue && lo > hi) { MinField.HasError = MaxField.HasError = true; return _ => true; }
        return v => (!lo.HasValue || v >= lo.Value) && (!hi.HasValue || v <= hi.Value);
    }

    public void Reset() { Min.Clear(); Max.Clear(); MinField.HasError = MaxField.HasError = false; }
}
