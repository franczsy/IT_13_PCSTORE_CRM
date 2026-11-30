using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Net.Http.Headers;
using System.Windows.Forms;

namespace PrintConnect.WinForms
{
    // Phase 10: split sign-in layout from the approved design (purple brand panel + clean form).
    // The designer's email box (textBox1), password box (textBox2) and sign-in button (button1) are reused,
    // and the login / role routing below is unchanged.
    public partial class LoginForm : Form
    {
        private static readonly HttpClient client = ApiClient.Http;

        private readonly GradientPanel brand = new() { Dock = DockStyle.Fill, Radius = 0 };
        private readonly Panel formArea = new() { Dock = DockStyle.Fill, BackColor = CrmTheme.Panel };
        private readonly TableLayoutPanel split = new() { Dock = DockStyle.Fill, BackColor = CrmTheme.Panel, Margin = Padding.Empty };
        private readonly Button togglePassword = new() { Text = "Show", AutoSize = false, Dock = DockStyle.Right, TabStop = true };
        private readonly Label errorLabel = new() { AutoSize = true, Visible = false, Font = new Font("Segoe UI", 9.5f), UseMnemonic = false };
        private readonly BrandArt art = new();
        private readonly Label brandTitle = new() { AutoSize = true, BackColor = Color.Transparent };
        private readonly Label brandTagline = new() { AutoSize = true, BackColor = Color.Transparent };

        private int S(int v) => CrmTheme.Px(this, v);

        public LoginForm()
        {
            InitializeComponent();
            BuildLayout();
        }

        private void BuildLayout()
        {
            SuspendLayout();
            Controls.Clear();
            Text = "PC Store CRM | Sign in";
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = CrmTheme.Panel;
            Font = new Font("Segoe UI", 10);
            ClientSize = new Size(S(940), S(580));
            MinimumSize = new Size(S(480), S(520));

            // ---- Brand panel ----
            brand.Padding = new Padding(S(36));
            var brandCopy = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Color.Transparent };
            brandCopy.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            brandCopy.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            brandCopy.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            brandCopy.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            art.Size = new Size(S(230), S(140));
            art.Margin = new Padding(0, 0, 0, S(24));
            brandTitle.Text = "PC Store CRM";
            brandTitle.ForeColor = Color.White;
            brandTagline.Text = "Sales, inventory, and customer records in one workspace.";
            brandTagline.ForeColor = Color.FromArgb(237, 232, 252);
            brandTagline.Margin = new Padding(S(2), S(6), 0, 0);
            var copy = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, BackColor = Color.Transparent, Margin = Padding.Empty };
            copy.Controls.Add(art);
            copy.Controls.Add(brandTitle);
            copy.Controls.Add(brandTagline);
            brandCopy.Controls.Add(copy, 0, 1);
            brand.Controls.Add(brandCopy);

            // ---- Sign-in form ----
            var form = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = CrmTheme.Panel, Anchor = AnchorStyles.None };
            int width = S(320);
            void Add(Control c, int top = 0) { c.Margin = new Padding(0, top, 0, 0); form.Controls.Add(c); }
            Add(new Label { Text = "Welcome back", AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI", 21, FontStyle.Bold) });
            Add(new Label { Text = "Sign in to your store workspace.", AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 10) }, S(2));

            Add(FieldLabel("Email"), S(22));
            textBox1.PlaceholderText = "name@company.com";
            textBox1.AccessibleName = "Email";
            var emailField = new InputField(textBox1, 42) { Width = width };
            emailField.Controls.Add(Glyph(""));   // mail
            Add(emailField, S(6));

            Add(FieldLabel("Password"), S(14));
            textBox2.UseSystemPasswordChar = true;
            textBox2.PlaceholderText = "Password";
            textBox2.AccessibleName = "Password";
            var passwordField = new InputField(textBox2, 42) { Width = width };
            passwordField.Controls.Add(Glyph(""));   // lock
            togglePassword.Width = S(54);
            togglePassword.FlatStyle = FlatStyle.Flat;
            togglePassword.FlatAppearance.BorderSize = 0;
            togglePassword.FlatAppearance.MouseOverBackColor = CrmTheme.Hover;
            togglePassword.BackColor = CrmTheme.Input;
            togglePassword.ForeColor = CrmTheme.Accent;
            togglePassword.Font = new Font("Segoe UI Semibold", 9.5f);
            togglePassword.Cursor = Cursors.Hand;
            togglePassword.AccessibleName = "Show password";
            togglePassword.Click += (_, _) => TogglePassword();
            passwordField.Controls.Add(togglePassword);
            Add(passwordField, S(6));

            errorLabel.MaximumSize = new Size(width, 0);
            errorLabel.ForeColor = CrmTheme.Danger;
            errorLabel.BackColor = CrmTheme.DangerBg;
            errorLabel.Padding = new Padding(S(8), S(6), S(8), S(6));
            Add(errorLabel, S(12));

            button1.Text = "Sign in  →";
            button1.AutoSize = false;
            button1.Size = new Size(width, S(44));
            CrmTheme.StyleButton(button1, CrmTheme.ButtonKind.Primary);
            button1.Font = new Font("Segoe UI Semibold", 11);
            Add(button1, S(16));
            Add(new Label { Text = "ⓘ  Accounts are created by your administrator.", AutoSize = true, ForeColor = CrmTheme.Muted, Font = new Font("Segoe UI", 9) }, S(10));
            formArea.Controls.Add(form);
            formArea.Resize += (_, _) => form.Location = new Point(Math.Max(S(16), (formArea.ClientSize.Width - form.Width) / 2), Math.Max(S(16), (formArea.ClientSize.Height - form.Height) / 2));

            split.ColumnCount = 2;
            split.RowCount = 1;
            split.Controls.Add(brand, 0, 0);
            split.Controls.Add(formArea, 1, 0);
            Controls.Add(split);
            AcceptButton = button1;
            textBox1.TextChanged += (_, _) => ClearError();
            textBox2.TextChanged += (_, _) => ClearError();
            Resize += (_, _) => ApplyResponsiveLayout();
            Shown += (_, _) => { ClearError(); textBox1.Focus(); };
            VisibleChanged += (_, _) => { if (Visible) ClearError(); };   // back from Sign out
            ApplyResponsiveLayout();
            ResumeLayout(true);
        }

        // Wide: brand panel beside the form. Narrow (< 720 px): a short brand band above the form, art hidden.
        private void ApplyResponsiveLayout()
        {
            bool narrow = ClientSize.Width < S(720);
            split.SuspendLayout();
            split.ColumnStyles.Clear();
            split.RowStyles.Clear();
            if (narrow)
            {
                split.ColumnCount = 1; split.RowCount = 2;
                split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                split.RowStyles.Add(new RowStyle(SizeType.Absolute, S(118)));
                split.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                split.SetCellPosition(brand, new TableLayoutPanelCellPosition(0, 0));
                split.SetCellPosition(formArea, new TableLayoutPanelCellPosition(0, 1));
                brand.Padding = new Padding(S(22), S(14), S(22), S(14));
            }
            else
            {
                split.ColumnCount = 2; split.RowCount = 1;
                split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
                split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
                split.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                split.SetCellPosition(brand, new TableLayoutPanelCellPosition(0, 0));
                split.SetCellPosition(formArea, new TableLayoutPanelCellPosition(1, 0));
                brand.Padding = new Padding(S(36));
            }
            art.Visible = !narrow;
            // Narrow band: smaller title, tagline on one line across the band (nothing clipped).
            brandTitle.Font = new Font("Segoe UI", narrow ? 19 : 28, FontStyle.Bold);
            brandTagline.Font = new Font("Segoe UI", narrow ? 10 : 11);
            brandTagline.MaximumSize = new Size(narrow ? Math.Max(S(200), ClientSize.Width - S(48)) : S(340), 0);
            split.ResumeLayout(true);
        }

        private Label FieldLabel(string text) => new() { Text = text, AutoSize = true, ForeColor = CrmTheme.Text, Font = new Font("Segoe UI Semibold", 9.5f) };

        private Label Glyph(string glyph) => new()
        {
            Text = glyph, Dock = DockStyle.Left, Width = S(24), TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = CrmTheme.Muted, BackColor = CrmTheme.Input, Font = new Font("Segoe MDL2 Assets", 11)
        };

        internal void TogglePassword()
        {
            bool show = textBox2.UseSystemPasswordChar;
            textBox2.UseSystemPasswordChar = !show;
            togglePassword.Text = show ? "Hide" : "Show";
            togglePassword.AccessibleName = show ? "Hide password" : "Show password";
            textBox2.Focus();
            textBox2.SelectionStart = textBox2.TextLength;
        }

        internal void ShowError(string message)
        {
            errorLabel.Text = "⚠  " + message;
            errorLabel.Visible = true;
        }

        private void ClearError() { errorLabel.Visible = false; errorLabel.Text = ""; }

        private async void button1_Click(object sender, EventArgs e)
        {
            var email = textBox1.Text.Trim();
            if (email.Length == 0 || textBox2.Text.Length == 0)
            {
                ShowError(email.Length == 0 ? "Enter your email address." : "Enter your password.");
                (email.Length == 0 ? textBox1 : textBox2).Focus();
                return;
            }
            try
            {
                button1.Enabled = false;
                button1.Text = "Signing in…";
                ClearError();
                ApiClient.Logout();
                var loginData = new { email, password = textBox2.Text };
                textBox2.Clear();
                using var response = await client.PostAsJsonAsync("login?useCookies=false", loginData);
                if (response.IsSuccessStatusCode)
                {
                    using (var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync()))
                    {
                        if (!payload.RootElement.TryGetProperty("accessToken", out var tokenElement))
                            throw new InvalidOperationException("Login did not return an access token.");
                        var token = tokenElement.GetString();
                        if (string.IsNullOrWhiteSpace(token))
                            throw new InvalidOperationException("The API returned an empty access token.");
                        ApiClient.Http.DefaultRequestHeaders.Authorization =
                            new AuthenticationHeaderValue("Bearer", token);
                    }
                    await ApiClient.EnsureLoggedInAsync();
                    // Phase 8A: resolve company and role from the server.
                    await ApiClient.LoadSessionAsync();
                    Form mainForm = ApiClient.IsSuperAdmin ? new PlatformAdminForm(this) : new DashboardForm(this);
                    mainForm.Show();
                    Hide();
                }
                else
                {
                    // Phase 9: only a 401 means wrong credentials; server/database problems say so instead.
                    ShowError(await ApiClient.DescribeFailureAsync(response,
                        "Incorrect email or password. If your account was deactivated, contact your administrator."));
                    textBox2.Focus();
                }
            }
            catch (Exception ex)
            {
                ApiClient.Logout();
                ShowError(ApiClient.Describe(ex));
            }
            finally
            {
                if (!IsDisposed) { button1.Enabled = true; button1.Text = "Sign in  →"; }
            }
        }

        // This empty method fixes the error you just got!
        private void label2_Click(object sender, EventArgs e)
        {
        }

        // Decorative brand art from the preview: monitor card with a package and a chart chip.
        private sealed class BrandArt : Control
        {
            public BrandArt()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
                AccessibleRole = AccessibleRole.Graphic;
                AccessibleName = "PC Store illustration";
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                float k = DeviceDpi / 96f;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                void Card(RectangleF r, float angle, Color fill, string glyph, Color glyphColor, float glyphSize)
                {
                    var state = g.Save();
                    g.TranslateTransform(r.X + r.Width / 2, r.Y + r.Height / 2);
                    g.RotateTransform(angle);
                    var local = new RectangleF(-r.Width / 2, -r.Height / 2, r.Width, r.Height);
                    using (var path = CrmTheme.RoundedPath(local, 12 * k))
                    using (var brush = new SolidBrush(fill))
                    using (var pen = new Pen(Color.FromArgb(90, Color.White)))
                    { g.FillPath(brush, path); g.DrawPath(pen, path); }
                    using var font = new Font("Segoe MDL2 Assets", glyphSize * k, GraphicsUnit.Pixel);
                    var size = g.MeasureString(glyph, font);
                    using var glyphBrush = new SolidBrush(glyphColor);
                    g.DrawString(glyph, font, glyphBrush, -size.Width / 2, -size.Height / 2);
                    g.Restore(state);
                }
                Card(new RectangleF(40 * k, 14 * k, 132 * k, 96 * k), -7, Color.FromArgb(36, Color.White), "", Color.White, 46);
                Card(new RectangleF(2 * k, 72 * k, 54 * k, 54 * k), 6, Color.FromArgb(36, Color.White), "", Color.White, 22);
                Card(new RectangleF(160 * k, 4 * k, 54 * k, 54 * k), 9, CrmTheme.Tint, "", CrmTheme.Accent, 22);
            }
        }
    }
}
