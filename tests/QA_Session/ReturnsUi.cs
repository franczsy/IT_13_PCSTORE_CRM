using System.Text.Json;
using PrintConnect.WinForms;

// Return flow driven through the real Returns & Rejections page and its dialogs (order #2: 1 x QA-RAM-16G at Main).
internal sealed partial class Qa
{
    private async Task ReturnsUiAsync()
    {
        LoadAccounts();
        var p2 = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT ProductId FROM Products WHERE ProductCode=N'{P2}'"));
        var orderId = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT MIN(o.OrderId) FROM Orders o JOIN OrderItems oi ON oi.OrderId=o.OrderId WHERE oi.ProductId={p2} AND o.Status IN (N'Paid', N'Delivered')"));
        async Task<string> P2State() => $"Available {await BranchQty(1, P2):0} / Pending {await BranchQty(1, P2, "PendingInspection"):0} / Quarantine {await BranchQty(1, P2, "Quarantine"):0}";
        async Task<string> Ledger(string type, string bucket) => string.Join(",", (await QueryAsync(TenantDb,
            $"SELECT COUNT(*), ISNULL(SUM(QuantityChange),0) FROM StockMovements WHERE ProductId={p2} AND MovementType=N'{type}' AND Bucket=N'{bucket}' AND OccurredAt > DATEADD(minute,-10,SYSUTCDATETIME())"))[0].Select(v => Convert.ToDecimal(v).ToString("0")));
        Record("Returns UI", $"Start: order #{orderId} status / P2 at Main", "Paid or Delivered / Available 17 / Pending 0 / Quarantine 2",
            $"{await ScalarAsync(TenantDb, $"SELECT Status FROM Orders WHERE OrderId={orderId}")} / {await P2State()}",
            pass: (await P2State()) == "Available 17 / Pending 0 / Quarantine 2");

        var dash = await SignInThroughUiAsync(accounts["admin"], "60_returns_ui_signed_in");
        var page = await VisitAsync(dash, "Returns & Rejections", 2500);
        async Task SelectOrderAsync()
        {
            page.GetType().GetMethod("SelectOrder", F)!.Invoke(page, [orderId]);
            await (Task)page.GetType().GetMethod("LoadOrderAsync", F)!.Invoke(page, [(int?)orderId])!;
            await Task.Delay(500);
        }
        await SelectOrderAsync();

        // 1. Mark Delivered (Yes/No confirmation titled "Order").
        var alreadyDelivered = (string?)await ScalarAsync(TenantDb, $"SELECT Status FROM Orders WHERE OrderId={orderId}") == "Delivered";
        var yes = alreadyDelivered || await PressAsync("Order", 6);
        if (!alreadyDelivered) await WaitForAsync(() => Field<Label>(page, "message").Text.StartsWith("✓"), 10000);
        Record("Returns UI", "Mark Delivered (confirm) → order status", "confirm / Delivered", $"{(yes ? "confirm" : "no confirm")} / {await ScalarAsync(TenantDb, $"SELECT Status FROM Orders WHERE OrderId={orderId}")}");

        // 2. Return Items: 1 unit.
        await SelectOrderAsync();
        var dlg = await OpenModalAsync(page, Field<Button>(page, "returnButton"), f => f.Text.StartsWith("Return items from order"));
        All(dlg!).OfType<NumericUpDown>().First().Value = 1;
        All(dlg!).OfType<TextBox>().First(x => x.Parent is not NumericUpDown).Text = "Customer reports random reboots with this kit";
        Shot(dlg!, "61_return_items_dialog");
        dlg!.AcceptButton!.PerformClick();
        await WaitForAsync(() => !dlg.Visible); await Task.Delay(2500);
        var returnId = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT MAX(SalesReturnId) FROM SalesReturns WHERE OrderId={orderId}"));
        Record("Returns UI", "Return requested: status / stock unchanged", "AwaitingReceipt / Available 17 / Pending 0 / Quarantine 2",
            $"{await ScalarAsync(TenantDb, $"SELECT Status FROM SalesReturns WHERE SalesReturnId={returnId}")} / {await P2State()}");

        // 3. Receive at Main.
        await SelectReturnAsync(page, returnId);
        dlg = await OpenModalAsync(page, Field<Button>(page, "receiveButton"), f => f.Text.StartsWith("Receive "));
        Record("Returns UI", "Receive dialog defaults to the selling branch", "MAIN — Main Branch", All(dlg!).OfType<ComboBox>().First().SelectedItem?.ToString());
        dlg!.AcceptButton!.PerformClick();
        await WaitForAsync(() => !dlg.Visible); await Task.Delay(2500);
        Record("Returns UI", "Received: pending inspection, not sellable; ledger once", "Received / Available 17 / Pending 1 / Quarantine 2 / ReturnReceived 1,1",
            $"{await ScalarAsync(TenantDb, $"SELECT Status FROM SalesReturns WHERE SalesReturnId={returnId}")} / {await P2State()} / ReturnReceived {await Ledger("ReturnReceived", "PendingInspection")}");

        // 4. Inspect: 0 resellable, 1 defective.
        await SelectReturnAsync(page, returnId);
        dlg = await OpenModalAsync(page, Field<Button>(page, "inspectButton"), f => f.Text.StartsWith("Inspect "));
        All(dlg!).OfType<NumericUpDown>().First().Value = 0;
        All(dlg!).OfType<TextBox>().Last(x => x.Parent is not NumericUpDown).Text = "Fails MemTest on stick 2";
        Shot(dlg!, "62_inspect_dialog");
        dlg!.AcceptButton!.PerformClick();
        await WaitForAsync(() => !dlg.Visible); await Task.Delay(2500);
        Record("Returns UI", "Inspected as defective: inspection line awaiting decision", "Defective / AwaitingDecision",
            string.Join(" / ", (await QueryAsync(TenantDb, $"SELECT ri.Condition, ri.Disposition FROM ReturnInspections ri JOIN SalesReturnItems i ON i.SalesReturnItemId=ri.SalesReturnItemId WHERE i.SalesReturnId={returnId}"))[0]));

        // 5. Decide: Quarantine (the only option for a defective unit), then Write off from quarantine.
        foreach (var (step, expectedOptions, reason, expectedState) in new[]
        {
            ("Quarantine", "Quarantine (not sellable)", "", "Available 17 / Pending 0 / Quarantine 3"),
            ("Write off", "Return to supplier|Repaired → Available|Write off / scrap", "Unrepairable memory module", "Available 17 / Pending 0 / Quarantine 2"),
        })
        {
            await SelectReturnAsync(page, returnId);
            var detail = Field<DataGridView>(page, "detailGrid");
            detail.CurrentCell = detail.Rows[0].Cells["Product"]; await Task.Delay(300);
            dlg = await OpenModalAsync(page, Field<Button>(page, "decideButton"), f => f.Text.StartsWith("Decide inspection line"));
            if (dlg is null) { Record("Returns UI", $"Decide ({step}) dialog opens", "open", "not opened"); break; }
            var combo = All(dlg).OfType<ComboBox>().First();
            Record("Returns UI", $"Decide ({step}): options offered", expectedOptions, string.Join("|", combo.Items.Cast<object>().Select(i => i.ToString())));
            combo.SelectedIndex = combo.Items.Count - 1;
            if (reason.Length > 0)
            {
                dlg.AcceptButton!.PerformClick(); await Task.Delay(400);   // no reason yet: validation must keep the dialog open
                Record("Returns UI", "Write-off without a reason is refused in the dialog", "open", dlg.Visible ? "open" : "closed");
                All(dlg).OfType<TextBox>().First(x => x.Parent is not NumericUpDown).Text = reason;
            }
            Shot(dlg, $"63_decide_{step.Replace(' ', '_').ToLowerInvariant()}");
            dlg.AcceptButton!.PerformClick();
            await WaitForAsync(() => !dlg.Visible); await Task.Delay(2500);
            Record("Returns UI", $"After {step}: P2 at Main", expectedState, (await P2State()));
        }
        Record("Returns UI", "Ledger: quarantine and write-off recorded once each (rows,qty)", "Quarantine in 1,1 / write-off 1,-1",
            string.Join(" / ", (await QueryAsync(TenantDb, $"SELECT MovementType, COUNT(*), SUM(QuantityChange) FROM StockMovements WHERE ProductId={p2} AND Bucket=N'Quarantine' AND OccurredAt > DATEADD(minute,-10,SYSUTCDATETIME()) GROUP BY MovementType ORDER BY MIN(StockMovementId)"))
                .Select(r => $"{r[0]} {r[1]},{Convert.ToDecimal(r[2]):0}")), result: "Info");
        Record("Returns UI", "Final line disposition / return status", "WrittenOff / Completed",
            string.Join(" / ", (await QueryAsync(TenantDb, $"SELECT ri.Disposition, r.Status FROM ReturnInspections ri JOIN SalesReturnItems i ON i.SalesReturnItemId=ri.SalesReturnItemId JOIN SalesReturns r ON r.SalesReturnId=i.SalesReturnId WHERE r.SalesReturnId={returnId}"))[0]));
        await SelectReturnAsync(page, returnId);
        Shot(dash, "64_returns_after_writeoff");
        if (Qa.UiErrors.Count == 0 && await DismissMessageBoxAsync(null, 300)) Log("Unexpected message box: " + LastMessageText);
        dash.Close();
    }

    private static async Task SelectReturnAsync(Form page, int returnId)
    {
        await (Task)page.GetType().GetMethod("LoadReturnsAsync", F)!.Invoke(page, [(int?)returnId])!;
        await Task.Delay(400);
    }
}
