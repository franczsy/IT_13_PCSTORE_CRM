using System.Text.Json;
using PrintConnect.WinForms;

// Targeted retest on the existing QA data after fixing the archived-product edit bug and the harness checks.
internal sealed partial class Qa
{
    private async Task RetestAsync()
    {
        LoadAccounts();
        adminTok = await TokenAsync(accounts["admin"]);
        foreach (var c in new[] { P1, P2, P3, P4 }) ids[c] = Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT ProductId FROM Products WHERE ProductCode=N'{c}'"));
        northId = Convert.ToInt32(await ScalarAsync(TenantDb, "SELECT BranchId FROM Branches WHERE BranchCode=N'NORTH'"));
        var dash = await SignInThroughUiAsync(accounts["admin"], "30_retest_signed_in");

        // 1. Archived product edit (bug fix): archive P4 again through WinForms, edit it, expect it to stay archived.
        Record("Retest", "Before retest P4 state (reactivated by the bug in the first run)", "active", Convert.ToBoolean(await ScalarAsync(TenantDb, $"SELECT IsActive FROM Products WHERE ProductCode=N'{P4}'")) ? "active" : "archived", result: "Info");
        var catalog = await VisitAsync(dash, "Products", 1800);
        SelectRow(All(catalog).OfType<DataGridView>().First(), P4);
        catalog.BeginInvoke(() => All(catalog).OfType<Button>().First(b => b.Text == "Archive Product").PerformClick());
        var confirmed = await PressAsync("Confirm", 6);
        await Task.Delay(1800);
        Record("Retest", "Archive P4 through WinForms (SQL IsActive)", "confirm shown / 0", $"{(confirmed ? "confirm shown" : "no confirm")} / {(Convert.ToBoolean(await ScalarAsync(TenantDb, $"SELECT IsActive FROM Products WHERE ProductCode=N'{P4}'")) ? 1 : 0)}");
        await EditProductUiAsync(dash, P4, "Arctic P12 PWM Case Fan", 399m);
        Record("Retest", "Edit archived P4 through WinForms keeps it archived; edit saved (SQL)", "0 / Arctic P12 PWM Case Fan / 399.00",
            string.Join(" / ", (await QueryAsync(TenantDb, $"SELECT CASE WHEN IsActive=1 THEN '1' ELSE '0' END, ProductName, CONVERT(varchar, UnitPrice) FROM Products WHERE ProductCode=N'{P4}'"))[0]));

        // 2. Products grid (WinForms) vs API vs SQL, read on the Products page itself.
        catalog = await VisitAsync(dash, "Products", 2000);
        Shot(dash, "31_retest_products");
        var grid = All(catalog).OfType<DataGridView>().First();
        var ui = grid.Rows.Cast<DataGridViewRow>().Select(r => (Item: r.DataBoundItem!, Price: r.Cells.Cast<DataGridViewCell>().First(c => c.OwningColumn.DataPropertyName == "PricePHP").FormattedValue?.ToString()))
            .ToDictionary(x => (string)x.Item.GetType().GetProperty("Code")!.GetValue(x.Item)!, x => x);
        var (_, apiProducts) = await CallAsync(adminTok, HttpMethod.Get, "tenant/1/products");
        var expected = new Dictionary<string, string>
        {
            [P1] = "Kingston NV2 1TB NVMe SSD | 3450.00 | Active", [P2] = "Corsair Vengeance LPX 16GB DDR4 3200 | 2590.00 | Active",
            [P3] = "Seasonic Focus GX-650 PSU | 4890.00 | Active", [P4] = "Arctic P12 PWM Case Fan | 399.00 | Archived"
        };
        foreach (var (code, exp) in expected)
        {
            string uiObs = ui.TryGetValue(code, out var u)
                ? $"{u.Item.GetType().GetProperty("Name")!.GetValue(u.Item)} | {(decimal)u.Item.GetType().GetProperty("PricePHP")!.GetValue(u.Item)!:0.00} | {u.Item.GetType().GetProperty("Status")!.GetValue(u.Item)}"
                : "missing";
            var ap = apiProducts.EnumerateArray().First(p => p.GetProperty("productCode").GetString() == code);
            var s = (await QueryAsync(TenantDb, $"SELECT ProductName, UnitPrice, IsActive FROM Products WHERE ProductCode=N'{code}'"))[0];
            Record("Retest", $"{code} Products grid (WinForms; shown price '{(u.Price ?? "-")}')", exp, uiObs);
            Record("Retest", $"{code} API", exp, $"{ap.GetProperty("productName").GetString()} | {ap.GetProperty("unitPrice").GetDecimal():0.00} | {(ap.GetProperty("isActive").GetBoolean() ? "Active" : "Archived")}");
            Record("Retest", $"{code} SQL", exp, $"{s[0]} | {(decimal)s[1]!:0.00} | {((bool)s[2]! ? "Active" : "Archived")}");
        }

        // 3. Duplicate SKU through WinForms: the dialog text must explain the refusal.
        var addBtn = All(catalog).OfType<Button>().First(b => b.Text.Contains("Add Product"));
        var dup = await OpenModalAsync(catalog, addBtn, f => f.Text == "Add Product");
        All(dup!).OfType<TextBox>().ElementAt(0).Text = P1; All(dup!).OfType<TextBox>().ElementAt(1).Text = "Duplicate SKU attempt";
        All(dup!).OfType<NumericUpDown>().First().Value = 100;
        All(dup!).OfType<Button>().First(b => b.Text == "Save").PerformClick();
        var shown = await DismissMessageBoxAsync(null, 8000);
        var text = LastMessageText.Replace("\r", " ").Replace("\n", " ");
        Record("Retest", "Duplicate SKU in WinForms: message (own process) / SQL rows", "Request failed (409) / 1",
            $"{(shown ? (text.Length > 60 ? text[..60] + "…" : text) : "no message")} / {await ScalarAsync(TenantDb, $"SELECT COUNT(*) FROM Products WHERE ProductCode=N'{P1}'")}",
            pass: shown && text.Contains("409") && Convert.ToInt32(await ScalarAsync(TenantDb, $"SELECT COUNT(*) FROM Products WHERE ProductCode=N'{P1}'")) == 1);

        // 4. Screens at normal and narrower width with the scroll-aware clipping check.
        foreach (var (section, name) in new[] { ("Returns & Rejections", "11_returns"), ("Inventory", "09_inventory"), ("Complaints", "10_complaints"), ("Products", "18_products") })
        {
            dash.Size = new Size(1500, 960);
            var page = await VisitAsync(dash, section, 2200);
            var clippedNormal = All(page).OfType<Button>().Where(b => b.Visible && !FullyVisible(b)).Select(b => b.Text).ToList();
            Shot(dash, name + "_normal");
            dash.Size = new Size(dash.MinimumSize.Width, 900);
            await Task.Delay(900);
            Shot(dash, name + "_narrow");
            var clipped = clippedNormal.Concat(All(page).OfType<Button>().Where(b => b.Visible && !FullyVisible(b)).Select(b => b.Text)).Distinct().ToList();
            Record("Retest", $"{section}: no horizontally clipped buttons at 1500 px and {dash.MinimumSize.Width} px", "none", clipped.Count == 0 ? "none" : string.Join(", ", clipped));
        }
        dash.Close();
    }
}
