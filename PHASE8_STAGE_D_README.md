# PC Store CRM: Phase 8 Stage D (Returns and Rejections)

---

## Architecture and inventory decisions

### 1. Eligibility comes only from a verified deduction
- A line counts as "sold and deducted" only if its `Sale` row exists in the `StockMovements` ledger.
- Lines sold before stock tracking have **0 eligible units**. This covers the demo orders and orders 211–213.
- For those lines, cancelling releases nothing and returning into stock is refused (`NotEligible`).

### 2. Order lifecycle (`Orders.Status`)

| Status | Meaning |
|---|---|
| `Paid` | Sold, not yet handed over |
| `OutForDelivery` | Dispatched to the customer |
| `Delivered` | In the customer's hands |
| `Cancelled` | Cancelled before fulfilment |
| `DeliveryRejected` | The customer refused the delivery |

Rules:
- **Cancel** is allowed only from Pending or Paid (Manager/Admin). It releases only verified deductions, to the branch they came from.
- **Customer returns** require `Delivered`. **Delivery rejections** require `OutForDelivery`.
- Every change is written to the append-only `OrderStatusHistory`, with the reason, the stock effect, the user and the time.
- Order lines, prices and totals are never modified.

### 3. Returns never go straight to sale

```
Request ─▶ (rejection: in transit) ─▶ Receive at branch ─▶ PendingInspection
        ─▶ Inspect (resellable / defective split)
        ─▶ Manager: Restock ─▶ Available
                    Quarantine ─▶ Quarantine ─▶ SupplierReturn | Repaired ─▶ Available | WriteOff
```

- `PendingInspection` and `Quarantine` are **stock buckets** in the existing `BranchInventories` and `StockMovements` tables, at the **receiving** branch.
- Sales only ever read the `Available` bucket, so quarantined or unapproved goods can't be sold.
- The company total (`Inventories`) changes only when `Available` changes.

### 4. No duplicates and no over-returns

| Protection | What it guarantees |
|---|---|
| `OrderItemReturnBalances` | Claimed ≤ eligible, enforced by an atomic conditional update plus a DB CHECK. Holds under concurrency. |
| Idempotency key on return requests | A resubmitted request returns the original return |
| Conditional state transitions | Receive and inspect happen once per return; each decision happens once per line |
| Unique ledger index | Stops any second restock, release or receipt |

### 5. Audit
- Every stock change is a ledger row, with branch, bucket, before/after, user, time and reference.
- Decisions also go to the append-only `ReturnDispositions` log (action, reason, supplier, RMA reference).
- Inspections record the inspector and their notes.

### 6. Permissions

| Action | Staff | Manager | Admin |
|---|:-:|:-:|:-:|
| Find orders, view returns | ✅ | ✅ | ✅ |
| Mark Out for Delivery / Delivered | ✅ | ✅ | ✅ |
| Request a return, record a rejection | ✅ | ✅ | ✅ |
| Receive, inspect | ✅ | ✅ | ✅ |
| Cancel an order, cancel a return | ❌ | ✅ | ✅ |
| Restock, quarantine, supplier return, repaired, write-off | ❌ | ✅ | ✅ |

The Super Admin and other companies get 403.

---

## Orders 212 and 213: controlled correction

**The problem:**
- Both orders were created before stock deduction existed (Stage B).
- They have **no Sale ledger row** and never removed stock. They oversold product 254 (`TEST111`) by 100 and 1,000 units.
- They still count in paid sales (₱500 + ₱5,000).

**The procedure** (Manager or Admin, in WinForms):
1. Open **Returns & Rejections** and search `212`.
2. The summary shows *"Sold before stock tracking: no verified deduction. Cancelling changes NO stock."*
3. Click **Cancel Order**, enter a reason (e.g. *"Test order before stock tracking; units were never available"*), and Save.
4. Repeat for `213`.

**What happens:**
- The status changes from Paid to **Cancelled**, and an `OrderStatusHistory` row records the reason, the user and "No stock movement".
- **No stock is added**: the 1,100 units are not restored, and no ledger row is written.
- The order, its lines, the quantities (100 and 1,000), the prices and the totals stay exactly as they were.
- Paid sales drop by exactly ₱500 and ₱5,000.

This was verified on test copies (tests H1–H5). The cancellation was **not** run on your real database. It is a business decision for you to carry out.

---

## Migration `Phase8D_ReturnsAndRejections` (tenant, additive)

Script files: `DB_SCRIPTS/Phase8D_Tenant_Up.sql` and `Phase8D_Tenant_Down.sql` (reviewed, idempotent). Always run `sqlcmd` with **`-I`**.

**It creates six new tables:**
- `SalesReturns`
- `SalesReturnItems`
- `ReturnInspections`
- `ReturnDispositions` (append-only trigger)
- `OrderItemReturnBalances` (CHECK claimed ≤ eligible)
- `OrderStatusHistory` (append-only trigger)

It has CHECK constraints on types, statuses and quantities, and on "restock only if resellable". **No existing table is altered and no existing row is changed.**

**Rollback (tested):** `Down` drops only these six tables. Orders, stock, branch balances and the ledger are kept.

---

## Tests (isolated copies; `-DataDir` can place them on another drive)

```powershell
powershell -ExecutionPolicy Bypass -File tests\StageD_ReturnsTests.ps1 -BackupDir "<backup folder>" [-ApiBin <api build>] [-DataDir D:\...]
dotnet run --project tests\StageC_UiLogicCheck      # includes Returns page checks
```

---

## Manual WinForms walkthrough

Log in as `admin@pcstore.local`, an Admin, so every button is available.

**A. Working product, restocked once**
1. **Sales Orders**: Branch MAIN, pick a product with stock, quantity 3, Create Order. Note the Available figure, for example 10 → 7.
2. **Returns & Rejections** → search the new order number → select it. The summary says the stock was deducted at sale.
3. **Mark Delivered** → Yes. The status becomes Delivered and **Return Items** is enabled.
4. **Return Items**: line, quantity **2**, reason "Changed mind", Save. Return `RET-…` appears with status **AwaitingReceipt**. Stock is still 7.
5. Select the return → **Receive…** → branch MAIN → Save. The status is **Received**. Sales Orders still shows Available 7 (the goods are in Pending Inspection).
6. **Inspect…**: resellable units 2 (defective 0), notes "Sealed", Save. The status is **Inspected** and the line shows AwaitingDecision.
7. Select the inspection line → **Decide…** → *Restock → Available* → Save. Expect "2 unit(s) now AVAILABLE for sale at MAIN". The return is **Completed**, and Sales Orders shows Available **9**.
8. **Decide…** again on the same line. You get "no further decision is possible", and the stock stays 9.

**B. Defective product, quarantine and disposition**
1. Sell and deliver another product, then return 2 units. **Receive…** at a branch, for example TEST.
2. **Inspect…**: resellable 0 → defective 2.
3. **Decide…**: only *Quarantine* is offered. Save. Expect "moved to QUARANTINE at TEST (not sellable)".
4. In **Sales Orders** at TEST, the product's Available does not include the 2 units.
5. **Decide…** on the quarantined line: *Return to supplier* (choose a supplier, reference `RMA-1`), *Repaired → Available*, or *Write off* (a reason is required).

**C. Rejected delivery**
1. Sell an order → **Out for Delivery** → **Reject Delivery**, reason "Customer refused".
   - The order becomes DeliveryRejected.
   - The return shows *Rejected delivery / AwaitingReceipt*, with no stock change.
2. When the goods come back: **Receive…** → **Inspect…** → **Decide…** as in A or B.

**D. Over-return and duplicates**
- Return more than the line's *Eligible* quantity. The API refuses with "Return quantity exceeds the eligible sold quantity. Eligible: X. Requested: Y.". The dialog also caps the quantity.
- Click **Receive…** or **Inspect…** twice on the same return. You get "already received" / "already inspected", and nothing changes.

**E. Orders 212 and 213:** follow the correction procedure above.

---

## Remaining limitations
- One order line per customer-return request in the WinForms dialog. The API accepts several lines.
- Receipt is all-or-nothing per return; there are no partial receipts.
- "Repaired" models an in-house or completed repair (Quarantine → Available). Items away at a repairer stay in Quarantine.
- Refund amounts and net-of-returns sales reports are not implemented. Paid sales exclude Cancelled and DeliveryRejected orders only.
- Staff are not yet tied to a branch (from Stage C). The dashboard is still Admin-only (from Stage A).
