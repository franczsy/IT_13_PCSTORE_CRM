using System.Text.Json;
using PrintConnect.WinForms;

// Returns & Rejections end-to-end on an isolated QA copy (QA_MASTER_DB / QA_TENANT_DB), driven through the real
// WinForms page as Staff and Manager, with API and read-only SQL checks after every step.
//   B: customer return   Paid -> Delivered -> Return Items (2 of 3) -> Receive -> Inspect (1 ok, 1 defective) -> Restock + Quarantine
//   C: refused delivery  Paid -> Out for Delivery -> Reject Delivery -> Receive -> Inspect (2 defective) -> Quarantine
//   Legacy order #210 (no verified deduction), duplicates (same request key, repeated receive / decide), filter, screens.
internal sealed partial class Qa
{
    private const string RamCode = "DEMO-P-0068", CpuCode = "DEMO-P-0121";

    private static Account Demo(string role)
    {
        var line = File.ReadAllLines(@"C:\Users\franc\IT13_TestData\demo_accounts.txt").First(l => l.TrimStart().StartsWith(role + " "));
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new Account(parts.First(p => p.Contains('@')), parts[^1]);
    }

    private async Task<string> Stock(string code) =>
        $"Available {await BranchQty(1, code):0} / Pending {await BranchQty(1, code, "PendingInspection"):0} / Quarantine {await BranchQty(1, code, "Quarantine"):0} / company {await CompanyQty(code):0}";

    // Ledger rows for one order: "Type:Bucket rows,sum" in order of first appearance.
    private async Task<string> OrderLedger(int orderId) => string.Join(" ; ", (await QueryAsync(TenantDb,
        $"SELECT MovementType, Bucket, COUNT(*), SUM(QuantityChange) FROM StockMovements WHERE OrderId={orderId} GROUP BY MovementType, Bucket ORDER BY MIN(StockMovementId)"))
        .Select(r => $"{r[0]}:{r[1]} {r[2]},{Convert.ToDecimal(r[3]):+0;-0}"));

    // Read-only layout check: the order lines row must be fully visible with the explanation and buttons shown.
    private async Task ReturnsViewAsync()
    {
        var dash = await SignInThroughUiAsync(Demo("Admin"), "80_view_signed_in");
        var page = await VisitAsync(dash, "Returns & Rejections", 2500);
        int order = Convert.ToInt32(await ScalarAsync(TenantDb, "SELECT MAX(o.OrderId) FROM Orders o WHERE EXISTS (SELECT 1 FROM SalesReturns r WHERE r.OrderId=o.OrderId AND r.ReturnType='CustomerReturn')"));
        foreach (var (w, name) in new[] { (1500, "normal"), (dash.MinimumSize.Width, "narrow") })
        {
            dash.Size = new Size(w, 960); await Task.Delay(1200);
            Field<TextBox>(page, "orderSearch").Text = order.ToString();
            await (Task)page.GetType().GetMethod("SearchOrdersAsync", F)!.Invoke(page, null)!;
            page.GetType().GetMethod("SelectOrder", F)!.Invoke(page, [order]);
            await (Task)page.GetType().GetMethod("LoadOrderAsync", F)!.Invoke(page, [(int?)order])!;
            await Task.Delay(800);
            Shot(dash, $"81_order_{order}_{name}");
            var lines = Field<DataGridView>(page, "lineGrid");
            bool full = lines.Rows.Count > 0 && lines.GetRowDisplayRectangle(0, false).Height == lines.Rows[0].Height;
            var hint = Field<Label>(page, "orderHint");
            Record("UI", $"Order #{order} at {w}px: order line row fully visible; hint shown", "row visible / hint visible",
                $"{(full ? "row visible" : $"row cut ({lines.GetRowDisplayRectangle(0, false).Height}/{(lines.Rows.Count > 0 ? lines.Rows[0].Height : 0)} px)")} / {(hint.Visible && FullyVisible(hint) ? "hint visible" : "hint hidden")}");
        }
        dash.Close();
    }

    private async Task ReturnsFixAsync()
    {
        Log($"Target databases: {MasterDb} / {TenantDb}");
        var admin = Demo("Admin"); var manager = Demo("Manager"); var staff = Demo("Staff");
        adminTok = await TokenAsync(admin); managerTok = await TokenAsync(manager); staffTok = await TokenAsync(staff);
        int ram = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT ProductId FROM Products WHERE ProductCode=N'{RamCode}'"));
        int cpu = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT ProductId FROM Products WHERE ProductCode=N'{CpuCode}'"));

        // ---------- setup: fictional customer assigned to Staff, two fresh sales (API as Manager) ----------
        var (_, team) = await CallAsync(managerTok, HttpMethod.Get, "tenant/1/team");
        var staffId = team.EnumerateArray().First(m => string.Equals(m.GetProperty("email").GetString(), staff.Email, StringComparison.OrdinalIgnoreCase)).GetProperty("userId").GetString();
        var cust = await CallAsync(managerTok, HttpMethod.Post, "tenant/1/customers", new { customerName = "Marco Dela Peña (Returns QA)", emailAddress = "marco.returns@example.invalid", phoneNumber = "0917-555-0199", address = "Lanang, Davao City" });
        int customerId = cust.Body.GetProperty("customerId").GetInt32();
        var assign = await CallAsync(managerTok, HttpMethod.Post, $"tenant/1/customers/{customerId}/assignments", new { userId = staffId });
        string ramStart = await Stock(RamCode), cpuStart = await Stock(CpuCode);
        var saleB = await CallAsync(managerTok, HttpMethod.Post, "tenant/1/orders", new { customerId, branchId = 1, clientRequestId = Guid.NewGuid(), items = new[] { new { productId = ram, quantity = 3 } } });
        var saleC = await CallAsync(managerTok, HttpMethod.Post, "tenant/1/orders", new { customerId, branchId = 1, clientRequestId = Guid.NewGuid(), items = new[] { new { productId = cpu, quantity = 2 } } });
        int orderB = saleB.Body.GetProperty("orderId").GetInt32(), orderC = saleC.Body.GetProperty("orderId").GetInt32();
        Record("Setup", "Customer created + assigned to Staff; two sales (HTTP)", "200/200/200/200", $"{cust.Status}/{assign.Status}/{saleB.Status}/{saleC.Status}");
        Record("Setup", $"Order #{orderB}: sale deducts 3 RAM once (SQL ledger)", "Sale:Available 1,-3", await OrderLedger(orderB));
        Log($"RAM before sale: {ramStart}; CPU before sale: {cpuStart}");

        // ---------- Staff in WinForms ----------
        var dash = await SignInThroughUiAsync(staff, "70_staff_signed_in");
        var page = await VisitAsync(dash, "Returns & Rejections", 2500);
        Shot(dash, "71_returns_staff_start");
        async Task Open(int orderId)
        {
            Field<TextBox>(page, "orderSearch").Text = orderId.ToString();
            await (Task)page.GetType().GetMethod("SearchOrdersAsync", F)!.Invoke(page, null)!;
            page.GetType().GetMethod("SelectOrder", F)!.Invoke(page, [orderId]);
            await (Task)page.GetType().GetMethod("LoadOrderAsync", F)!.Invoke(page, [(int?)orderId])!;
            await Task.Delay(300);
        }
        string Hint() => Field<Label>(page, "orderHint").Text.Replace("\n", " | ");
        bool On(string b) => Field<Button>(page, b).Enabled;
        async Task<string> Act(string button, Func<Form, Task>? fill = null, string? confirmTitle = null, Func<Form, bool>? match = null)
        {
            var msg = Field<Label>(page, "message"); var before = msg.Text;
            page.BeginInvoke(() => Field<Button>(page, button).PerformClick());
            if (confirmTitle is not null) await PressAsync(confirmTitle, 6);
            if (fill is not null)
            {
                await WaitForAsync(() => Dialog(match!) is not null, 10000);
                var dlg = Dialog(match!);
                if (dlg is null) return "dialog not opened";
                await fill(dlg);
                dlg.AcceptButton!.PerformClick();
            }
            await WaitForAsync(() => msg.Text != before && !Field<bool>(page, "busy"), 20000);
            await Task.Delay(600);
            if (await DismissMessageBoxAsync(null, 300)) return "MESSAGE BOX: " + LastMessageText;
            return msg.Text.Replace("\n", " | ");
        }
        static TextBox Text(Form d) => All(d).OfType<TextBox>().First(t => t.Parent is not NumericUpDown);

        // B1. Paid order: explanation instead of a silently disabled button.
        await Open(orderB);
        Record("UI B", $"#{orderB} Paid: Return Items disabled and explained", "disabled / Mark it Delivered first / Out for Delivery first",
            $"{(On("returnButton") ? "enabled" : "disabled")} / {(Hint().Contains("Mark it Delivered first") ? "Mark it Delivered first" : Hint())} / {(Hint().Contains("Out for Delivery first") ? "Out for Delivery first" : Hint())}");
        // B2. Mark Delivered (Staff).
        var delivered = await Act("deliverButton", confirmTitle: "Order");
        Record("UI B", "Staff: Mark Delivered → order status; hint now ready", "Delivered / Return Items is ready: 3 units eligible",
            $"{await ScalarAsync(TenantDb, $"SELECT Status FROM Orders WHERE OrderId={orderB}")} / {(Hint().Contains("Return Items is ready: 3 units eligible") ? "Return Items is ready: 3 units eligible" : Hint())}");
        // B3. Return 2 of 3 with the status filter on 'Completed' (would hide the new AwaitingReceipt record).
        var filter = Field<ComboBox>(page, "statusFilter");
        filter.SelectedItem = "Completed"; await Task.Delay(1500);
        var ramBeforeReturn = await Stock(RamCode);
        var created = await Act("returnButton", async d =>
        {
            All(d).OfType<NumericUpDown>().First().Value = 2;
            Text(d).Text = "Customer ordered one kit too many; two sealed, one opened";
            Shot(d, "72_return_items_dialog"); await Task.CompletedTask;
        }, match: f => f.Text.StartsWith("Return items from order"));
        int retB = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT MAX(SalesReturnId) FROM SalesReturns WHERE OrderId={orderB}") ?? 0);
        var selected = Field<DataGridView>(page, "returnGrid").CurrentRow?.Cells["ID"].Value?.ToString();
        Shot(dash, "73_return_created_highlighted");
        Record("UI B", "Return created: record selected + highlighted, next action shown", $"{retB} / {retB} / Next: Receive",
            $"{selected} / {Field<int?>(page, "highlightReturnId")} / {(created.Contains("Next: Receive") ? "Next: Receive" : created)}");
        Record("UI B", "Status filter that would hide the new record is reset and explained", "All statuses / explained",
            $"{filter.SelectedItem} / {(created.Contains("status filter was 'Completed'") ? "explained" : "not explained")}");
        Record("Stock B", "Return request: sellable stock untouched, nothing pending yet", ramBeforeReturn, await Stock(RamCode));
        Record("UI B", "Hint after claiming 2 of 3", "Return Items is ready: 1 unit eligible", Hint().Contains("Return Items is ready: 1 unit eligible") ? "Return Items is ready: 1 unit eligible" : Hint());

        // B4. Duplicate submission: the same request key sent twice at once (what a retry / double-submit produces).
        var key = Guid.NewGuid();
        var dupBody = new { orderId = orderB, returnType = "CustomerReturn", reason = "Duplicate-submission test", clientRequestId = key, items = new[] { new { orderItemId = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT OrderItemId FROM OrderItems WHERE OrderId={orderB}")), quantity = 1 } } };
        var dups = await Task.WhenAll(CallAsync(staffTok, HttpMethod.Post, "tenant/1/returns", dupBody), CallAsync(staffTok, HttpMethod.Post, "tenant/1/returns", dupBody));
        Record("Duplicate", "Same return request twice at once: one record, units claimed once", "200,200 / 1 record / duplicate flagged / claimed 3 of 3",
            $"{string.Join(",", dups.Select(d => d.Status))} / {await ScalarAsync(TenantDb, $"SELECT COUNT(*) FROM SalesReturns WHERE ClientRequestId='{key}'")} record / " +
            $"{(dups.Any(d => d.Body.GetProperty("data").GetProperty("duplicate").GetBoolean()) ? "duplicate flagged" : "no duplicate flag")} / claimed {await ScalarAsync(TenantDb, $"SELECT b.ReturnedQuantity FROM OrderItemReturnBalances b JOIN OrderItems i ON i.OrderItemId=b.OrderItemId WHERE i.OrderId={orderB}")} of 3");
        var over = await CallAsync(staffTok, HttpMethod.Post, "tenant/1/returns", dupBody with { });
        var extra = await CallAsync(staffTok, HttpMethod.Post, "tenant/1/returns", new { dupBody.orderId, dupBody.returnType, reason = "One more than sold", clientRequestId = Guid.NewGuid(), dupBody.items });
        Record("Duplicate", "Retry with the same key again → original; new key beyond the 3 sold → refused", "200 / 409", $"{over.Status} / {extra.Status}");
        await Open(orderB);
        Record("UI B", "All units claimed: Return Items disabled with the reason", "disabled / already claimed",
            $"{(On("returnButton") ? "enabled" : "disabled")} / {(Hint().Contains("already claimed") ? "already claimed" : Hint())}");
        Record("Stock B", "Duplicate tests changed no stock", ramBeforeReturn, await Stock(RamCode));

        // B5. Receive (Staff) → Pending Inspection only.
        await (Task)page.GetType().GetMethod("LoadReturnsAsync", F)!.Invoke(page, [(int?)retB])!;
        var received = await Act("receiveButton", d => Task.CompletedTask, match: f => f.Text.StartsWith("Receive "));
        Record("UI B", "Staff: Receive → next action Inspect", "Next: Inspect", received.Contains("Next: Inspect") ? "Next: Inspect" : received);
        Record("Stock B", "Received 2: Pending +2, Available unchanged", "Available 49 / Pending 2 / Quarantine 0 / company 49", await Stock(RamCode));
        var reRecv = await CallAsync(staffTok, HttpMethod.Post, $"tenant/1/returns/{retB}/receive", new { receivingBranchId = 1 });
        Record("Duplicate", "Receive again → refused, no extra pending stock", "409 / Pending 2", $"{reRecv.Status} / Pending {await BranchQty(1, RamCode, "PendingInspection"):0}");
        // B6. Inspect (Staff): 1 resellable, 1 defective.
        var inspected = await Act("inspectButton", async d =>
        {
            All(d).OfType<NumericUpDown>().First().Value = 1;
            Text(d).Text = "One sealed kit OK; one module fails MemTest";
            await Task.CompletedTask;
        }, match: f => f.Text.StartsWith("Inspect "));
        Record("UI B", "Staff: Inspect → Decide stays disabled; next step names Manager/Admin", "disabled / Manager or Admin",
            $"{(On("decideButton") ? "enabled" : "disabled")} / {(Field<Label>(page, "returnSummary").Text.Contains("Manager or Admin") ? "Manager or Admin" : Field<Label>(page, "returnSummary").Text)}");
        var staffDecide = await CallAsync(staffTok, HttpMethod.Post, $"tenant/1/return-inspections/{await ScalarAsync(TenantDb, $"SELECT MIN(ri.ReturnInspectionId) FROM ReturnInspections ri JOIN SalesReturnItems i ON i.SalesReturnItemId=ri.SalesReturnItemId WHERE i.SalesReturnId={retB}")}/decide", new { action = "Restock" });
        Record("Roles", "Staff cannot make the stock decision (API)", 403, staffDecide.Status);
        Record("Stock B", "Inspection changes no stock", "Available 49 / Pending 2 / Quarantine 0 / company 49", await Stock(RamCode));

        // ---------- C: refused delivery (Staff) ----------
        await Open(orderC);
        Record("UI C", $"#{orderC} Paid: Reject Delivery explained", "disabled / Out for Delivery first", $"{(On("rejectButton") ? "enabled" : "disabled")} / {(Hint().Contains("Out for Delivery first") ? "Out for Delivery first" : Hint())}");
        await Act("dispatchButton", confirmTitle: "Order");
        Record("UI C", "Out for Delivery: Reject ready, Return explained", "enabled / disabled / still Out for Delivery",
            $"{(On("rejectButton") ? "enabled" : "disabled")} / {(On("returnButton") ? "enabled" : "disabled")} / {(Hint().Contains("still Out for Delivery") ? "still Out for Delivery" : Hint())}");
        var cpuBefore = await Stock(CpuCode);
        var rejected = await Act("rejectButton", async d => { Text(d).Text = "Customer refused: box crushed in transit"; await Task.CompletedTask; }, match: f => f.Text.StartsWith("Reject delivery of order"));
        int retC = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT MAX(SalesReturnId) FROM SalesReturns WHERE OrderId={orderC}") ?? 0);
        Record("UI C", "Rejection recorded: highlighted, next action Receive, order DeliveryRejected",
            $"{retC} / Next: Receive / DeliveryRejected",
            $"{Field<DataGridView>(page, "returnGrid").CurrentRow?.Cells["ID"].Value} / {(rejected.Contains("Next: Receive") ? "Next: Receive" : rejected)} / {await ScalarAsync(TenantDb, $"SELECT Status FROM Orders WHERE OrderId={orderC}")}");
        Record("Stock C", "Rejection: stock untouched until received", cpuBefore, await Stock(CpuCode));
        var reReject = await CallAsync(staffTok, HttpMethod.Post, "tenant/1/returns", new { orderId = orderC, returnType = "DeliveryRejection", reason = "again", clientRequestId = Guid.NewGuid() });
        Record("Duplicate", "Second rejection of the same delivery refused", 409, reReject.Status);
        await Act("receiveButton", d => Task.CompletedTask, match: f => f.Text.StartsWith("Receive "));
        Record("Stock C", "Received 2 into Pending Inspection", "Available 50 / Pending 2 / Quarantine 0 / company 50", await Stock(CpuCode));
        await Act("inspectButton", async d => { All(d).OfType<NumericUpDown>().First().Value = 0; Text(d).Text = "Both boxes crushed; bent socket pins"; await Task.CompletedTask; }, match: f => f.Text.StartsWith("Inspect "));
        Shot(dash, "74_staff_after_inspect");
        dash.Close(); await Task.Delay(600);

        // ---------- Manager decides ----------
        dash = await SignInThroughUiAsync(manager, "75_manager_signed_in");
        page = await VisitAsync(dash, "Returns & Rejections", 2500);
        async Task<string> Decide(int returnId, string condition, string action)
        {
            await (Task)page.GetType().GetMethod("LoadReturnsAsync", F)!.Invoke(page, [(int?)returnId])!;
            var detail = Field<DataGridView>(page, "detailGrid");
            var row = detail.Rows.Cast<DataGridViewRow>().First(r => r.Cells["Condition"].Value?.ToString() == condition && r.Cells["Disposition"].Value?.ToString() == "AwaitingDecision");
            detail.CurrentCell = row.Cells["Product"]; await Task.Delay(300);
            return await Act("decideButton", async d =>
            {
                var combo = All(d).OfType<ComboBox>().First();
                combo.SelectedIndex = combo.Items.Cast<object>().Select(i => i.ToString()!).ToList().FindIndex(t => t.StartsWith(action));
                await Task.CompletedTask;
            }, match: f => f.Text.StartsWith("Decide inspection line"));
        }
        var restock = await Decide(retB, "Resellable", "Restock");
        Record("Stock B", "Manager: Restock 1 resellable → Available +1", "Available 50 / Pending 1 / Quarantine 0 / company 50", await Stock(RamCode));
        var quarantine = await Decide(retB, "Defective", "Quarantine");
        Record("Stock B", "Manager: Quarantine 1 defective → Quarantine +1, never Available", "Available 50 / Pending 0 / Quarantine 1 / company 50", await Stock(RamCode));
        Record("UI B", "Next step after decisions (quarantined unit left)", "decide the quarantined units", quarantine.Contains("decide the quarantined units") ? "decide the quarantined units" : quarantine);
        var restockedLine = await ScalarAsync(TenantDb, $"SELECT ri.ReturnInspectionId FROM ReturnInspections ri JOIN SalesReturnItems i ON i.SalesReturnItemId=ri.SalesReturnItemId WHERE i.SalesReturnId={retB} AND ri.Condition='Resellable'");
        var again = await CallAsync(managerTok, HttpMethod.Post, $"tenant/1/return-inspections/{restockedLine}/decide", new { action = "Restock" });
        Record("Duplicate", "Restock the same line again → refused, Available unchanged", "409 / Available 50", $"{again.Status} / Available {await BranchQty(1, RamCode):0}");
        Record("Ledger B", $"Order #{orderB} ledger: each movement once", "Sale:Available 1,-3 ; ReturnReceived:PendingInspection 1,+2 ; ReturnRestocked:PendingInspection 1,-1 ; ReturnRestocked:Available 1,+1 ; ReturnQuarantined:PendingInspection 1,-1 ; ReturnQuarantined:Quarantine 1,+1",
            await OrderLedger(orderB));

        var quarantinedC = await Decide(retC, "Defective", "Quarantine");
        Record("Stock C", "Refused delivery ends in Quarantine (2), Available unchanged", "Available 50 / Pending 0 / Quarantine 2 / company 50", await Stock(CpuCode));
        Record("Ledger C", $"Order #{orderC} ledger: each movement once", "Sale:Available 1,-2 ; ReturnReceived:PendingInspection 1,+2 ; ReturnQuarantined:PendingInspection 1,-2 ; ReturnQuarantined:Quarantine 1,+2",
            await OrderLedger(orderC));

        // Withdraw the duplicate-test return (Manager, Cancel Return) so order B has 1 eligible unit again.
        int dupReturn = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT SalesReturnId FROM SalesReturns WHERE ClientRequestId='{key}'"));
        await (Task)page.GetType().GetMethod("LoadReturnsAsync", F)!.Invoke(page, [(int?)dupReturn])!;
        var cancelled = await Act("cancelReturnButton", async d => { Text(d).Text = "Test request withdrawn"; await Task.CompletedTask; }, match: f => f.Text.StartsWith("Cancel RET"));
        Record("UI B", "Manager: Cancel Return releases the claim (no stock change)", "Cancelled / claimed 2 / Available 50",
            $"{await ScalarAsync(TenantDb, $"SELECT Status FROM SalesReturns WHERE SalesReturnId={dupReturn}")} / claimed {await ScalarAsync(TenantDb, $"SELECT b.ReturnedQuantity FROM OrderItemReturnBalances b JOIN OrderItems i ON i.OrderItemId=b.OrderItemId WHERE i.OrderId={orderB}")} / Available {await BranchQty(1, RamCode):0}");

        // ---------- legacy order and other explanations (Manager) ----------
        int salesReturnsBefore = Convert.ToInt32(await ScalarAsync(TenantDb, "SELECT COUNT(*) FROM SalesReturns"));
        await Open(210);
        Shot(dash, "76_legacy_order_210");
        var legacyApi = await CallAsync(managerTok, HttpMethod.Post, "tenant/1/returns", new { orderId = 210, returnType = "CustomerReturn", reason = "legacy test", clientRequestId = Guid.NewGuid(), items = new[] { new { orderItemId = 210, quantity = 1 } } });
        Record("Legacy", "#210 (Delivered, sold before stock tracking): 0 eligible, Return disabled + explained, API refuses, nothing written",
            "0 eligible / disabled / before stock tracking / 409 / +0 returns / 0 Sale rows",
            $"{Field<DataGridView>(page, "lineGrid").Rows[0].Cells["Eligible"].Value} eligible / {(On("returnButton") ? "enabled" : "disabled")} / {(Hint().Contains("before stock tracking") ? "before stock tracking" : Hint())} / {legacyApi.Status} / " +
            $"+{Convert.ToInt32(await ScalarAsync(TenantDb, "SELECT COUNT(*) FROM SalesReturns")) - salesReturnsBefore} returns / {await ScalarAsync(TenantDb, "SELECT COUNT(*) FROM StockMovements WHERE OrderId=210 AND MovementType='Sale'")} Sale rows");
        await Open(212);
        Record("UI", "#212 rejected delivery: both actions explained", "already rejected", Hint().Contains("already rejected") ? "already rejected" : Hint());
        await Open(213);
        Record("Practice", "#213 untouched: Delivered, Return Items ready with 2 units", "enabled / Return Items is ready: 2 units eligible",
            $"{(On("returnButton") ? "enabled" : "disabled")} / {(Hint().Contains("Return Items is ready: 2 units eligible") ? "Return Items is ready: 2 units eligible" : Hint())}");

        // ---------- widths ----------
        foreach (var (w, name) in new[] { (1500, "normal"), (dash.MinimumSize.Width, "narrow") })
        {
            dash.Size = new Size(w, 960); await Task.Delay(1200);
            await Open(213);
            Shot(dash, $"77_returns_{name}");
            var hint = Field<Label>(page, "orderHint");
            var clipped = All(page).OfType<Button>().Where(b => b.Visible && !FullyVisible(b)).Select(b => b.Text).ToList();
            if (!FullyVisible(hint)) clipped.Add("order hint");
            Record("UI", $"Returns page at {w}px: hint and buttons not cut off horizontally", "none", clipped.Count == 0 ? "none" : string.Join(", ", clipped));
        }
        dash.Close();
        Log($"Practice order ready: #213; test orders #{orderB} (customer return) and #{orderC} (refused delivery)");
    }
}
