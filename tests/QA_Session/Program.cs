using System.Diagnostics;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PrintConnect.infrastructure.Data;
using PrintConnect.WinForms;

// QA session driver. Writes only to PCStoreCRM_QA_* databases; reads the demo master once (to copy the
// existing test login). Credentials are never printed; generated ones are kept in a local file outside the repo.
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Qa.UiErrors.Add($"{e.Exception.GetType().Name}: {e.Exception.Message}");
        var qa = new Qa(args.Length > 0 ? args[0] : "run");
        int code = 1;
        using var driver = new Form { ShowInTaskbar = false, Opacity = 0, Size = new Size(1, 1), StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
        driver.Load += async (_, _) =>
        {
            try { code = await qa.RunAsync(); }
            catch (Exception ex)
            {
                var inner = ex is TargetInvocationException { InnerException: { } i } ? i : ex;
                qa.Log($"ABORTED {inner.GetType().Name}: {inner.Message} @ {inner.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("Qa."))?.Trim()}");
                code = 1;
            }
            finally { await qa.DisposeAsync(); qa.Flush(); driver.Close(); }
        };
        Application.Run(driver);
        return code;
    }
}

internal sealed partial class Qa(string mode) : IAsyncDisposable
{
    internal const string Server = @"(localdb)\MSSQLLocalDB";
    // Overridable so the same harness can target another isolated QA pair (e.g. PCStoreCRM_CodexQA_*).
    internal static readonly string MasterDb = Environment.GetEnvironmentVariable("QA_MASTER_DB") ?? "PCStoreCRM_QA_Master";
    internal static readonly string TenantDb = Environment.GetEnvironmentVariable("QA_TENANT_DB") ?? "PCStoreCRM_QA_Tenant";
    internal const string Tenant2Db = "PCStoreCRM_QA_Tenant2";
    internal const string Root = @"C:\Users\franc\IT13_TestData\qa_session";
    internal const string ApiDll = @"C:\Users\franc\IT_13_PCSTORE_CRM\Printcconnect.api\bin\Debug\net10.0\Printcconnect.api.dll";
    internal static readonly List<string> UiErrors = new();
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly List<string> log = new();
    private readonly List<(string Area, string Check, string Expected, string Observed, string Result)> rows = new();
    private Process? api;
    private readonly DateTime started = DateTime.Now;

    internal void Log(string line) { var s = $"[{(DateTime.Now - started):mm\\:ss}] {line}"; log.Add(s); Console.WriteLine(s); }

    internal void Record(string area, string check, object? expected, object? observed, bool? pass = null, string? result = null)
    {
        var e = expected?.ToString() ?? ""; var o = observed?.ToString() ?? "";
        var r = result ?? ((pass ?? e == o) ? "Passed" : "Failed");
        rows.Add((area, check, e, o, r));
        Console.WriteLine($"{r.ToUpperInvariant(),-8} {area}: {check}  expected=[{e}] observed=[{o}]");
    }

    internal void Flush()
    {
        Directory.CreateDirectory(Root);
        var md = new StringBuilder($"# QA results ({mode}) {DateTime.Now:yyyy-MM-dd HH:mm}\n\n| Area | Check | Expected | Observed | Result |\n|---|---|---|---|---|\n");
        foreach (var r in rows) md.AppendLine($"| {r.Area} | {r.Check} | {r.Expected.Replace("|", "/")} | {r.Observed.Replace("|", "/")} | {r.Result} |");
        if (UiErrors.Count > 0) md.AppendLine("\nUI-thread exceptions:\n" + string.Join("\n", UiErrors.Select(e => "- " + e)));
        md.AppendLine("\n## Log\n```\n" + string.Join("\n", log) + "\n```");
        File.WriteAllText(Path.Combine(Root, $"results_{mode}.md"), md.ToString());
    }

    public async Task<int> RunAsync()
    {
        Directory.CreateDirectory(Path.Combine(Root, "screens"));
        switch (mode)
        {
            case "setup": await SetupAsync(); break;
            case "run": await StartApiAsync(); await WorkflowAsync(); break;
            case "verify": await StartApiAsync(); await VerifyAfterRestartAsync(); break;
            case "retest": await StartApiAsync(); await RetestAsync(); break;
            case "roles": await StartApiAsync(); await RolesAsync(); break;
            case "extra": await StartApiAsync(); await ExtraAsync(); break;
            case "leads": await StartApiAsync(); await LeadsAsync(); break;
            case "returnsui": await StartApiAsync(); await ReturnsUiAsync(); break;
            case "returnsfix": await StartApiAsync(); await ReturnsFixAsync(); break;
            case "returnsview": await StartApiAsync(); await ReturnsViewAsync(); break;
        }
        if (UiErrors.Count > 0) Record("UI", "No unhandled UI-thread exceptions", 0, UiErrors.Count);
        return rows.Any(r => r.Result == "Failed") ? 1 : 0;
    }

    // ---------------- setup: QA databases + preserved test login ----------------
    private async Task SetupAsync()
    {
        foreach (var db in new[] { MasterDb, TenantDb, Tenant2Db })
            if (await ScalarAsync("master", $"SELECT COUNT(*) FROM sys.databases WHERE name = N'{db}'") is int n && n > 0)
                throw new InvalidOperationException($"{db} already exists; refusing to overwrite.");
        var dir = Path.Combine(Root, "db");
        Directory.CreateDirectory(dir);
        foreach (var db in new[] { MasterDb, TenantDb, Tenant2Db })
            await ExecAsync("master", $"CREATE DATABASE [{db}] ON PRIMARY (NAME=N'{db}', FILENAME=N'{Path.Combine(dir, db + ".mdf")}') LOG ON (NAME=N'{db}_log', FILENAME=N'{Path.Combine(dir, db + "_log.ldf")}')");
        await using (var m = new MasterCrmDbContext(new DbContextOptionsBuilder<MasterCrmDbContext>().UseSqlServer(Cs(MasterDb)).Options)) await m.Database.MigrateAsync();
        foreach (var t in new[] { TenantDb, Tenant2Db })
        {
            await using var db = new TenantCrmDbContext(new DbContextOptionsBuilder<TenantCrmDbContext>().UseSqlServer(Cs(t)).Options);
            await db.Database.MigrateAsync();
        }
        Log("QA databases created and migrated: " + string.Join(", ", MasterDb, TenantDb, Tenant2Db));
        var masterMigrations = await ScalarAsync(MasterDb, "SELECT COUNT(*) FROM __EFMigrationsHistory");
        var tenantLatest = await ScalarAsync(TenantDb, "SELECT MAX(MigrationId) FROM __EFMigrationsHistory");
        Record("Setup", "Master migrations applied", 4, masterMigrations);
        Record("Setup", "Tenant at latest migration", "20261130053153_Phase10_ComplaintReviewAndRatings", tenantLatest);

        // Preserve the existing test login (admin@demo.local): copy its user, role link, company and membership.
        // Reads PCStoreCRM_Demo_Master; writes only PCStoreCRM_QA_Master.
        await ExecAsync(MasterDb, $"""
            SET XACT_ABORT ON; BEGIN TRAN;
            INSERT INTO dbo.AspNetUsers SELECT * FROM [PCStoreCRM_Demo_Master].dbo.AspNetUsers WHERE NormalizedEmail = N'ADMIN@DEMO.LOCAL';
            INSERT INTO dbo.AspNetUserRoles SELECT ur.* FROM [PCStoreCRM_Demo_Master].dbo.AspNetUserRoles ur JOIN [PCStoreCRM_Demo_Master].dbo.AspNetUsers u ON u.Id = ur.UserId WHERE u.NormalizedEmail = N'ADMIN@DEMO.LOCAL';
            SET IDENTITY_INSERT dbo.Companies ON;
            INSERT INTO dbo.Companies (CompanyId, CompanyCode, CompanyName, IsActive, CreatedAt)
              SELECT c.CompanyId, c.CompanyCode, c.CompanyName, c.IsActive, c.CreatedAt FROM [PCStoreCRM_Demo_Master].dbo.Companies c
              JOIN [PCStoreCRM_Demo_Master].dbo.CompanyUsers cu ON cu.CompanyId = c.CompanyId JOIN [PCStoreCRM_Demo_Master].dbo.AspNetUsers u ON u.Id = cu.UserId WHERE u.NormalizedEmail = N'ADMIN@DEMO.LOCAL';
            SET IDENTITY_INSERT dbo.Companies OFF;
            INSERT INTO dbo.CompanyDatabases (CompanyId, ServerName, DatabaseName, CredentialKey, IsActive) SELECT CompanyId, N'{Server}', N'{TenantDb}', N'', 1 FROM dbo.Companies;
            INSERT INTO dbo.CompanyUsers (UserId, CompanyId, DisplayName, IsActive, CreatedAt)
              SELECT cu.UserId, cu.CompanyId, cu.DisplayName, cu.IsActive, cu.CreatedAt FROM [PCStoreCRM_Demo_Master].dbo.CompanyUsers cu JOIN [PCStoreCRM_Demo_Master].dbo.AspNetUsers u ON u.Id = cu.UserId WHERE u.NormalizedEmail = N'ADMIN@DEMO.LOCAL';
            COMMIT;
            """);
        var copied = await ScalarAsync(MasterDb, "SELECT CONCAT((SELECT COUNT(*) FROM AspNetUsers), '/', (SELECT COUNT(*) FROM AspNetUserRoles), '/', (SELECT COUNT(*) FROM Companies), '/', (SELECT COUNT(*) FROM CompanyUsers))");
        Record("Setup", "Preserved test login rows (users/roles/companies/members)", "1/1/1/1", copied);
        var business = await ScalarAsync(TenantDb, "SELECT (SELECT COUNT(*) FROM Products)+(SELECT COUNT(*) FROM Customers)+(SELECT COUNT(*) FROM Orders)+(SELECT COUNT(*) FROM Inquiries)+(SELECT COUNT(*) FROM Complaints)");
        Record("Setup", "QA tenant starts with zero business records", 0, business);
    }

    // ---------------- infrastructure ----------------
    internal static string Cs(string db) => new SqlConnectionStringBuilder { DataSource = Server, InitialCatalog = db, IntegratedSecurity = true, TrustServerCertificate = true }.ConnectionString;

    internal static async Task ExecAsync(string db, string sql)
    {
        await using var c = new SqlConnection(Cs(db)); await c.OpenAsync();
        await using var cmd = c.CreateCommand(); cmd.CommandText = sql; await cmd.ExecuteNonQueryAsync();
    }

    internal static async Task<object?> ScalarAsync(string db, string sql)
    {
        await using var c = new SqlConnection(Cs(db)); await c.OpenAsync();
        await using var cmd = c.CreateCommand(); cmd.CommandText = sql;
        var v = await cmd.ExecuteScalarAsync();
        return v is DBNull ? null : v;
    }

    internal static async Task<List<object?[]>> QueryAsync(string db, string sql)
    {
        await using var c = new SqlConnection(Cs(db)); await c.OpenAsync();
        await using var cmd = c.CreateCommand(); cmd.CommandText = sql;
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<object?[]>();
        while (await r.ReadAsync()) { var row = new object?[r.FieldCount]; for (int i = 0; i < r.FieldCount; i++) row[i] = r.IsDBNull(i) ? null : r.GetValue(i); list.Add(row); }
        return list;
    }

    private async Task StartApiAsync()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        http.BaseAddress = new Uri($"http://127.0.0.1:{port}/");
        var info = ApiInfo();
        info.Environment["ASPNETCORE_URLS"] = http.BaseAddress.ToString();
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        info.Environment["Logging__LogLevel__Default"] = "Critical";
        api = Process.Start(info);
        for (int i = 0; i < 150; i++) { try { using var r = await http.GetAsync(""); if (r.IsSuccessStatusCode) break; } catch (HttpRequestException) { } await Task.Delay(150); }
        ApiClient.Http.BaseAddress = http.BaseAddress;
        Log($"API started on {http.BaseAddress} against {MasterDb} (build {File.GetLastWriteTime(ApiDll):yyyy-MM-dd HH:mm})");
    }

    internal ProcessStartInfo ApiInfo()
    {
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(ApiDll)! };
        info.ArgumentList.Add(ApiDll);
        info.Environment["ConnectionStrings__MasterCrm"] = Cs(MasterDb);
        return info;
    }

    public async ValueTask DisposeAsync()
    {
        ApiClient.Logout();
        if (api is { HasExited: false }) { api.Kill(true); await api.WaitForExitAsync(); }
        http.Dispose();
        SqlConnection.ClearAllPools();
    }

    // ---------------- accounts (credentials stay in a local file, never printed) ----------------
    internal sealed record Account(string Email, string Password);
    private Dictionary<string, Account> accounts = new();
    private string AccountsFile => Path.Combine(Root, "qa_accounts.json");

    internal Account Existing()
    {
        var line = File.ReadAllLines(@"C:\Users\franc\IT13_TestData\demo_accounts.txt").First(l => l.TrimStart().StartsWith("Admin "));
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new Account(parts.First(p => p.Contains('@')), parts[^1]);
    }

    internal static Account NewAccount(string role) =>
        new($"qa-{role.ToLowerInvariant()}-{Guid.NewGuid():N}"[..28] + "@qa.local", "Qa#" + Convert.ToHexString(RandomNumberGenerator.GetBytes(9)) + "a7");

    private void SaveAccounts() => File.WriteAllText(AccountsFile, JsonSerializer.Serialize(accounts.ToDictionary(k => k.Key, v => new[] { v.Value.Email, v.Value.Password })));
    private void LoadAccounts()
    {
        if (!File.Exists(AccountsFile)) return;
        accounts = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(AccountsFile))!.ToDictionary(k => k.Key, v => new Account(v.Value[0], v.Value[1]));
    }

    internal async Task<string> TokenAsync(Account a)
    {
        using var r = await http.PostAsJsonAsync("login?useCookies=false", new { email = a.Email, password = a.Password });
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"Sign-in failed for a QA account (HTTP {(int)r.StatusCode}).");
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("accessToken").GetString()!;
    }

    internal async Task<(int Status, JsonElement Body)> CallAsync(string token, HttpMethod method, string path, object? body = null)
    {
        using var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = JsonContent.Create(body);
        using var resp = await http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        JsonElement json = default;
        try { if (text.Length > 0) json = JsonDocument.Parse(text).RootElement.Clone(); } catch (JsonException) { json = JsonDocument.Parse(JsonSerializer.Serialize(text)).RootElement.Clone(); }
        return ((int)resp.StatusCode, json);
    }

    // ---------------- UI helpers ----------------
    internal static T Field<T>(object owner, string name)
    {
        for (var t = owner.GetType(); t is not null; t = t.BaseType)
            if (t.GetField(name, F) is { } f) return (T)f.GetValue(owner)!;
        throw new MissingFieldException(owner.GetType().Name, name);
    }

    internal static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 15000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs) await Task.Delay(100);
    }

    internal static IEnumerable<Control> All(Control root) => root.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(All(c)));

    internal static void OffScreen(Form f) { f.StartPosition = FormStartPosition.Manual; f.Location = new Point(SystemInformation.VirtualScreen.Right + 200, SystemInformation.VirtualScreen.Top + 40); }

    internal void Shot(Form form, string name)
    {
        using var bmp = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
        bmp.Save(Path.Combine(Root, "screens", name + ".png"), ImageFormat.Png);
    }

    internal static Form? Dialog(Func<Form, bool> match) => Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Visible && match(f));

    // Modal dialogs: queue the click (PerformClick would block inside the dialog loop), then wait for the dialog.
    internal static async Task<Form?> OpenModalAsync(Control host, Button button, Func<Form, bool> match)
    {
        host.BeginInvoke(() => button.PerformClick());
        await WaitForAsync(() => Dialog(match) is not null);
        return Dialog(match);
    }

    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint GetDlgItemText(IntPtr h, int id, StringBuilder sb, int n);
    internal static string LastMessageText = "";

    // Visible standard dialog (#32770) owned by THIS process only; title null = any title.
    internal static IntPtr FindOwnDialog(string? title)
    {
        var me = (uint)Environment.ProcessId; IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid != me || !IsWindowVisible(h)) return true;
            var cls = new StringBuilder(64); GetClassName(h, cls, 64);
            if (cls.ToString() != "#32770") return true;
            var t = new StringBuilder(256); GetWindowText(h, t, 256);
            if (title is null || t.ToString() == title) { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    // Closes a MessageBox shown by the app (title "" or null = any); records its text; returns whether one was found.
    internal static async Task<bool> DismissMessageBoxAsync(string? title, int timeoutMs = 8000)
    {
        if (title == "") title = null;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var h = FindOwnDialog(title);
            if (h != IntPtr.Zero)
            {
                var sb = new StringBuilder(2048); GetDlgItemText(h, 0xFFFF, sb, 2048); LastMessageText = sb.ToString();
                PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero); await Task.Delay(300); return true;
            }
            await Task.Delay(100);
        }
        return false;
    }

    internal async Task<DashboardForm> SignInThroughUiAsync(Account account, string shotName)
    {
        ApiClient.Logout();
        var login = new LoginForm();
        OffScreen(login);
        login.Show();
        await Task.Delay(500);
        Field<TextBox>(login, "textBox1").Text = account.Email;
        Field<TextBox>(login, "textBox2").Text = account.Password;
        Field<Button>(login, "button1").PerformClick();
        await WaitForAsync(() => Application.OpenForms.OfType<DashboardForm>().Any(d => d.Visible), 20000);
        var dash = Application.OpenForms.OfType<DashboardForm>().First(d => d.Visible);
        dash.WindowState = FormWindowState.Normal;
        OffScreen(dash);
        await Task.Delay(800);
        Shot(dash, shotName);
        return dash;
    }

    internal static async Task<Form> VisitAsync(DashboardForm dash, string section, int settle = 1800)
    {
        typeof(DashboardForm).GetMethod("NavigateTo", F)!.Invoke(dash, [section]);
        await WaitForAsync(() => Field<Form?>(dash, "activePage") is { } p && p.Text.Contains(section.Split(' ')[0], StringComparison.OrdinalIgnoreCase));
        await Task.Delay(settle);
        return Field<Form>(dash, "activePage");
    }
}
