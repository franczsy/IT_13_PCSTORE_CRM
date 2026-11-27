# PC Store CRM: Phase 8 Stage C (Branch Management and Stock Transfers)

---

## Design

### Branches
- Branches are **rows in the tenant DB** (`Branches`). No per-branch databases are created.
- The migration creates **MAIN with the fixed ID 1**. MAIN cannot be deactivated and its code cannot be changed.

### Per-branch stock (`BranchInventories`)
- One row per (branch, product, bucket). For now the only bucket is `Available`. Stage D adds inspection and quarantine buckets as new rows, with no schema change.
- `Inventories.QuantityOnHand` stays the **company-wide total**. It is updated in the same transaction as every branch change, so existing reports, the dashboard and the Inventory page keep working.

### Invariants, all verified by the tests
| Invariant | Meaning |
|---|---|
| `BranchInventories.Quantity = SUM(StockMovements.QuantityChange)` per (branch, product, bucket) | Ledger rows from Stage B with `BranchId NULL` count as MAIN |
| `Inventories.QuantityOnHand = SUM(BranchInventories.Quantity WHERE Bucket='Available')` | The company total always equals the sum of all branches |
| `Inventories.QuantityOnHand = SUM(ledger Available)` | The Stage B invariant still holds |

### Migration of existing stock and history
- Current stock went into MAIN: a copy of `Inventories.QuantityOnHand` per product.
- Movement history was **not rewritten** and **no second opening balance** was written. The Stage B opening balances remain the baseline for MAIN.

---

## Sales (`POST /tenant/{id}/orders`)

| Behaviour | Detail |
|---|---|
| Selling branch | New `branchId` field. If omitted, MAIN is used (compatible with Stage B). |
| What is deducted | **Only the selected branch's** Available stock, plus the company total, in one transaction: an atomic conditional update on the branch row (`Quantity >= q`), then the company row. |
| Message when the branch has too little stock | `Insufficient Stock. Available: X. Requested: Y.`, where X is the **branch's** quantity, even if other branches hold more |
| Branch checks | The branch must exist and be active, and is re-checked under lock inside the transaction |
| Stage B protections kept | Idempotency key, ProductId lock order, deadlock retry, non-negative CHECKs, one Sale movement per line (now carrying `BranchId`) |

---

## Transfers (`POST /tenant/{id}/stock-transfers`, Manager/Admin)

**One transaction does all of this:**
1. Insert the header, which claims `clientRequestId` (a duplicate returns the original transfer).
2. Re-check both branches as active under lock.
3. For each item: an atomic decrement at the source (`Quantity >= q`), then an increment at the destination.
4. Write two ledger rows that share a `MovementGroupId`: `TransferOut` (source, −q) and `TransferIn` (destination, +q).

**Lock order:** ProductId, then lower BranchId first. Opposite-direction transfers therefore don't deadlock; this was tested with 10 concurrent requests and 0 retries were needed.

**Recorded on each transfer:** `TRF-000001` number, source, destination, products and quantities, date, responsible user, and notes.

**Rules:**
- Source and destination must differ, and both must be active.
- Quantities must be at least 1, and each product may appear only once.
- Exceeding the source stock returns 409 with requested and available quantities, and **nothing moves**.
- Basic transfers complete immediately. A two-step (in-transit) flow can be added later through `Status`.

---

## Permissions (enforced by the API)

| Action | Admin | Manager | Staff |
|---|:-:|:-:|:-:|
| View branches and branch stock | ✅ | ✅ | ✅ |
| Create, edit, activate and deactivate branches | ✅ | ❌ | ❌ |
| Set Stock at a branch | ✅ | ✅ | ❌ |
| Create and view transfers | ✅ | ✅ | ❌ |
| Sell from a branch | ✅ | ✅ | ✅ |

**Deactivation rules:**
- A branch that still holds stock can't be deactivated (409). Transfer the stock out first.
- An inactive branch can't sell, receive transfers, or have its stock set.

The Super Admin and other companies get 403.

---

## New and changed endpoints

**Branches:**
- `GET /branches`
- `POST /branches`
- `PUT /branches/{id}`
- `POST /branches/{id}/deactivate`
- `POST /branches/{id}/activate`
- `GET /branches/{id}/inventory`

**Stock:**
- `PUT /inventory/{productId}?branchId=` (default MAIN; the reorder level is now optional)
- `POST /stock-transfers`
- `GET /stock-transfers?branchId=`
- `GET /stock-movements?branchId=`

**Order lists:** `/orders` and `/reports/sales` now include `branchId`.

---

## Migration `Phase8C_BranchesAndTransfers` (tenant, additive)

Script files: `DB_SCRIPTS/Phase8C_Tenant_Up.sql` and `Phase8C_Tenant_Down.sql` (reviewed, idempotent). Always run `sqlcmd` with **`-I`**.

| Step | Change |
|---|---|
| Pre-flight | Aborts unless the Stage B ledger reconciles with `Inventories` |
| 1 | Creates `Branches`, `BranchInventories`, `StockTransfers` and `StockTransferItems`, with CHECKs (quantities ≥ 0 or > 0, source ≠ destination) and unique indexes |
| 2 | Adds `Orders.BranchId` as a nullable FK. **Historical orders stay NULL and are not modified.** |
| 3 | Adds an FK on the existing `StockMovements.BranchId` (NULL rows stay valid) |
| 4 | Seeds MAIN (ID 1) and backfills `BranchInventories` from `Inventories` |
| 5 | Verifies the company totals, MAIN per product, and the ledger per branch; any mismatch rolls back |

**Rollback:** run `Phase8C_Tenant_Down.sql`. It drops the branches, branch balances and transfers (export them first) and keeps orders, company totals and the ledger. For a full restore, use `C:\PCStoreCRM_Backups\Phase8C_*`.

---

## WinForms

| Screen | Change |
|---|---|
| **Branches** (new sidebar entry) | Branch list with status, units and products in stock; add, edit, activate and deactivate (Admin); stock at the selected branch; **Set Stock at Branch** (Manager/Admin) |
| **Stock Transfers** (new sidebar entry) | From, To, product (shows stock at the source), quantity and notes; an Insufficient Stock dialog; transfer history (number, date, from, to, items, units, user, status) |
| **Sales Orders** | **Branch** picker. "Available at {branch}" shows that branch's stock, the order deducts from it, and Recent Sales has a Branch column ("—" for historical orders). |
| **Inventory → Set Stock** | Branch picker. It edits that branch's quantity; the grid shows company totals. |

---

## Tests (isolated copies)
```powershell
powershell -ExecutionPolicy Bypass -File tests\StageC_BranchTransferTests.ps1 -BackupDir "<backup folder>" [-ApiBin <api build>]
powershell -ExecutionPolicy Bypass -File tests\StageB_InventoryTests.ps1   -BackupDir "<backup folder>" [-ApiBin <api build>]
powershell -ExecutionPolicy Bypass -File tests\StageA_SecurityTests.ps1    -BackupDir "<backup folder>" [-ApiBin <api build>]
```

---

## Manual WinForms test

1. Rebuild, start the API (https) and WinForms, and log in as `admin@pcstore.local`.
2. **Branches** → **+ Add Branch**: code `DVO-02`, name "Davao Downtown". It appears as Active with 0 units.
3. Select **MAIN**. The lower grid lists MAIN's stock, which is your existing stock.
4. **Stock Transfers** → From **MAIN**, To **DVO-02**, pick a product with stock, quantity **3** → Transfer.
   - **Expected:** "Transfer TRF-00000N completed."
   - The history row shows MAIN → DVO-02 × 3, with your name.
5. Transfer a quantity larger than MAIN holds. **Expected:** "Insufficient Stock. Available: X. Requested: Y.", and nothing changes.
6. **Branches** → select DVO-02. It shows the 3 units.
7. **Sales Orders** → Branch **DVO-02**, the same product, quantity **5**. **Expected:** "Insufficient Stock. Available: 3. Requested: 5.", even though MAIN has more.
8. Quantity **2** → success with "Remaining stock: 1". Recent Sales shows Branch **DVO-02**.
9. **Inventory** → the company total for that product went down by 2, not 5: the transfer did not change the total.
10. **Branches** → **Deactivate** DVO-02. **Expected:** refused, because it still holds 1 unit. Transfer it back to MAIN, then deactivate. The status becomes Inactive.

---

## Stage C UI fix: branch-specific product list in Sales Orders

### What changed
| Area | Behaviour |
|---|---|
| Product list | Only products that are **active, have a stock record at the selected branch and have quantity > 0**. Loaded with one call, `GET /branches/{id}/inventory?availableOnly=true`, which also returns `unitPrice`. Without the flag the endpoint is unchanged. |
| Labels | Each product shows as `RTX 4060 — Available: 10     (GPU-RTX4060)`. The order is sent with the item's internal **ProductId**, never the label text. |
| Search | The box above the list filters **locally** by product name or code/SKU. There is no API call per keystroke. A single match is auto-selected. A selection that the filter hides is cleared. |
| Branch change | The list reloads immediately. A product that isn't available at the new branch is cleared, quantities and the estimated total update, and out-of-order responses from quick switching are ignored. |
| Empty branch | Shows **"No products currently available at this branch."**, and Create Order stays disabled. |
| Stale-selection guard | Create Order is enabled only when the list belongs to the currently selected branch, is not loading, and a product from that list is selected. The check is repeated at submit. |
| Server checks | Unchanged. The API still rejects overselling (`Insufficient Stock. Available: X. Requested: Y.`) and archived products, whatever the client sends. |

No database change and no migration were needed.

### Manual test
1. Sales Orders → Branch **MAIN**. The list shows only MAIN's in-stock products, each with "Available: N".
2. Type part of a product name, then part of a product code. The list narrows accordingly.
3. Switch to a branch with fewer products, for example **TEST**. The list changes, and a product that TEST doesn't stock is deselected.
4. Switch to a branch with no stock. You should see "No products currently available at this branch.", and Create Order is disabled.
5. Choose a product, set the quantity above "Available", then Create. The result is "Insufficient Stock. Available: X. Requested: Y.", and the form stays open.
6. Sell the last unit of a product. It disappears from that branch's list after the refresh.

### Extra tests
```powershell
# UI logic check: drives the real OrderForm without showing it; no API, no database
dotnet run --project tests\StageC_UiLogicCheck
# Any suite can place its test databases on another drive if C: is low on space:
powershell -ExecutionPolicy Bypass -File tests\StageC_BranchTransferTests.ps1 -BackupDir "<backup folder>" -DataDir "D:\PCStoreCRM_TestWork\TestDBs"
```

## Remaining limitations
- Basic transfers complete immediately; there is no in-transit state yet.
- Staff are not tied to a branch yet. Any Staff member can choose any active branch.
- Branch edits are last-writer-wins. Every edit records who changed the branch and when.
- From Stage A: Manager and Staff logins see dashboard-card errors until role-aware navigation arrives.
