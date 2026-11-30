using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PrintConnect.infrastructure.Data;

// Run with the built API DLL and a directory for disposable LocalDB files.
// This fixture creates fresh databases with unique names and does not load the API's default database.
if (args.Length != 2 || !File.Exists(args[0]) || !Directory.Exists(args[1]))
{
    Console.Error.WriteLine("Pass the built Printcconnect.api.dll path and an existing directory for disposable test databases.");
    return 2;
}

await using var checks = new CrmChecks(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]));
try
{
    await checks.RunAsync();
    return 0;
}
catch (Exception ex)
{
    // Avoid printing HTTP bodies or process output that can include account details.
    Console.Error.WriteLine($"FAIL {ex.GetType().Name}: {ex.Message}");
    return 1;
}

internal sealed partial class CrmChecks(string apiDll, string dataParent) : IAsyncDisposable
{
    private const string Server = @"(localdb)\MSSQLLocalDB";
    private readonly string suffix = Guid.NewGuid().ToString("N")[..12];
    private readonly List<string> created = [];
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private string Master => $"PcStoreChecks_{suffix}_Master";
    private string Tenant => $"PcStoreChecks_{suffix}_Tenant";
    private string SecondTenant => $"PcStoreChecks_{suffix}_Second";
    private string DataPath => Path.Combine(dataParent, $"PcStoreChecks_{suffix}");
    private Process? api;
    private int passed;

    public async Task RunAsync()
    {
        Directory.CreateDirectory(DataPath);
        await CreateDatabaseAsync(Master);
        await CreateDatabaseAsync(Tenant);
        await CreateDatabaseAsync(SecondTenant);
        await using (var db = new MasterCrmDbContext(new DbContextOptionsBuilder<MasterCrmDbContext>().UseSqlServer(Connection(Master)).Options))
            await db.Database.MigrateAsync();
        foreach (var name in new[] { Tenant, SecondTenant })
        {
            await using var db = OpenTenant(name);
            await db.Database.MigrateAsync();
        }
        Console.WriteLine("Migrated fresh master and tenant schemas on SQL Server LocalDB.");

        var root = NewAccount();
        await ProvisionAsync(root, "create-super-admin");
        await StartApiAsync();
        var super = await SignInAsync("Super Admin signs in", root);
        await Call("Anonymous platform access denied", HttpMethod.Get, "platform/companies", 401);
        var me = await Call("Super Admin has a platform session", HttpMethod.Get, "auth/me", 200, super);
        Require("Platform session has no tenant access", me.GetProperty("isSuperAdmin").GetBoolean() && !me.GetProperty("canAccessTenant").GetBoolean());

        var company = await RegisterAsync(super, "CHECK1", "Stage E Test Company", Tenant);
        var other = await RegisterAsync(super, "CHECK2", "Stage E Second Company", SecondTenant);
        var prefix = $"tenant/{company}/";
        foreach (var path in new[] { "products", "inquiries", "complaints", "customers", "orders", "orders/lookup", "orders/1/returnable",
            "returns", "branches", "branches/1/inventory", "stock-transfers", "stock-movements", "suppliers",
            "inventory", "inventory/summary", "reports/overview", "reports/inventory", "reports/complaints", "reports/sales",
            // Phase 9 tenant routes
            "customers/1", "leads", "follow-ups", "promotions", "settings", "team", "retention/candidates",
            "reports/staff-performance", "terms/current",
            // Phase 10
            "complaints/1" })
            await Call("Super Admin denied tenant GET " + path, HttpMethod.Get, prefix + path, 403, super);

        await Call("Duplicate tenant mapping refused", HttpMethod.Post, "platform/companies", 409, super,
            CompanyBody("DUPMAP", "Duplicate Mapping", Tenant));
        await Call("Public registration closed", HttpMethod.Post, "register", 404);
        await Call("Company renamed", HttpMethod.Put, $"platform/companies/{company}", 204, super, new { companyName = "Stage E Renamed Company" });

        var adminAccount = NewAccount();
        var adminPath = $"platform/companies/{company}/admins";
        var adminResponse = await Call("Super Admin creates a company administrator", HttpMethod.Post, adminPath, 200, super,
            new { adminAccount.Email, displayName = "Test Administrator", adminAccount.Password });
        string adminId = adminResponse.GetProperty("userId").GetString()!;
        await Call("Duplicate administrator refused", HttpMethod.Post, adminPath, 409, super,
            new { adminAccount.Email, displayName = "Duplicate Account", adminAccount.Password });
        var admins = await Call("Company administrator is listed", HttpMethod.Get, adminPath, 200, super);
        Require("Admin listing excludes credentials", admins.GetArrayLength() == 1 &&
            admins[0].GetProperty("userId").GetString() == adminId && !admins[0].TryGetProperty("passwordHash", out _));

        var admin = await SignInAsync("Company Admin signs in", adminAccount);
        await Call("Company Admin denied platform companies", HttpMethod.Get, "platform/companies", 403, admin);
        await Call("Company Admin denied platform audit", HttpMethod.Get, "platform/audit-logs", 403, admin);
        await Call("Company Admin denied another company", HttpMethod.Get, $"tenant/{other}/customers", 403, admin);
        await Call("Company Admin opens own tenant", HttpMethod.Get, prefix + "customers", 200, admin);

        var managerAccount = NewAccount();
        var staffAccount = NewAccount();
        await ProvisionAsync(managerAccount, "create-company-user", company, "Manager");
        await ProvisionAsync(staffAccount, "create-company-user", company, "Staff");
        var manager = await SignInAsync("Manager signs in", managerAccount);
        var staff = await SignInAsync("Staff signs in", staffAccount);
        // Phase 9: Managers generate reports for their own company (was Admin-only in Stage A).
        await Call("Manager reads own-company overview report", HttpMethod.Get, prefix + "reports/overview", 200, manager);
        await Call("Staff denied stock transfers", HttpMethod.Get, prefix + "stock-transfers", 403, staff);
        await Call("Staff can read product catalog", HttpMethod.Get, prefix + "products", 200, staff);

        await CheckStockAndReturnsAsync(prefix, manager, staff);
        await CheckCrmWorkflowsAsync(company, other, super, admin, manager, staff, adminAccount, managerAccount, staffAccount);
        await CheckComplaintsAndRatingsAsync(company, other, super, admin, manager, staff);   // Phase 10

        var reason = new { reason = "Isolated authorization test" };
        var companyPath = $"platform/companies/{company}/";
        // An idempotent duplicate can arrive while the first transaction holds the company row.
        await Task.WhenAll(
            Call("Company suspended", HttpMethod.Post, companyPath + "suspend", 204, super, reason),
            Call("Concurrent duplicate suspension is idempotent", HttpMethod.Post, companyPath + "suspend", 204, super, reason));
        await Call("Existing administrator bearer blocked while suspended", HttpMethod.Get, prefix + "customers", 403, admin);
        await Call("Existing staff bearer blocked while suspended", HttpMethod.Get, prefix + "returns", 403, staff);
        await Call("Company reactivated", HttpMethod.Post, companyPath + "activate", 204, super, reason);
        await Call("Company access restored", HttpMethod.Get, prefix + "customers", 200, admin);

        var adminStatusPath = $"platform/admins/{adminId}/";
        await Call("Company Admin denied self-deactivation through platform", HttpMethod.Post, adminStatusPath + "deactivate", 403, admin, reason);
        await Call("Super Admin deactivates administrator", HttpMethod.Post, adminStatusPath + "deactivate", 204, super, reason);
        await Call("Deactivated administrator bearer denied", HttpMethod.Get, prefix + "customers", 403, admin);
        await Call("Deactivated account cannot sign in", HttpMethod.Post, "login?useCookies=false", 401, body: adminAccount);
        await Call("Deactivated account cannot refresh token", HttpMethod.Post, "refresh", 401, body: new { admin.RefreshToken });
        await Call("Super Admin reactivates administrator", HttpMethod.Post, adminStatusPath + "activate", 204, super, reason);
        await Call("Revoked bearer stays denied after reactivation", HttpMethod.Get, prefix + "customers", 403, admin);
        var currentAdmin = await SignInAsync("Reactivated administrator signs in again", adminAccount);
        await Call("New login restores tenant access", HttpMethod.Get, prefix + "customers", 200, currentAdmin);

        var audit = await Call("Super Admin reads company audit entries", HttpMethod.Get, $"platform/audit-logs?companyId={company}", 200, super);
        var actions = audit.EnumerateArray().Select(row => row.GetProperty("action").GetString()).ToList();
        Require("All platform mutations have one matching audit event", new[]
        {
            "Company.Created", "Company.Renamed", "Company.Suspended", "Company.Activated",
            "AdminUser.Created", "AdminUser.Deactivated", "AdminUser.Activated"
        }.All(action => actions.Count(logged => logged == action) == 1));
        Require("Audit does not store the administrator password", !audit.GetRawText().Contains(adminAccount.Password, StringComparison.Ordinal));
        Console.WriteLine($"{passed} checks passed against SQL Server LocalDB.");
    }

    private async Task CheckStockAndReturnsAsync(string prefix, Session manager, Session staff)
    {
        var product = await Call("Manager creates a product", HttpMethod.Post, prefix + "products", 200, manager,
            new { productCode = "TEST-SKU", productName = "Test solid-state drive", unitPrice = 200m, isActive = true });
        var productId = product.GetProperty("productId").GetInt32();
        var customer = await Call("Staff creates customer", HttpMethod.Post, prefix + "customers", 200, staff, new { customerName = "Test Customer" });
        var customerId = customer.GetProperty("customerId").GetInt32();
        var inventory = prefix + $"inventory/{productId}?branchId=1";
        var start = new { quantityOnHand = 5m, reorderLevel = 2m, expectedQuantity = 0m, reason = "Opening count" };
        await Call("Staff cannot adjust stock", HttpMethod.Put, inventory, 403, staff, start);
        await Call("Manager sets initial stock", HttpMethod.Put, inventory, 200, manager, start);
        await Call("Set Stock sets absolute branch quantity", HttpMethod.Put, inventory, 200, manager,
            new { quantityOnHand = 10m, reorderLevel = 2m, expectedQuantity = 5m, reason = "Count correction" });
        await Call("Stale branch count rejected", HttpMethod.Put, inventory, 409, manager,
            new { quantityOnHand = 50m, reorderLevel = 0m, expectedQuantity = 5m, reason = "Stale count" });

        async Task<int> SellAsync(int quantity)
        {
            var order = await Call("Staff creates a sale", HttpMethod.Post, prefix + "orders", 200, staff,
                new { customerId, branchId = 1, clientRequestId = Guid.NewGuid(), items = new[] { new { productId, quantity } } });
            return order.GetProperty("orderId").GetInt32();
        }
        var orderId = await SellAsync(3);
        await Call("Staff marks sale delivered", HttpMethod.Post, prefix + $"orders/{orderId}/deliver", 200, staff);
        var order = await Call("Eligible sold line can be found", HttpMethod.Get, prefix + $"orders/{orderId}/returnable", 200, staff);
        var orderItemId = order.GetProperty("data").GetProperty("lines")[0].GetProperty("orderItemId").GetInt32();
        var returnRequest = new { orderId, returnType = "CustomerReturn", reason = "Sealed item",
            clientRequestId = Guid.NewGuid(), items = new[] { new { orderItemId, quantity = 2 } } };
        var result = await Call("Staff requests customer return", HttpMethod.Post, prefix + "returns", 200, staff, returnRequest);
        int returnId = result.GetProperty("data").GetProperty("salesReturnId").GetInt32();
        await Call("Retrying a return request is idempotent", HttpMethod.Post, prefix + "returns", 200, staff, returnRequest);
        var rows = await Call("Customer return appears in history", HttpMethod.Get, prefix + $"returns?orderId={orderId}", 200, staff);
        Require("One return recorded for repeated request", rows.GetArrayLength() == 1);
        int salesReturnItemId = rows[0].GetProperty("items")[0].GetProperty("salesReturnItemId").GetInt32();
        await Call("Staff receives return into inspection", HttpMethod.Post, prefix + $"returns/{returnId}/receive", 200, staff,
            new { receivingBranchId = 1 });
        await using var db = OpenTenant(Tenant);
        Task<decimal> StockAsync(string bucket) => db.BranchInventories.AsNoTracking()
            .Where(row => row.BranchId == 1 && row.ProductId == productId && row.Bucket == bucket)
            .Select(row => row.Quantity).SingleAsync();
        Require("Receipt leaves 7 available and 2 pending", await StockAsync("Available") == 7 && await StockAsync("PendingInspection") == 2);
        await Call("Staff inspects returned goods", HttpMethod.Post, prefix + $"returns/{returnId}/inspect", 200, staff, new
        {
            items = new[] { new { salesReturnItemId, resellableQuantity = 2, defectiveQuantity = 0, notes = "Sealed" } }
        });
        var inspection = await db.ReturnInspections.AsNoTracking().SingleAsync(row => row.SalesReturnItemId == salesReturnItemId);
        var decision = prefix + $"return-inspections/{inspection.ReturnInspectionId}/decide";
        await Call("Staff cannot approve restocking", HttpMethod.Post, decision, 403, staff, new { action = "Restock" });
        await Call("Manager restocks inspected goods", HttpMethod.Post, decision, 200, manager, new { action = "Restock" });
        await Call("Duplicate restocking is rejected", HttpMethod.Post, decision, 409, manager, new { action = "Restock" });
        Require("Restock changes Available exactly once", await StockAsync("Available") == 9 && await StockAsync("PendingInspection") == 0);

        int rejectedOrder = await SellAsync(1);
        await Call("Staff dispatches order", HttpMethod.Post, prefix + $"orders/{rejectedOrder}/dispatch", 200, staff);
        await Call("Staff records rejected delivery", HttpMethod.Post, prefix + "returns", 200, staff, new
        {
            orderId = rejectedOrder, returnType = "DeliveryRejection", reason = "Customer refused", clientRequestId = Guid.NewGuid()
        });
        Require("Rejected delivery does not restock goods in transit", await StockAsync("Available") == 8);
        Require("Adjustment reason recorded in real stock ledger", await db.StockMovements.AsNoTracking()
            .AnyAsync(row => row.ProductId == productId && row.Reason == "Count correction" && row.QuantityChange == 5));
    }

    private static object CompanyBody(string code, string name, string database) => new
    {
        company = new { companyCode = code, companyName = name },
        companyDb = new { serverName = Server, databaseName = database }
    };

    private async Task<int> RegisterAsync(Session super, string code, string name, string database) =>
        (await Call("Super Admin registers separate company", HttpMethod.Post, "platform/companies", 200, super,
            CompanyBody(code, name, database))).GetProperty("companyId").GetInt32();

    private async Task<JsonElement> Call(string description, HttpMethod method, string path, int expected,
        Session? session = null, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (session is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Bearer);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request);
        int code = (int)response.StatusCode;
        Require($"{description} (expected HTTP {expected}, observed {code})", code == expected);
        if (expected != 200) return default;
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private void Require(string description, bool condition)
    {
        if (!condition) throw new InvalidOperationException(description);
        Interlocked.Increment(ref passed);
        Console.WriteLine("PASS " + description);
    }

    private async Task<Session> SignInAsync(string description, Account account)
    {
        var response = await Call(description, HttpMethod.Post, "login?useCookies=false", 200, body: account);
        return new Session(response.GetProperty("accessToken").GetString()!, response.GetProperty("refreshToken").GetString()!);
    }

    private static Account NewAccount() =>
        new($"check-{Guid.NewGuid():N}@example.invalid", "Test!7" + Convert.ToHexString(RandomNumberGenerator.GetBytes(18)));

    private ProcessStartInfo ApiProcess()
    {
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(apiDll)!
        };
        info.ArgumentList.Add(apiDll);
        info.Environment["ConnectionStrings__MasterCrm"] = Connection(Master);
        return info;
    }

    private async Task ProvisionAsync(Account account, string command, int? companyId = null, string? role = null)
    {
        var info = ApiProcess();
        info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.Environment["PCSTORE_PROVISION_PASSWORD"] = account.Password;
        foreach (var argument in new[] { "provision", command, "--email", account.Email }) info.ArgumentList.Add(argument);
        if (companyId is int id)
            foreach (var argument in new[] { "--company", id.ToString(), "--role", role!, "--display-name", $"Test {role}" })
                info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var discard = Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        await process.WaitForExitAsync();
        await discard;
        Require($"Provisioning generated {role ?? "Super Admin"} account", process.ExitCode == 0);
    }

    private async Task StartApiAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var address = new Uri($"http://127.0.0.1:{port}/");
        http.BaseAddress = address;
        var info = ApiProcess();
        info.Environment["ASPNETCORE_URLS"] = address.ToString();
        info.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        info.Environment["Logging__LogLevel__Default"] = "Critical";
        api = Process.Start(info);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!timeout.IsCancellationRequested && api is { HasExited: false })
        {
            try
            {
                using var response = await http.GetAsync("", timeout.Token);
                if (response.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }
            await Task.Delay(150, timeout.Token);
        }
        throw new InvalidOperationException("The isolated test API could not start.");
    }

    private TenantCrmDbContext OpenTenant(string name) =>
        new(new DbContextOptionsBuilder<TenantCrmDbContext>().UseSqlServer(Connection(name)).Options);

    private static string Connection(string database) => new SqlConnectionStringBuilder
    {
        DataSource = Server, InitialCatalog = database, IntegratedSecurity = true, TrustServerCertificate = true
    }.ConnectionString;

    private async Task CreateDatabaseAsync(string database)
    {
        string FileName(string file) => Path.Combine(DataPath, file).Replace("'", "''", StringComparison.Ordinal);
        await ExecuteMasterAsync($"CREATE DATABASE [{database}] ON PRIMARY (NAME=N'{database}', FILENAME=N'{FileName(database + ".mdf")}') " +
            $"LOG ON (NAME=N'{database}_log', FILENAME=N'{FileName(database + ".ldf")}')");
        created.Add(database);
    }

    private static async Task ExecuteMasterAsync(string sql)
    {
        await using var connection = new SqlConnection(Connection("master"));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (api is { HasExited: false })
        {
            api.Kill(entireProcessTree: true);
            await api.WaitForExitAsync();
        }
        api?.Dispose();
        http.Dispose();
        SqlConnection.ClearAllPools();
        // The list contains only successfully created databases with this run's randomly generated names.
        foreach (var database in created)
            await ExecuteMasterAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
        if (Directory.Exists(DataPath) && !Directory.EnumerateFileSystemEntries(DataPath).Any())
            Directory.Delete(DataPath);
    }

    private sealed record Account(string Email, string Password);
    private sealed record Session(string Bearer, string RefreshToken);
}
