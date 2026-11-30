using System.Collections.Generic;
using System.Linq;

namespace PrintConnect.WinForms;

// Plain-language guidance for the Returns & Rejections page. Pure functions (no UI, no I/O) so they can be unit
// tested. They only EXPLAIN the API's rules; the API still decides (eligibility comes from the stock ledger only).
internal static class ReturnGuidance
{
    // Why "Return Items" and "Reject Delivery" are unavailable for an order (null = available).
    // deducted/eligible/claimed are totals over the order lines, as reported by GET orders/{id}/returnable.
    internal static (string? Return, string? Reject) OrderBlockers(string status, int deducted, int eligible, int claimed)
    {
        string? common = status switch
        {
            "Cancelled" => "the order was cancelled and its stock deduction was released, so there is nothing to take back.",
            _ when deducted <= 0 => "this is an older order sold before stock tracking. It has no verified stock deduction, so it " +
                                    "cannot be returned into stock (handle any refund outside the stock workflow).",
            "DeliveryRejected" => "the delivery was already rejected. Follow its return in section 3.",
            _ when eligible <= 0 => $"all {deducted} verified unit{(deducted == 1 ? "" : "s")} {(deducted == 1 ? "is" : "are")} already claimed by earlier returns or rejections ({claimed} claimed).",
            _ => null
        };
        if (common is not null) return (common, common);

        string? ret = status switch
        {
            "Delivered" => null,
            "OutForDelivery" => "the order is still Out for Delivery. Mark it Delivered first, or use Reject Delivery if the customer refused it.",
            "Pending" or "Paid" => $"the order is {status}. Mark it Delivered first (customer returns need a Delivered order).",
            _ => $"the order is {status}; customer returns need a Delivered order."
        };
        string? reject = status switch
        {
            "OutForDelivery" => null,
            "Paid" => "the order is Paid but not on its way. Mark it Out for Delivery first; a delivery can only be rejected while it is out.",
            "Pending" => "the order is Pending (unpaid), so it cannot go out for delivery yet.",
            "Delivered" => "the order was already delivered. Use Return Items for goods the customer brings back.",
            _ => $"the order is {status}; only orders Out for Delivery can be rejected."
        };
        return (ret, reject);
    }

    // One or two lines shown above the order actions.
    internal static string OrderHint(string status, int deducted, int eligible, int claimed)
    {
        var (ret, reject) = OrderBlockers(status, deducted, eligible, claimed);
        string units = $"{eligible} unit{(eligible == 1 ? "" : "s")} eligible";
        if (ret is not null && ret == reject) return "Return Items and Reject Delivery are unavailable: " + ret;
        return (ret is null ? $"↩ Return Items is ready: {units}." : "↩ Return Items is unavailable: " + ret) + "\n" +
               (reject is null ? $"Reject Delivery is ready: all {units} come back as one rejection." : "Reject Delivery is unavailable: " + reject);
    }

    // What to do next with a return (status from the API, inspection lines as (condition, disposition)).
    internal static string NextStep(string status, string returnType, IEnumerable<(string Condition, string Disposition)> lines, bool managerOrAdmin)
    {
        var list = lines.ToList();
        int awaiting = list.Count(l => l.Disposition == "AwaitingDecision");
        int quarantined = list.Count(l => l.Disposition == "Quarantined");
        string decider = managerOrAdmin ? "" : " A Manager or Admin makes this stock decision; Staff cannot.";
        return status switch
        {
            "AwaitingReceipt" => returnType == "DeliveryRejection"
                ? "Next: Receive… when the refused goods are back at a branch. No stock has changed yet; a rejected delivery cannot be withdrawn."
                : "Next: Receive… when the customer hands the goods in. No stock has changed yet" +
                  (managerOrAdmin ? "; Cancel Return withdraws the request." : "."),
            "Received" => "Next: Inspect… and record how many units are resellable or defective. The goods are in Pending Inspection (not sellable).",
            "Inspected" when awaiting > 0 =>
                $"Next: select a line marked AwaitingDecision and choose Decide…: Restock resellable units or Quarantine defective ones ({awaiting} line{(awaiting == 1 ? "" : "s")} waiting).{decider}",
            "Inspected" when quarantined > 0 =>
                $"Next: decide the quarantined units: return to supplier, repaired, or write off ({quarantined} line{(quarantined == 1 ? "" : "s")}).{decider}",
            "Inspected" => "Next: refresh; every line has a decision.",
            "Completed" => "Done: every line has a final decision.",
            "Cancelled" => "Withdrawn before receipt; no stock changed.",
            _ => ""
        };
    }

    // Explains a status filter that would hide the record the user just worked on.
    internal static string FilterNote(string returnNumber, string status, string filter) =>
        $"The status filter was '{filter}', which would hide {returnNumber} (now {status}); showing all statuses.";
}
