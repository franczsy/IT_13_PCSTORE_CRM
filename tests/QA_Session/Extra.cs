using System.Text.Json;
using PrintConnect.WinForms;

// Extra checks: transfer idempotency under concurrency, rating rules, complaint validation / stale edit / Staff
// read-only review through the real dialog, Stock Transfers and Leads pages.
internal sealed partial class Qa
{
    private async Task ExtraAsync()
    {
        LoadAccounts();
        adminTok = await TokenAsync(accounts["admin"]); managerTok = await TokenAsync(accounts["manager"]);
        foreach (var c in new[] { P1, P2, P3, P4 }) ids[c] = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT ProductId FROM Products WHERE ProductCode=N'{c}'"));
        northId = Convert.ToInt32(await ScalarAsync(TenantDb, "SELECT BranchId FROM Branches WHERE BranchCode=N'NORTH'"));

        // 1. Same transfer submitted twice at the same time (double-click / retry): one transfer, stock moved once.
        var key = Guid.NewGuid();
        var body = new { fromBranchId = 1, toBranchId = northId, clientRequestId = key, notes = "QA concurrent duplicate", items = new[] { new { productId = ids[P3], quantity = 1m } } };
        var results = await Task.WhenAll(CallAsync(managerTok, HttpMethod.Post, "tenant/1/stock-transfers", body), CallAsync(managerTok, HttpMethod.Post, "tenant/1/stock-transfers", body));
        var transferIds = results.Select(r => r.Body.ValueKind == JsonValueKind.Object && r.Body.TryGetProperty("stockTransferId", out var t) ? t.GetInt32() : -1).Distinct().ToList();
        Record("Edge", "Concurrent duplicate transfer (same key): statuses / transfers / ledger rows / P3 Main-North", "200,200 / 1 / 2 / 1-1",
            $"{string.Join(",", results.Select(r => r.Status))} / {transferIds.Count} / " +
            $"{await ScalarAsync(TenantDb, $"SELECT COUNT(*) FROM StockMovements WHERE ProductId={ids[P3]} AND MovementType IN ('TransferOut','TransferIn')")} / {await BranchQty(1, P3):0}-{await BranchQty(northId, P3):0}");
        var tooMany = await CallAsync(managerTok, HttpMethod.Post, "tenant/1/stock-transfers", new { fromBranchId = 1, toBranchId = northId, clientRequestId = Guid.NewGuid(), items = new[] { new { productId = ids[P3], quantity = 5m } } });
        Record("Edge", "Transfer more than available refused, nothing moved", "409 / P3 Main 1", $"{tooMany.Status} / P3 Main {await BranchQty(1, P3):0}");

        // 2. Rating rules (API used by Customer Inquiries).
        var before = Convert.ToInt32(await ScalarAsync(TenantDb, "SELECT COUNT(*) FROM Inquiries"));
        var onInquiry = await CallAsync(adminTok, HttpMethod.Post, "tenant/1/inquiries", new { customerName = "Rating Rule", emailAddress = "r@example.invalid", subject = "Stock question", message = "Is the 2TB in?", type = "Inquiry", rating = 4 });
        var outOfRange = await CallAsync(adminTok, HttpMethod.Post, "tenant/1/inquiries", new { customerName = "Rating Rule", emailAddress = "r@example.invalid", subject = "Great", message = "x", type = "Feedback", rating = 6 });
        Record("Feedback", "Rating on a non-feedback inquiry / rating 6 refused; no rows added", "400 / 400 / +0",
            $"{onInquiry.Status} / {outOfRange.Status} / +{Convert.ToInt32(await ScalarAsync(TenantDb, "SELECT COUNT(*) FROM Inquiries")) - before}");

        // 3. Complaint dialog: validation, stale edit, Staff read-only.
        var dash = await SignInThroughUiAsync(accounts["admin"], "50_extra_admin");
        var complaints = await VisitAsync(dash, "Complaints", 2000);
        var review = await OpenReviewAsync(complaints);
        var subjectBefore = (string)(await ScalarAsync(TenantDb, "SELECT TOP 1 Subject FROM Complaints ORDER BY ComplaintId"))!;
        Field<TextBox>(review, "customer").Text = "";
        Field<Button>(review, "save").PerformClick();
        await Task.Delay(1500);
        Shot(review, "51_complaint_validation");
        Record("Complaints", "Blank customer name: dialog stays open with an inline error; SQL unchanged", "open / error / Andrea Villanueva",
            $"{(review.Visible ? "open" : "closed")} / {(Field<Label>(review, "error").Visible ? "error" : "no error")} / {await ScalarAsync(TenantDb, "SELECT TOP 1 CustomerName FROM Complaints ORDER BY ComplaintId")}");
        Field<TextBox>(review, "customer").Text = "Andrea Villanueva";
        // Someone else (Manager) saves while the dialog is open.
        var (_, current) = await CallAsync(managerTok, HttpMethod.Get, "tenant/1/complaints/1");
        var mgrEdit = await CallAsync(managerTok, HttpMethod.Put, "tenant/1/complaints/1", new
        {
            customerName = "Andrea Villanueva", emailAddress = "andrea.v@example.invalid", subject = subjectBefore + " (M.2 screw)",
            message = current.GetProperty("message").GetString(), expectedUpdatedAt = current.GetProperty("updatedAt").GetDateTime()
        });
        Field<TextBox>(review, "subject").Text = "Overwrite attempt from a stale window";
        Field<Button>(review, "save").PerformClick();
        await WaitForAsync(() => Field<Label>(review, "error").Text.Contains("changed", StringComparison.OrdinalIgnoreCase), 10000);
        Shot(review, "52_complaint_stale_edit");
        Record("Complaints", "Stale edit: Manager saved first; stale dialog refused with a reason; SQL keeps the Manager's subject", $"200 / refused / {subjectBefore} (M.2 screw)",
            $"{mgrEdit.Status} / {(Field<Label>(review, "error").Text.Contains("changed", StringComparison.OrdinalIgnoreCase) ? "refused" : Field<Label>(review, "error").Text)} / {await ScalarAsync(TenantDb, "SELECT TOP 1 Subject FROM Complaints ORDER BY ComplaintId")}");
        review.Close(); await Task.Delay(500);

        var transfersPage = await VisitAsync(dash, "Stock Transfers", 2500);
        Shot(dash, "53_stock_transfers");
        Record("Stock", "Stock Transfers page lists both transfers", 2, All(transfersPage).OfType<DataGridView>().First().Rows.Count);
        dash.Close(); await Task.Delay(500);

        var staffDash = await SignInThroughUiAsync(accounts["staff"], "54_extra_staff");
        var staffComplaints = await VisitAsync(staffDash, "Complaints", 2000);
        var staffReview = await OpenReviewAsync(staffComplaints);
        Shot(staffReview, "55_staff_complaint_readonly");
        Record("Complaints", "Staff review: details read-only, status changeable", "read-only / status enabled",
            $"{(Field<TextBox>(staffReview, "message").ReadOnly && Field<TextBox>(staffReview, "subject").ReadOnly ? "read-only" : "editable")} / {(Field<ComboBox>(staffReview, "status").Enabled ? "status enabled" : "status disabled")}");
        staffReview.Close(); await Task.Delay(500);
        var leads = await VisitAsync(staffDash, "Leads & Follow-ups", 2500);
        Shot(staffDash, "56_staff_leads");
        var leadText = string.Join(" ", All(leads).OfType<DataGridView>().SelectMany(g => g.Rows.Cast<DataGridViewRow>()).SelectMany(r => r.Cells.Cast<DataGridViewCell>()).Select(c => c.FormattedValue?.ToString()));
        Record("CRM", "Staff Leads & Follow-ups page shows the assigned lead and follow-up", "lead / follow-up",
            $"{(leadText.Contains("2TB SSD") ? "lead" : "no lead")} / {(leadText.Contains("Call about 2TB SSD stock") ? "follow-up" : "no follow-up")}");
        staffDash.Close();
    }

    private async Task LeadsAsync()
    {
        LoadAccounts();
        var staffDash = await SignInThroughUiAsync(accounts["staff"], "54_extra_staff");
        var leads = await VisitAsync(staffDash, "Leads & Follow-ups", 3000);
        Shot(staffDash, "56_staff_leads");
        var leadText = string.Join(" ", All(leads).OfType<DataGridView>().SelectMany(g => g.Rows.Cast<DataGridViewRow>()).SelectMany(r => r.Cells.Cast<DataGridViewCell>()).Select(c => c.FormattedValue?.ToString()));
        Record("CRM", "Staff Leads & Follow-ups page shows the assigned lead and follow-up", "lead / follow-up",
            $"{(leadText.Contains("2TB SSD") ? "lead" : "no lead")} / {(leadText.Contains("Call about 2TB SSD stock") ? "follow-up" : "no follow-up")}");
        staffDash.Close();
    }
    private static async Task<Form> OpenReviewAsync(Form complaints)
    {
        var grid = Field<DataGridView>(complaints, "dataGridView1");
        if (grid.Rows.Count > 0) grid.CurrentCell = grid.Rows[0].Cells.Cast<DataGridViewCell>().First(c => c.Visible);
        complaints.BeginInvoke(() => complaints.GetType().GetMethod("ReviewSelectedAsync", F)!.Invoke(complaints, null));
        await WaitForAsync(() => Dialog(f => f.GetType().Name == "ComplaintReviewDialog") is not null);
        await Task.Delay(500);
        return Dialog(f => f.GetType().Name == "ComplaintReviewDialog")!;
    }
}
