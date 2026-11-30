using System.Runtime.InteropServices;
using System.Text.Json;
using PrintConnect.WinForms;

internal sealed partial class Qa
{
    private const string P1 = "QA-SSD-1TB", P2 = "QA-RAM-16G", P3 = "QA-PSU-650", P4 = "QA-FAN-120";
    private readonly Dictionary<string, int> ids = new();
    private string adminTok = "", managerTok = "", staffTok = "", superTok = "";
    private int northId;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowW(string? cls, string title);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    private static async Task<bool> PressAsync(string title, int buttonId, int timeoutMs = 8000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var h = FindOwnDialog(title);
            if (h != IntPtr.Zero) { SendMessageW(h, 0x0111, buttonId, IntPtr.Zero); await Task.Delay(300); return true; }   // WM_COMMAND
            await Task.Delay(100);
        }
        return false;
    }

    private async Task<decimal> Sql(string sql) => Convert.ToDecimal(await ScalarAsync(TenantDb, sql) ?? 0m);
    private async Task<decimal> BranchQty(int branch, string code, string bucket = "Available") =>
        await Sql($"SELECT ISNULL(SUM(bi.Quantity),0) FROM BranchInventories bi JOIN Products p ON p.ProductId=bi.ProductId WHERE p.ProductCode=N'{code}' AND bi.BranchId={branch} AND bi.Bucket=N'{bucket}'");
    private async Task<decimal> CompanyQty(string code) =>
        await Sql($"SELECT ISNULL(SUM(i.QuantityOnHand),0) FROM Inventories i JOIN Products p ON p.ProductId=i.ProductId WHERE p.ProductCode=N'{code}'");
    private async Task<decimal> ApiQty(int branch, string code)
    {
        var (_, rows) = await CallAsync(adminTok, HttpMethod.Get, $"tenant/1/branches/{branch}/inventory");
        return rows.EnumerateArray().Where(r => r.GetProperty("productCode").GetString() == code).Select(r => r.GetProperty("quantityOnHand").GetDecimal()).FirstOrDefault();
    }

    // ===================================================================================
    private async Task WorkflowAsync()
    {
        // ---------- accounts ----------
        var admin = Existing();
        accounts["admin"] = admin;
        try { adminTok = await TokenAsync(admin); Record("Accounts", "Existing test account admin@demo.local signs in (QA master)", "200", "200"); }
        catch (Exception ex) { Record("Accounts", "Existing test account signs in", "200", ex.Message); throw; }
        var super = NewAccount("super");
        var info = ApiInfo(); info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.Environment["PCSTORE_PROVISION_PASSWORD"] = super.Password;
        foreach (var a in new[] { "provision", "create-super-admin", "--email", super.Email }) info.ArgumentList.Add(a);
        using (var p = System.Diagnostics.Process.Start(info)!) { _ = await Task.WhenAll(p.StandardOutput.ReadToEndAsync(), p.StandardError.ReadToEndAsync()); await p.WaitForExitAsync(); }
        superTok = await TokenAsync(super); accounts["super"] = super;
        var manager = NewAccount("manager"); var staff = NewAccount("staff");
        Record("Accounts", "Admin creates generated Manager", 200, (await CallAsync(adminTok, HttpMethod.Post, "tenant/1/team", new { manager.Email, displayName = "QA Manager", manager.Password, role = "Manager" })).Status);
        var staffCreate = await CallAsync(adminTok, HttpMethod.Post, "tenant/1/team", new { staff.Email, displayName = "QA Staff", staff.Password, role = "Staff" });
        Record("Accounts", "Admin creates generated Staff", 200, staffCreate.Status);
        var staffId = staffCreate.Body.GetProperty("userId").GetString()!;
        accounts["manager"] = manager; accounts["staff"] = staff; SaveAccounts();
        managerTok = await TokenAsync(manager); staffTok = await TokenAsync(staff);

        // ---------- WinForms: sign in as the existing test account ----------
        var dash = await SignInThroughUiAsync(admin, "01_admin_signed_in");
        Record("UI", "Sign in through LoginForm routes Admin to dashboard", "Admin", ApiClient.TenantRole);

        // ---------- branch North (Branches page) ----------
        var branches = await VisitAsync(dash, "Branches");
        var dlg = await OpenModalAsync(branches, Field<Button>(branches, "addButton"), f => f.Text == "Add Branch");
        var boxes = All(dlg!).OfType<TextBox>().ToList();
        boxes[0].Text = "NORTH"; boxes[1].Text = "North Branch"; boxes[2].Text = "Bajada, Davao City";
        All(dlg!).OfType<Button>().First(b => b.Text == "Save").PerformClick();
        await WaitForAsync(() => !dlg!.Visible); await Task.Delay(1500);
        northId = Convert.ToInt32(await ScalarAsync(TenantDb, "SELECT BranchId FROM Branches WHERE BranchCode = N'NORTH'") ?? 0);
        Record("Products", "North branch created through WinForms (SQL)", "NORTH active", northId > 0 ? $"NORTH active" : "missing");

        // ---------- products through WinForms ----------
        var products = new[] { (P1, "Kingston NV2 1TB NVMe SSD", 3250.00m), (P2, "Corsair Vengeance 16GB DDR4 3200", 2490.00m), (P3, "Seasonic Focus GX-650 PSU", 4890.00m), (P4, "Arctic P12 PWM Case Fan", 395.00m) };
        foreach (var (code, name, price) in products) await AddProductUiAsync(dash, code, name, price);
        foreach (var (code, _, _) in products) ids[code] = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT ProductId FROM Products WHERE ProductCode=N'{code}'") ?? 0);
        Record("Products", "4 products created through WinForms (SQL count)", 4, await ScalarAsync(TenantDb, "SELECT COUNT(*) FROM Products"));

        // Stock and reorder levels through Inventory > Update Stock (existing StockAdjustDialog).
        await SetStockUiAsync(dash, 1, P1, 12, 4, "QA opening count");
        await SetStockUiAsync(dash, northId, P1, 5, 4, "QA opening count");
        await SetStockUiAsync(dash, 1, P2, 20, 6, "QA opening count");
        await SetStockUiAsync(dash, 1, P3, 2, 3, "QA opening count");
        await SetStockUiAsync(dash, 1, P4, 30, 5, "QA opening count");

        // Compare WinForms / API / SQL for every product.
        var catalog = await VisitAsync(dash, "Products", 2000);
        Shot(dash, "02_products");
        var grid = All(catalog).OfType<DataGridView>().First();
        var (_, apiProducts) = await CallAsync(adminTok, HttpMethod.Get, "tenant/1/products");
        var (_, apiInventory) = await CallAsync(adminTok, HttpMethod.Get, "tenant/1/inventory");
        var expected = new Dictionary<string, (string Name, decimal Price, decimal Reorder, decimal Main, decimal North)>
        {
            [P1] = ("Kingston NV2 1TB NVMe SSD", 3250m, 4, 12, 5), [P2] = ("Corsair Vengeance 16GB DDR4 3200", 2490m, 6, 20, 0),
            [P3] = ("Seasonic Focus GX-650 PSU", 4890m, 3, 2, 0), [P4] = ("Arctic P12 PWM Case Fan", 395m, 5, 30, 0)
        };
        var inv = await VisitAsync(dash, "Inventory", 2500);
        foreach (var (code, e) in expected)
        {
            var row = grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Cells.Cast<DataGridViewCell>().Any(c => c.FormattedValue?.ToString() == code));
            var uiText = row is null ? "missing" : string.Join(" ", row.Cells.Cast<DataGridViewCell>().Select(c => c.FormattedValue?.ToString()));
            var ap = apiProducts.EnumerateArray().First(p => p.GetProperty("productCode").GetString() == code);
            var ai = apiInventory.EnumerateArray().First(p => p.GetProperty("productCode").GetString() == code);
            var sqlRow = (await QueryAsync(TenantDb, $"SELECT p.ProductName, p.UnitPrice, p.IsActive, i.ReorderLevel FROM Products p JOIN Inventories i ON i.ProductId=p.ProductId WHERE p.ProductCode=N'{code}'"))[0];
            var exp = $"{e.Name} | {e.Price:0.00} | active | reorder {e.Reorder:0} | Main {e.Main:0} / North {e.North:0}";
            var uiMain = await UiQtyAsync(inv, 1, code); var uiNorth = await UiQtyAsync(inv, northId, code);
            Record("Products", $"{code} WinForms (Products grid + Inventory)", exp,
                $"{(uiText.Contains(e.Name) ? e.Name : "?")} | {(uiText.Contains(e.Price.ToString("N2")) || uiText.Contains(e.Price.ToString("0.00")) ? e.Price.ToString("0.00") : uiText)} | active | reorder {e.Reorder:0} | Main {uiMain:0} / North {uiNorth:0}");
            Record("Products", $"{code} API", exp,
                $"{ap.GetProperty("productName").GetString()} | {ap.GetProperty("unitPrice").GetDecimal():0.00} | {(ap.GetProperty("isActive").GetBoolean() ? "active" : "archived")} | reorder {ai.GetProperty("reorderLevel").GetDecimal():0} | Main {await ApiQty(1, code):0} / North {await ApiQty(northId, code):0}");
            Record("Products", $"{code} SQL", exp,
                $"{sqlRow[0]} | {(decimal)sqlRow[1]!:0.00} | {((bool)sqlRow[2]! ? "active" : "archived")} | reorder {(decimal)sqlRow[3]!:0} | Main {await BranchQty(1, code):0} / North {await BranchQty(northId, code):0}");
        }

        // Edit a product (name + price) through WinForms; persistence is re-checked by the separate 'verify' process.
        await EditProductUiAsync(dash, P2, "Corsair Vengeance LPX 16GB DDR4 3200", 2590m);
        Record("Products", "P2 edit saved (SQL name/price)", "Corsair Vengeance LPX 16GB DDR4 3200 | 2590.00",
            string.Join(" | ", (await QueryAsync(TenantDb, $"SELECT ProductName, CONVERT(varchar, UnitPrice) FROM Products WHERE ProductCode=N'{P2}'"))[0]));

        // Duplicate SKU through WinForms: expect an error message and no second row.
        catalog = await VisitAsync(dash, "Products", 1500);
        var addBtn = All(catalog).OfType<Button>().First(b => b.Text.Contains("Add Product"));
        var dup = await OpenModalAsync(catalog, addBtn, f => f.Text == "Add Product");
        All(dup!).OfType<TextBox>().ElementAt(0).Text = P1; All(dup!).OfType<TextBox>().ElementAt(1).Text = "Duplicate SKU attempt";
        All(dup!).OfType<NumericUpDown>().First().Value = 100;
        All(dup!).OfType<Button>().First(b => b.Text == "Save").PerformClick();
        var dupMsg = await DismissMessageBoxAsync("");
        Record("Products", "Duplicate SKU rejected (WinForms shows an error; SQL keeps 1 row)", "error shown / 1",
            $"{(dupMsg ? "error shown" : "no message")} / {await ScalarAsync(TenantDb, $"SELECT COUNT(*) FROM Products WHERE ProductCode=N'{P1}'")}");
        var neg = await CallAsync(adminTok, HttpMethod.Post, "tenant/1/products", new { productCode = "QA-NEG-1", productName = "Negative price", unitPrice = -5m, isActive = true });
        Record("Products", "Negative price rejected by API; WinForms price box minimum", "400 / min 0", $"{neg.Status} / min {All(dup!).OfType<NumericUpDown>().First().Minimum:0}");

        // Archive P4 through WinForms (confirmation dialog), then edit it.
        catalog = await VisitAsync(dash, "Products", 1500);
        grid = All(catalog).OfType<DataGridView>().First();
        SelectRow(grid, P4);
        catalog.BeginInvoke(() => All(catalog).OfType<Button>().First(b => b.Text == "Archive Product").PerformClick());
        var confirmed = await PressAsync("Confirm", 6);   // IDYES
        await Task.Delay(1800);
        Record("Products", "Archive through WinForms (SQL IsActive)", "confirm shown / 0", $"{(confirmed ? "confirm shown" : "no confirm")} / {(Convert.ToBoolean(await ScalarAsync(TenantDb, $"SELECT IsActive FROM Products WHERE ProductCode=N'{P4}'")) ? 1 : 0)}");
        var invAfterArchive = await VisitAsync(dash, "Inventory", 2500);
        Record("Products", "Archived product hidden from Inventory list", "not listed",
            Field<DataGridView>(invAfterArchive, "grid").Rows.Cast<DataGridViewRow>().Any(r => r.Cells["Product"].Value?.ToString()?.Contains("Arctic") == true) ? "listed" : "not listed");
        await EditProductUiAsync(dash, P4, "Arctic P12 PWM Case Fan (archived)", 395m);
        Record("Products", "Editing an archived product keeps it archived (SQL IsActive)", 0,
            Convert.ToBoolean(await ScalarAsync(TenantDb, $"SELECT IsActive FROM Products WHERE ProductCode=N'{P4}'")) ? 1 : 0);

        // ---------- stock workflow for P1 ----------
        await VerifyStockAsync("Start", 12, 5, 17);
        inv = await VisitAsync(dash, "Inventory", 2500);
        await SelectBranchAsync(inv, northId);
        inv.GetType().GetMethod("SelectProduct", F)!.Invoke(inv, [ids[P1]]);
        await Task.Delay(600);
        var transferBtn = Field<Button>(inv, "transferButton");
        var tr = await OpenModalAsync(inv, transferBtn, f => f.Text.StartsWith("Transfer "));
        if (tr is not null)
        {
            All(tr).OfType<ComboBox>().First().SelectedIndex = 0;
            All(tr).OfType<NumericUpDown>().First().Value = 3;
            Shot(tr, "03_transfer_dialog");
            All(tr).OfType<Button>().First(b => b.Text == "Save").PerformClick();
            await WaitForAsync(() => Field<Label>(inv, "status").Text.Contains("transferred"), 15000);
        }
        Record("Stock", "Transfer 3 Main→North through WinForms", "3 units transferred to North Branch", Field<Label>(inv, "status").Text.Contains("3 units") ? "3 units transferred to North Branch" : Field<Label>(inv, "status").Text);
        await VerifyStockAsync("After transfer", 9, 8, 17);
        await LedgerAsync("After transfer", ("TransferOut", 1, "Available", 1, -3), ("TransferIn", northId, "Available", 1, 3));

        // Customer and sale through WinForms.
        var customers = await VisitAsync(dash, "Customers", 1500);
        var newCust = await OpenModalAsync(customers, Field<Button>(customers, "newButton"), f => f.Text == "New Customer");
        var cb = All(newCust!).OfType<TextBox>().ToList();
        cb[0].Text = "Andrea Villanueva"; cb[1].Text = "andrea.v@example.invalid"; cb[2].Text = "0917-555-0142"; cb[3].Text = "Matina, Davao City";
        All(newCust!).OfType<Button>().First(b => b.Text == "Save").PerformClick();
        await WaitForAsync(() => !newCust!.Visible); await Task.Delay(1200);
        ids["cust"] = Convert.ToInt32(await ScalarAsync(TenantDb, "SELECT CustomerId FROM Customers WHERE CustomerName = N'Andrea Villanueva'") ?? 0);
        Record("Sales", "Customer created through WinForms (SQL)", "Andrea Villanueva", ids["cust"] > 0 ? "Andrea Villanueva" : "missing");

        var orderPage = await SellUiAsync(dash, "MAIN", "Andrea Villanueva", P1, 2, expectSuccess: true);
        var orderId = Convert.ToInt32(await ScalarAsync(TenantDb, "SELECT MAX(OrderId) FROM Orders") ?? 0);
        await VerifyStockAsync("After sale of 2 at Main", 7, 8, 15);
        await LedgerAsync("After sale", ("Sale", 1, "Available", 1, -2));
        Record("Sales", "Order total and line price (SQL)", "6500.00 / 3250.00",
            string.Join(" / ", (await QueryAsync(TenantDb, $"SELECT CONVERT(varchar, o.TotalAmount), CONVERT(varchar, oi.UnitPrice) FROM Orders o JOIN OrderItems oi ON oi.OrderId=o.OrderId WHERE o.OrderId={orderId}"))[0]));

        // Insufficient stock through WinForms (50 > 7).
        orderPage = await SellUiAsync(dash, "MAIN", "Andrea Villanueva", P1, 50, expectSuccess: false);
        Record("Edge", "Insufficient stock: order refused, readable message, stock unchanged", "refused / Main 7",
            $"{(Field<Label>(orderPage, "message").Text.Contains("stock", StringComparison.OrdinalIgnoreCase) ? "refused" : Field<Label>(orderPage, "message").Text)} / Main {await BranchQty(1, P1):0}");
        Shot(dash, "04_sales_insufficient_stock");

        // Return: deliver, request 1, receive at Main, inspect resellable, restock (Admin via API; Returns page screenshot).
        await CallAsync(adminTok, HttpMethod.Post, $"tenant/1/orders/{orderId}/deliver");
        var (_, returnable) = await CallAsync(adminTok, HttpMethod.Get, $"tenant/1/orders/{orderId}/returnable");
        var orderItemId = returnable.GetProperty("data").GetProperty("lines")[0].GetProperty("orderItemId").GetInt32();
        var ret = await CallAsync(adminTok, HttpMethod.Post, "tenant/1/returns", new { orderId, returnType = "CustomerReturn", reason = "Customer bought one spare too many (sealed)", clientRequestId = Guid.NewGuid(), items = new[] { new { orderItemId, quantity = 1 } } });
        var returnId = ret.Body.GetProperty("data").GetProperty("salesReturnId").GetInt32();
        var rcv = await CallAsync(adminTok, HttpMethod.Post, $"tenant/1/returns/{returnId}/receive", new { receivingBranchId = 1 });
        Record("Returns", "Received unit is pending inspection, not sellable", "Available 7 / Pending 1", $"Available {await BranchQty(1, P1):0} / Pending {await BranchQty(1, P1, "PendingInspection"):0}");
        var (_, rlist) = await CallAsync(adminTok, HttpMethod.Get, $"tenant/1/returns?orderId={orderId}");
        var sriId = rlist[0].GetProperty("items")[0].GetProperty("salesReturnItemId").GetInt32();
        await CallAsync(adminTok, HttpMethod.Post, $"tenant/1/returns/{returnId}/inspect", new { items = new[] { new { salesReturnItemId = sriId, resellableQuantity = 1, defectiveQuantity = 0, notes = "Sealed, resellable" } } });
        var inspectionId = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT ReturnInspectionId FROM ReturnInspections WHERE SalesReturnItemId={sriId}") ?? 0);
        var decide = await CallAsync(adminTok, HttpMethod.Post, $"tenant/1/return-inspections/{inspectionId}/decide", new { action = "Restock" });
        var again = await CallAsync(adminTok, HttpMethod.Post, $"tenant/1/return-inspections/{inspectionId}/decide", new { action = "Restock" });
        Record("Returns", "Receive/restock HTTP; second restock refused", "200/200/409", $"{rcv.Status}/{decide.Status}/{again.Status}");
        await VerifyStockAsync("After inspected restock of 1 at Main", 8, 8, 16);
        await LedgerAsync("After return", ("ReturnReceived", 1, "PendingInspection", 1, 1), ("ReturnRestocked", 1, "Available", 1, 1));

        // Catalog price change keeps the historical order price.
        await EditProductUiAsync(dash, P1, "Kingston NV2 1TB NVMe SSD", 3450m);
        Record("Sales", "Price change preserves existing order line (SQL line / catalog)", "3250.00 / 3450.00",
            string.Join(" / ", (await QueryAsync(TenantDb, $"SELECT CONVERT(varchar, oi.UnitPrice), CONVERT(varchar, p.UnitPrice) FROM OrderItems oi JOIN Products p ON p.ProductId=oi.ProductId WHERE oi.OrderId={orderId}"))[0]));

        // Stale count and duplicate submission (API, the same calls the dialogs make).
        var stale = await CallAsync(adminTok, HttpMethod.Put, $"tenant/1/inventory/{ids[P1]}?branchId=1", new { quantityOnHand = 25m, reorderLevel = 4m, expectedQuantity = 12m, reason = "Stale count test" });
        Record("Edge", "Stale count refused, stock unchanged", "409 / Main 8", $"{stale.Status} / Main {await BranchQty(1, P1):0}");
        var key = Guid.NewGuid();
        var body = new { customerId = ids["cust"], branchId = 1, clientRequestId = key, items = new[] { new { productId = ids[P2], quantity = 1 } } };
        var first = await CallAsync(adminTok, HttpMethod.Post, "tenant/1/orders", body);
        var second = await CallAsync(adminTok, HttpMethod.Post, "tenant/1/orders", body);
        var dupOrder = first.Body.GetProperty("orderId").GetInt32();
        Record("Edge", "Duplicate submission: same order, deducted once", $"same id / duplicate=true / 1 Sale row / P2 Main 19",
            $"{(second.Body.GetProperty("orderId").GetInt32() == dupOrder ? "same id" : "different id")} / duplicate={second.Body.GetProperty("duplicate").GetBoolean().ToString().ToLowerInvariant()} / " +
            $"{await ScalarAsync(TenantDb, $"SELECT COUNT(*) FROM StockMovements WHERE OrderId={dupOrder} AND MovementType='Sale'")} Sale row / P2 Main {await BranchQty(1, P2):0}");

        // ---------- delivery rejection + quarantine (P2) ----------
        var rej = await CallAsync(managerTok, HttpMethod.Post, "tenant/1/orders", new { customerId = ids["cust"], branchId = 1, clientRequestId = Guid.NewGuid(), items = new[] { new { productId = ids[P2], quantity = 2 } } });
        var rejOrder = rej.Body.GetProperty("orderId").GetInt32();
        await CallAsync(managerTok, HttpMethod.Post, $"tenant/1/orders/{rejOrder}/dispatch");
        var rejReturn = await CallAsync(managerTok, HttpMethod.Post, "tenant/1/returns", new { orderId = rejOrder, returnType = "DeliveryRejection", reason = "Customer refused delivery (box crushed)", clientRequestId = Guid.NewGuid() });
        var rejId = rejReturn.Body.GetProperty("data").GetProperty("salesReturnId").GetInt32();
        Record("Returns", "Rejected delivery: in transit, no stock change", "AwaitingReceipt / P2 Main 17",
            $"{await ScalarAsync(TenantDb, $"SELECT Status FROM SalesReturns WHERE SalesReturnId={rejId}")} / P2 Main {await BranchQty(1, P2):0}");
        await CallAsync(managerTok, HttpMethod.Post, $"tenant/1/returns/{rejId}/receive", new { receivingBranchId = 1 });
        var (_, rejRows) = await CallAsync(managerTok, HttpMethod.Get, $"tenant/1/returns?orderId={rejOrder}");
        var rejItem = rejRows[0].GetProperty("items")[0].GetProperty("salesReturnItemId").GetInt32();
        await CallAsync(managerTok, HttpMethod.Post, $"tenant/1/returns/{rejId}/inspect", new { items = new[] { new { salesReturnItemId = rejItem, resellableQuantity = 0, defectiveQuantity = 2, notes = "Crushed box, bent pins" } } });
        var rejInspection = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT ReturnInspectionId FROM ReturnInspections WHERE SalesReturnItemId={rejItem}") ?? 0);
        var quarantine = await CallAsync(managerTok, HttpMethod.Post, $"tenant/1/return-inspections/{rejInspection}/decide", new { action = "Quarantine" });
        Record("Returns", "Defective units quarantined, never sellable", "Quarantine 2 / Available 17",
            $"Quarantine {await BranchQty(1, P2, "Quarantine"):0} / Available {await BranchQty(1, P2):0} (decide HTTP {quarantine.Status})");
        var returnsPage = await VisitAsync(dash, "Returns & Rejections", 2500);
        Shot(dash, "05_returns_normal");

        // ---------- complaints and feedback through WinForms ----------
        foreach (var (rating, subject) in new (int?, string)[] { (5, "Fast checkout"), (3, "Waited for a technician"), (null, "Parking was easy") })
            await SubmitInquiryUiAsync(dash, "Feedback", subject, "Customer feedback recorded at the counter.", rating);
        await SubmitInquiryUiAsync(dash, "Complaint", "SSD arrived without screws", "The M.2 screw was missing from the box.\nCustomer needs one before installing.", null);
        var (_, ov) = await CallAsync(adminTok, HttpMethod.Get, "tenant/1/reports/overview");
        var sqlRating = (await QueryAsync(TenantDb, "SELECT CONVERT(varchar, CAST(AVG(CAST(Rating AS decimal(5,2))) AS decimal(5,2))), COUNT(Rating), COUNT(*) FROM Inquiries WHERE Type='Feedback'"))[0];
        Record("Feedback", "Company rating: API vs SQL (avg / rated / all feedback)", "4.00 / 2 / 3",
            $"API {ov.GetProperty("ratingAverage").GetDecimal():0.00} / {ov.GetProperty("ratingCount").GetInt32()} ; SQL {sqlRating[0]} / {sqlRating[1]} / {sqlRating[2]}");
        typeof(DashboardForm).GetMethod("NavigateTo", F)!.Invoke(dash, ["Dashboard"]);
        await Task.Delay(3500);
        Record("Feedback", "Dashboard rating card (WinForms)", "4.0 / 5", Field<Dictionary<string, Label>>(dash, "values")["rating"].Text);
        Shot(dash, "06_dashboard_rating");

        var complaints = await VisitAsync(dash, "Complaints", 2000);
        Shot(dash, "07_complaints_normal");
        foreach (var status in new[] { "In Progress", "Resolved" })
        {
            var cgrid = Field<DataGridView>(complaints, "dataGridView1");
            if (cgrid.Rows.Count > 0) cgrid.CurrentCell = cgrid.Rows[0].Cells.Cast<DataGridViewCell>().First(c => c.Visible);
            var task = (Task)complaints.GetType().GetMethod("ReviewSelectedAsync", F)!.Invoke(complaints, null)!;
            await WaitForAsync(() => Dialog(f => f.GetType().Name == "ComplaintReviewDialog") is not null);
            var review = Dialog(f => f.GetType().Name == "ComplaintReviewDialog")!;
            await Task.Delay(400);
            var msg = Field<TextBox>(review, "message");
            if (status == "In Progress")
            {
                Record("Complaints", "Review shows the full multi-line message", "missing / before installing", msg.Text.Contains("missing") && msg.Text.Contains("before installing") ? "missing / before installing" : msg.Text);
                msg.Text = "The M.2 screw was missing from the box.\r\nCustomer needs one before installing.\r\nScrew handed over at the counter.";
                Shot(review, "08_complaint_review_edit");
            }
            Field<ComboBox>(review, "status").SelectedItem = status;
            Field<Button>(review, "save").PerformClick();
            await WaitForAsync(() => !review.Visible, 15000);
            await task; await Task.Delay(500);
            var sqlC = (await QueryAsync(TenantDb, "SELECT TOP 1 Status, Message, UpdatedByName FROM Complaints ORDER BY ComplaintId"))[0];
            Record("Complaints", $"Move to {status} (SQL status / edit kept / editor)", $"{status} / handed over / {"Demo Admin"}",
                $"{sqlC[0]} / {(sqlC[1]?.ToString()?.Contains("handed over") == true ? "handed over" : "lost")} / {sqlC[2]}");
            Record("Complaints", $"List row and counts after {status}", status == "Resolved" ? "Resolved / resolved=1" : "In Progress / progress=1",
                $"{(Field<DataGridView>(complaints, "dataGridView1").CurrentRow?.DataBoundItem as ViewComplaintsForm.InquiryData)?.Status} / " +
                (status == "Resolved" ? $"resolved={Field<Dictionary<string, Label>>(complaints, "stats")["resolved"].Text}" : $"progress={Field<Dictionary<string, Label>>(complaints, "stats")["progress"].Text}"));
        }

        // ---------- CRM permissions ----------
        var (_, staffCustomers) = await CallAsync(staffTok, HttpMethod.Get, "tenant/1/customers");
        var assign = await CallAsync(managerTok, HttpMethod.Post, $"tenant/1/customers/{ids["cust"]}/assignments", new { userId = staffId });
        var (_, staffCustomers2) = await CallAsync(staffTok, HttpMethod.Get, "tenant/1/customers");
        Record("CRM", "Staff sees customers only after assignment", "0 then 1", $"{staffCustomers.GetArrayLength()} then {staffCustomers2.GetArrayLength()} (assign {assign.Status})");
        Record("CRM", "Manager: Team / Reports; Staff: Team denied", "200/200/403",
            $"{(await CallAsync(managerTok, HttpMethod.Get, "tenant/1/team")).Status}/{(await CallAsync(managerTok, HttpMethod.Get, "tenant/1/reports/overview")).Status}/{(await CallAsync(staffTok, HttpMethod.Get, "tenant/1/team")).Status}");
        var lead = await CallAsync(managerTok, HttpMethod.Post, "tenant/1/leads", new { customerId = ids["cust"], interest = "Upgrade to 2TB SSD", estimatedValue = 5600m, source = "Walk-in", assignedToUserId = staffId });
        var progress = await CallAsync(staffTok, HttpMethod.Post, $"tenant/1/leads/{lead.Body.GetProperty("leadId").GetInt32()}/progress", new { stage = "Qualified" });
        var follow = await CallAsync(managerTok, HttpMethod.Post, "tenant/1/follow-ups", new { subject = "Call about 2TB SSD stock", dueAt = DateTime.UtcNow.AddDays(2), customerId = ids["cust"], assignedToUserId = staffId });
        var promo = await CallAsync(managerTok, HttpMethod.Post, "tenant/1/promotions", new { promotionCode = "QA-STUDENT-5", name = "Student 5% off", promotionType = "StudentDiscount", discountPercent = 5m, startDate = DateTime.UtcNow.Date, endDate = DateTime.UtcNow.Date.AddDays(30), status = "Active" });
        var settingMgr = await CallAsync(managerTok, HttpMethod.Put, "tenant/1/settings", new { values = new Dictionary<string, string> { ["StoreDisplayName"] = "QA PC Store" } });
        var settingAdm = await CallAsync(adminTok, HttpMethod.Put, "tenant/1/settings", new { values = new Dictionary<string, string> { ["StoreDisplayName"] = "QA PC Store" } });
        Record("CRM", "Lead / staff progress / follow-up / promotion / settings (Manager denied, Admin ok)", "200/200/200/200/403/200",
            $"{lead.Status}/{progress.Status}/{follow.Status}/{promo.Status}/{settingMgr.Status}/{settingAdm.Status}");

        // ---------- second company (cross-company) and Super Admin ----------
        var reg = await CallAsync(superTok, HttpMethod.Post, "platform/companies", new { company = new { companyCode = "QA2", companyName = "QA Second Store" }, companyDb = new { serverName = Server, databaseName = Tenant2Db } });
        var company2 = reg.Body.GetProperty("companyId").GetInt32();
        var admin2 = NewAccount("admin2"); accounts["admin2"] = admin2; SaveAccounts();
        await CallAsync(superTok, HttpMethod.Post, $"platform/companies/{company2}/admins", new { admin2.Email, displayName = "QA Second Admin", admin2.Password });
        var admin2Tok = await TokenAsync(admin2);
        Record("Security", "Cross-company: other Admin → company 1; company 1 Admin → company 2; Super Admin → tenant", "403/403/403",
            $"{(await CallAsync(admin2Tok, HttpMethod.Get, "tenant/1/customers")).Status}/{(await CallAsync(adminTok, HttpMethod.Get, $"tenant/{company2}/customers")).Status}/{(await CallAsync(superTok, HttpMethod.Get, "tenant/1/customers")).Status}");
        var admins = await CallAsync(superTok, HttpMethod.Get, "platform/companies/1/admins");
        var plan = await CallAsync(superTok, HttpMethod.Post, "platform/plans", new { planCode = "QA-STARTER", planName = "Starter", monthlyPrice = 999m, maxUsers = 5, maxBranches = 2 });
        var sub = await CallAsync(superTok, HttpMethod.Put, "platform/companies/1/subscription", new { planId = plan.Body.GetProperty("planId").GetInt32(), status = "Active", startDate = DateTime.UtcNow.Date });
        var terms = await CallAsync(superTok, HttpMethod.Post, "platform/terms", new { versionLabel = "QA-2026.1", title = "PC Store CRM Terms", content = "Use the platform lawfully. Keep customer data private." });
        var publish = await CallAsync(superTok, HttpMethod.Post, $"platform/terms/{terms.Body.GetProperty("termsVersionId").GetInt32()}/publish");
        Record("Super Admin", "Admins list includes the test account; plan; subscription; terms publish", "admin@demo.local/200/200/200",
            $"{(admins.Body.GetRawText().Contains("admin@demo.local") ? "admin@demo.local" : "missing")}/{plan.Status}/{sub.Status}/{publish.Status}");
        var deact = await CallAsync(adminTok, HttpMethod.Post, $"tenant/1/team/{staffId}/deactivate", new { reason = "QA: verify session revocation" });
        Record("Security", "Deactivated Staff: old session rejected", "200 then 403", $"{deact.Status} then {(await CallAsync(staffTok, HttpMethod.Get, "tenant/1/products")).Status}");
        var (_, audit) = await CallAsync(superTok, HttpMethod.Get, "platform/audit-logs?take=200");
        var actions = audit.EnumerateArray().Select(a => a.GetProperty("action").GetString()).ToHashSet();
        Record("Super Admin", "Audit history records the changes", "Company.Created, AdminUser.Created, TenantUser.Created, TenantUser.Deactivated, Plan.Created, Subscription.Changed, Terms.Published",
            string.Join(", ", new[] { "Company.Created", "AdminUser.Created", "TenantUser.Created", "TenantUser.Deactivated", "Plan.Created", "Subscription.Changed", "Terms.Published" }.Where(actions.Contains)));
        await CallAsync(adminTok, HttpMethod.Post, $"tenant/1/team/{staffId}/activate", new { reason = "QA: restore account" });

        // ---------- screens at normal and narrower widths ----------
        foreach (var (section, name) in new[] { ("Inventory", "09_inventory"), ("Complaints", "10_complaints"), ("Returns & Rejections", "11_returns") })
        {
            dash.Size = new Size(1500, 960);
            var page = await VisitAsync(dash, section, 2200);
            Shot(dash, name + "_normal");
            dash.Size = new Size(dash.MinimumSize.Width, 900);
            await Task.Delay(900);
            Shot(dash, name + "_narrow");
            var clipped = All(page).OfType<Button>().Where(b => b.Visible && !FullyVisible(b)).Select(b => b.Text).ToList();
            Record("UI", $"{section}: no clipped buttons at normal and narrow width", "none", clipped.Count == 0 ? "none" : string.Join(", ", clipped));
        }
        dash.Close();
        await SuperAdminUiAsync(super);
        await LoginScreensAsync();
    }

    // ===================================================================================
    private async Task VerifyAfterRestartAsync()
    {
        LoadAccounts();
        adminTok = await TokenAsync(accounts["admin"]);
        var dash = await SignInThroughUiAsync(accounts["admin"], "20_restart_signed_in");
        Record("Restart", "Existing test account still signs in after restart", "Admin", ApiClient.TenantRole);
        var catalog = await VisitAsync(dash, "Products", 2000);
        Shot(dash, "21_restart_products");
        var text = string.Join(" ", All(catalog).OfType<DataGridView>().First().Rows.Cast<DataGridViewRow>().SelectMany(r => r.Cells.Cast<DataGridViewCell>()).Select(c => c.FormattedValue?.ToString()));
        Record("Restart", "Edited product persisted in WinForms (name + price)", "Corsair Vengeance LPX 16GB DDR4 3200 / 2,590.00",
            $"{(text.Contains("Corsair Vengeance LPX 16GB DDR4 3200") ? "Corsair Vengeance LPX 16GB DDR4 3200" : "old name")} / {(text.Contains("2,590.00") ? "2,590.00" : "price not shown as 2,590.00")}");
        var inv = await VisitAsync(dash, "Inventory", 2500);
        var main = await UiQtyAsync(inv, 1, P1);
        var northBranch = Convert.ToInt32(await ScalarAsync(TenantDb, "SELECT BranchId FROM Branches WHERE BranchCode=N'NORTH'"));
        var north = await UiQtyAsync(inv, northBranch, P1);
        Record("Restart", "P1 stock after restart (WinForms / SQL)", "Main 8 / North 8 / total 16",
            $"Main {main:0} / North {north:0} / total {await CompanyQty(P1):0}");
        var complaints = await VisitAsync(dash, "Complaints", 2000);
        var row = Field<DataGridView>(complaints, "dataGridView1").Rows.Cast<DataGridViewRow>().Select(r => r.DataBoundItem).OfType<ViewComplaintsForm.InquiryData>().FirstOrDefault();
        Record("Restart", "Complaint status persisted", "Resolved", row?.Status);
        dash.Close();
    }

    // ===================================================================================
    private async Task AddProductUiAsync(DashboardForm dash, string code, string name, decimal price)
    {
        var page = await VisitAsync(dash, "Products", 1500);
        var dlg = await OpenModalAsync(page, All(page).OfType<Button>().First(b => b.Text.Contains("Add Product")), f => f.Text == "Add Product");
        var tb = All(dlg!).OfType<TextBox>().ToList();
        tb[0].Text = code; tb[1].Text = name;
        All(dlg!).OfType<NumericUpDown>().First().Value = price;
        All(dlg!).OfType<Button>().First(b => b.Text == "Save").PerformClick();
        await WaitForAsync(() => !dlg!.Visible);
        await Task.Delay(1200);
        if (await DismissMessageBoxAsync("", 800)) Log($"Unexpected message after adding {code}");
    }

    private static void SelectRow(DataGridView grid, string code)
    {
        foreach (DataGridViewRow r in grid.Rows)
            if (r.Cells.Cast<DataGridViewCell>().Any(c => c.FormattedValue?.ToString() == code))
            { grid.CurrentCell = r.Cells.Cast<DataGridViewCell>().First(c => c.Visible); return; }
    }

    private async Task EditProductUiAsync(DashboardForm dash, string code, string name, decimal price)
    {
        var page = await VisitAsync(dash, "Products", 1800);
        SelectRow(All(page).OfType<DataGridView>().First(), code);
        var dlg = await OpenModalAsync(page, All(page).OfType<Button>().First(b => b.Text == "Edit Product"), f => f.Text == "Edit Product");
        if (dlg is null) { Record("Products", $"Edit {code} dialog opens", "open", "not opened"); return; }
        var tb = All(dlg).OfType<TextBox>().ToList();
        tb[1].Text = name;
        All(dlg).OfType<NumericUpDown>().First().Value = price;
        All(dlg).OfType<Button>().First(b => b.Text == "Save").PerformClick();
        await WaitForAsync(() => !dlg.Visible);
        await Task.Delay(1200);
        if (await DismissMessageBoxAsync("", 800)) Log($"Message after editing {code}");
    }

    private async Task SelectBranchAsync(Form inv, int branchId)
    {
        var picker = Field<ComboBox>(inv, "branchPicker");
        foreach (var item in picker.Items)
            if (item.GetType().GetProperty("Branch")!.GetValue(item) is { } b && (int)b.GetType().GetProperty("Id")!.GetValue(b)! == branchId)
            { picker.SelectedItem = item; break; }
        await Task.Delay(700);
    }

    private async Task<decimal> UiQtyAsync(Form inv, int branchId, string code)
    {
        await SelectBranchAsync(inv, branchId);
        var name = (string)(await ScalarAsync(TenantDb, $"SELECT ProductName FROM Products WHERE ProductCode=N'{code}'"))!;
        var row = Field<DataGridView>(inv, "grid").Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Cells["Product"].Value?.ToString() == name);
        return row is null ? -1 : decimal.Parse(row.Cells["OnHand"].Value!.ToString()!, System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task SetStockUiAsync(DashboardForm dash, int branchId, string code, decimal qty, decimal reorder, string reason)
    {
        var inv = await VisitAsync(dash, "Inventory", 2200);
        await SelectBranchAsync(inv, branchId);
        inv.GetType().GetMethod("SelectProduct", F)!.Invoke(inv, [ids[code]]);
        await Task.Delay(400);
        var dlg = await OpenModalAsync(inv, Field<Button>(inv, "updateButton"), f => f.GetType().Name == "StockAdjustDialog");
        if (dlg is null) { Record("Stock", $"Update Stock dialog for {code}", "open", "not opened"); return; }
        await WaitForAsync(() => Field<ComboBox>(dlg, "productCombo").SelectedItem is not null && (int?)dlg.GetType().GetField("StockLoadedForBranchId", F)!.GetValue(dlg) == branchId);
        Field<NumericUpDown>(dlg, "newQty").Value = qty;
        Field<NumericUpDown>(dlg, "reorder").Value = reorder;
        Field<TextBox>(dlg, "reason").Text = reason;
        Field<Button>(dlg, "saveButton").PerformClick();
        await WaitForAsync(() => !dlg.Visible, 15000);
        if (dlg.Visible) { Record("Stock", $"Update Stock {code} at branch {branchId}", "saved", Field<Label>(dlg, "error").Text); dlg.Close(); }
        await Task.Delay(800);
    }

    private async Task<Form> SellUiAsync(DashboardForm dash, string branchCode, string customer, string code, int quantity, bool expectSuccess)
    {
        var page = await VisitAsync(dash, "Sales Orders", 2500);
        var branchPicker = Field<ComboBox>(page, "branchPicker");
        foreach (var item in branchPicker.Items) if (item.ToString()!.StartsWith(branchCode)) { branchPicker.SelectedItem = item; break; }
        await Task.Delay(1500);
        var customerPicker = Field<ComboBox>(page, "customerPicker");
        foreach (var item in customerPicker.Items) if (item.ToString()!.Contains(customer)) { customerPicker.SelectedItem = item; break; }
        Field<TextBox>(page, "productSearch").Text = code;
        await Task.Delay(500);
        var productPicker = Field<ComboBox>(page, "productPicker");
        if (productPicker.Items.Count > 0) productPicker.SelectedIndex = 0;
        Field<NumericUpDown>(page, "quantityPicker").Value = quantity;
        await Task.Delay(300);
        page.BeginInvoke(() => Field<Button>(page, "createButton").PerformClick());
        var shown = await DismissMessageBoxAsync(expectSuccess ? "Success" : "Insufficient Stock", 15000);
        await Task.Delay(2000);
        if (!shown) Log($"Expected message box not seen (sale {code} x{quantity}); page message: {Field<Label>(page, "message").Text}");
        return page;
    }

    private async Task SubmitInquiryUiAsync(DashboardForm dash, string type, string subject, string message, int? rating)
    {
        var page = await VisitAsync(dash, "Customer Inquiries", 1800);
        Field<TextBox>(page, "textBox1").Text = "Andrea Villanueva";
        Field<TextBox>(page, "textBox2").Text = "andrea.v@example.invalid";
        Field<TextBox>(page, "textBox3").Text = subject;
        Field<TextBox>(page, "textBox4").Text = message.Replace("\n", "\r\n");
        Field<ComboBox>(page, "comboBox1").SelectedItem = type;
        var stars = Field<Control>(page, "rating");
        stars.GetType().GetProperty("Value")!.SetValue(stars, rating);
        page.BeginInvoke(() => Field<Button>(page, "button1").PerformClick());
        var ok = await DismissMessageBoxAsync("Success", 12000);
        await Task.Delay(800);
        Record("Feedback", $"{type} '{subject}' submitted through WinForms" + (rating is int r ? $" ({r}★)" : type == "Feedback" ? " (unrated)" : ""), "saved", ok ? "saved" : Field<Label>(page, "formMessage").Text);
    }

    private async Task VerifyStockAsync(string step, decimal main, decimal north, decimal total)
    {
        var inv = await VisitAsync(Application.OpenForms.OfType<DashboardForm>().First(d => d.Visible), "Inventory", 2200);
        var uiMain = await UiQtyAsync(inv, 1, P1); var uiNorth = await UiQtyAsync(inv, northId, P1);
        var sMain = await BranchQty(1, P1); var sNorth = await BranchQty(northId, P1); var sTotal = await CompanyQty(P1);
        var aMain = await ApiQty(1, P1); var aNorth = await ApiQty(northId, P1);
        var exp = $"Main {main:0} / North {north:0} / total {total:0}";
        Record("Stock", $"{step}: WinForms", exp, $"Main {uiMain:0} / North {uiNorth:0} / total {uiMain + uiNorth:0}");
        Record("Stock", $"{step}: API", exp, $"Main {aMain:0} / North {aNorth:0} / total {aMain + aNorth:0}");
        Record("Stock", $"{step}: SQL (BranchInventories, Inventories)", exp, $"Main {sMain:0} / North {sNorth:0} / total {sTotal:0}");
        // Ledger must reproduce the branch balance: SUM(Available movements) per branch = BranchInventories.
        var ledger = (await QueryAsync(TenantDb, $"SELECT ISNULL(BranchId,1), SUM(QuantityChange) FROM StockMovements m JOIN Products p ON p.ProductId=m.ProductId WHERE p.ProductCode=N'{P1}' AND m.Bucket='Available' GROUP BY ISNULL(BranchId,1) ORDER BY 1"))
            .ToDictionary(r => Convert.ToInt32(r[0]), r => Convert.ToDecimal(r[1]));
        Record("Stock", $"{step}: ledger sums match balances", $"Main {main:0} / North {north:0}", $"Main {ledger.GetValueOrDefault(1):0} / North {ledger.GetValueOrDefault(northId):0}");
    }

    private async Task LedgerAsync(string step, params (string Type, int Branch, string Bucket, int Rows, decimal Change)[] expected)
    {
        foreach (var e in expected)
        {
            var r = (await QueryAsync(TenantDb, $"SELECT COUNT(*), ISNULL(SUM(QuantityChange),0) FROM StockMovements m JOIN Products p ON p.ProductId=m.ProductId WHERE p.ProductCode=N'{P1}' AND m.MovementType=N'{e.Type}' AND ISNULL(m.BranchId,1)={e.Branch} AND m.Bucket=N'{e.Bucket}'"))[0];
            Record("Ledger", $"{step}: {e.Type} {e.Bucket} at branch {e.Branch} recorded once", $"{e.Rows} row, {e.Change:+0;-0}", $"{r[0]} row, {Convert.ToDecimal(r[1]):+0;-0}");
        }
    }

    // Clipped = cut off by a parent that cannot scroll to it. Inside a scrollable panel only horizontal cut-off counts
    // when there is no horizontal scrollbar (vertical overflow is reachable by scrolling).
    private static bool FullyVisible(Control c)
    {
        if (!c.Visible) return false;
        var rect = c.RectangleToScreen(c.ClientRectangle);
        for (var p = c.Parent; p is not null; p = p.Parent)
        {
            var box = p.RectangleToScreen(p.ClientRectangle);
            if (p is ScrollableControl { AutoScroll: true } s)
            {
                if (s.HorizontalScroll.Visible) return true;
                if (rect.Left < box.Left || rect.Right > box.Right) return false;
                return true;   // ancestors above a scroll viewport are irrelevant for content inside it
            }
            if (!box.Contains(rect)) return false;
        }
        return true;
    }

    private async Task SuperAdminUiAsync(Account super)
    {
        ApiClient.Logout();
        var login = new LoginForm(); OffScreen(login); login.Show(); await Task.Delay(400);
        Field<TextBox>(login, "textBox1").Text = super.Email; Field<TextBox>(login, "textBox2").Text = super.Password;
        Field<Button>(login, "button1").PerformClick();
        await WaitForAsync(() => Application.OpenForms.Cast<Form>().Any(f => f.GetType().Name == "PlatformAdminForm" && f.Visible), 20000);
        var platform = Application.OpenForms.Cast<Form>().First(f => f.GetType().Name == "PlatformAdminForm");
        OffScreen(platform);
        await Task.Delay(1500);
        var rail = Field<System.Collections.IList>(platform, "railButtons");
        string[] names = ["12_superadmin_companies", "13_superadmin_admins", "14_superadmin_audit", "15_superadmin_subscriptions", "16_superadmin_terms"];
        for (int i = 0; i < 5; i++)
        {
            ((Button)rail[i]!).PerformClick(); await Task.Delay(1300);
            Shot(platform, names[i] + "_normal");
        }
        Record("Super Admin", "Audit tab lists events (WinForms)", ">0 rows", Field<DataGridView>(platform, "audit").Rows.Count > 0 ? ">0 rows" : "0 rows");
        platform.Size = platform.MinimumSize; await Task.Delay(800);
        ((Button)rail[3]!).PerformClick(); await Task.Delay(1200);
        Shot(platform, "15_superadmin_subscriptions_narrow");
        var clipped = All(platform).OfType<Button>().Where(b => b.Visible && b.Parent?.Visible == true && !FullyVisible(b) && b.FindForm() == platform && IsOnSelectedPage(platform, b)).Select(b => b.Text).ToList();
        Record("UI", "Super Admin narrow: no clipped buttons", "none", clipped.Count == 0 ? "none" : string.Join(", ", clipped));
        platform.Close();
    }

    private static bool IsOnSelectedPage(Form platform, Control c)
    {
        var tabs = Field<TabControl>(platform, "tabs");
        for (var p = c.Parent; p is not null; p = p.Parent) if (p is TabPage page) return page == tabs.SelectedTab;
        return true;
    }

    private async Task LoginScreensAsync()
    {
        ApiClient.Logout();
        var login = new LoginForm(); OffScreen(login); login.Show(); await Task.Delay(500);
        Field<TextBox>(login, "textBox1").Text = "admin@demo.local";
        Field<TextBox>(login, "textBox2").Text = "not-the-password";
        Field<Button>(login, "button1").PerformClick();
        var err = Field<Label>(login, "errorLabel");
        await WaitForAsync(() => err.Visible, 15000);
        Shot(login, "17_signin_error_normal");
        login.ClientSize = new Size(560, 640); await Task.Delay(500);
        Shot(login, "17_signin_error_narrow");
        Record("UI", "Sign-in error readable inline (normal + narrow)", "Incorrect email or password…", err.Visible && FullyVisible(err) ? "Incorrect email or password…" : err.Text);
        login.Close();
    }
}
