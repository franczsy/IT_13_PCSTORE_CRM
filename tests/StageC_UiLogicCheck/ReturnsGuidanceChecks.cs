using System.Reflection;
using System.Windows.Forms;
using PrintConnect.WinForms;

// Returns & Rejections guidance: why Return Items / Reject Delivery are disabled, the next step for a return,
// and the one-request-at-a-time guard. Pure logic plus button state; no API.
internal static class ReturnsGuidanceChecks
{
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    public static void Run(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check("R: " + name, ok, detail);
        var guidance = typeof(ReturnsForm).Assembly.GetType("PrintConnect.WinForms.ReturnGuidance")!;
        (string? Return, string? Reject) Blockers(string status, int deducted, int eligible, int claimed) =>
            ((string?, string?))guidance.GetMethod("OrderBlockers", F)!.Invoke(null, [status, deducted, eligible, claimed])!;
        string Next(string status, string type, (string, string)[] lines, bool manager) =>
            (string)guidance.GetMethod("NextStep", F)!.Invoke(null, [status, type, lines, manager])!;

        var delivered = Blockers("Delivered", 2, 2, 0);
        Check("Delivered with eligible units: Return ready; Reject explains it was already delivered",
            delivered.Return is null && delivered.Reject!.Contains("already delivered"), $"{delivered}");
        var paid = Blockers("Paid", 2, 2, 0);
        Check("Paid: Return needs Mark Delivered; Reject needs Out for Delivery",
            paid.Return!.Contains("Mark it Delivered") && paid.Reject!.Contains("Out for Delivery first"), $"{paid}");
        var outFor = Blockers("OutForDelivery", 2, 2, 0);
        Check("Out for Delivery: Return explains it must be Delivered; Reject ready",
            outFor.Return!.Contains("still Out for Delivery") && outFor.Reject is null, $"{outFor}");
        var legacy = Blockers("Delivered", 0, 0, 0);
        Check("Legacy Delivered order (no verified deduction): both explain stock tracking",
            legacy.Return!.Contains("before stock tracking") && legacy.Reject == legacy.Return, $"{legacy}");
        var legacyPaid = Blockers("Paid", 0, 0, 0);
        Check("Legacy Paid order: the stock-tracking reason wins (marking it Delivered would not help)",
            legacyPaid.Return!.Contains("before stock tracking") && !legacyPaid.Return.Contains("Mark it Delivered"), $"{legacyPaid}");
        var claimed = Blockers("Delivered", 2, 0, 2);
        Check("All eligible units already claimed", claimed.Return!.Contains("already claimed") && claimed.Return.Contains("2 verified units"), $"{claimed}");
        Check("Cancelled order explains the released deduction", Blockers("Cancelled", 2, 0, 0).Return!.Contains("cancelled"));
        Check("Rejected delivery points to its return", Blockers("DeliveryRejected", 1, 0, 1).Return!.Contains("already rejected"));

        Check("Next step: rejection awaiting receipt -> Receive (cannot be withdrawn)",
            Next("AwaitingReceipt", "DeliveryRejection", [], false) is var a && a.Contains("Receive") && a.Contains("cannot be withdrawn"), a);
        Check("Next step: received -> Inspect (Pending Inspection, not sellable)", Next("Received", "CustomerReturn", [], false).Contains("Inspect"));
        var staffWait = Next("Inspected", "CustomerReturn", [("Resellable", "AwaitingDecision")], false);
        Check("Next step for Staff: a Manager or Admin makes the stock decision", staffWait.Contains("Manager or Admin"), staffWait);
        var mgr = Next("Inspected", "CustomerReturn", [("Defective", "Quarantined")], true);
        Check("Next step for Manager: decide quarantined units", mgr.Contains("quarantined") && !mgr.Contains("Staff cannot"), mgr);
        Check("Next step: completed -> Done", Next("Completed", "CustomerReturn", [("Resellable", "Restocked")], true).StartsWith("Done"));

        // Busy guard: while a request is in flight every action button is disabled.
        using var form = new ReturnsForm();
        _ = form.Handle;
        void Set(string name, object? v) => typeof(ReturnsForm).GetField(name, F)!.SetValue(form, v);
        Button Btn(string name) => (Button)typeof(ReturnsForm).GetField(name, F)!.GetValue(form)!;
        void Invoke(string name) => typeof(ReturnsForm).GetMethod(name, F)!.Invoke(form, null);
        var order = System.Text.Json.JsonDocument.Parse("""
            {"orderId":213,"status":"Delivered","canReturn":true,"canReject":false,"canDeliver":false,"canDispatch":false,"canCancel":false}
            """).RootElement.Clone();
        Set("currentOrder", (System.Text.Json.JsonElement?)order);
        Invoke("UpdateOrderButtons");
        bool before = Btn("returnButton").Enabled;
        Set("busy", true); Invoke("UpdateOrderButtons");
        bool during = Btn("returnButton").Enabled;
        Set("busy", false); Invoke("UpdateOrderButtons");
        Check("Return Items disabled while a request is running, enabled again afterwards",
            before && !during && Btn("returnButton").Enabled, $"before={before} during={during}");
        var hint = (Label)typeof(ReturnsForm).GetField("orderHint", F)!.GetValue(form)!;
        Check("Order hint label sits in the order card and wraps", hint.Parent is not null && hint.Dock == DockStyle.Bottom);
    }
}
