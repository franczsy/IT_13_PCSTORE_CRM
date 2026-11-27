# PC Store CRM: Phase 8 Stage B (Inventory Integrity and Sales Validation)

---

## Root cause of the overselling bug

`POST /tenant/{id}/orders` (in `Program.cs`) **never read or wrote `Inventories`**:
- It loaded the customer and products, copied the unit prices, set `Status = "Paid"` and saved.
- There was no stock check, no deduction, no quantity validation (0 or negative was accepted) and no inactive-product check.
- There was no transaction around the write and no protection against duplicate submissions.

The WinForms Sales screen only previewed the price. It even said *"Stock is not automatically deducted."*

The only code that changed stock was the manual Set Stock endpoint (`PUT /inventory`), which overwrote the value and kept no history.

Your test reproduced this exactly:
- Product 254 `TEST111` had 5 units.
- Orders 212 (qty 100) and 213 (qty 1,000) were accepted as Paid.
- Stock stayed at 5.

---

## Deduction trigger

| Fact | Detail |
|---|---|
| Existing statuses | `Pending`, `Paid`, `Delivered` |
| What the API creates | Only `Paid` orders. There is no endpoint that changes an order's status. |
| Trigger | Creating a `Paid` order is the completed sale, so **stock is deducted at that moment, in the same transaction**. |
| Historical orders | Never touched. The migration does not deduct anything retroactively. |
| Future transitions | If a `Pending → Paid` transition is ever added, it must call `SalesService`. |

---

## How the sale is protected (`Printcconnect.api/Sales/SalesService.cs`)

### 1. Validation (400 Bad Request, structured JSON)
`{ error, message, details }` is returned for:
- an empty order
- a quantity of 0 or less
- the same product twice in one order
- an unknown customer or product
- an archived (inactive) product

### 2. Insufficient stock (409 Conflict)
```json
{"error":"InsufficientStock","message":"Insufficient Stock. Available: 5. Requested: 10.",
 "items":[{"productId":254,"productCode":"TEST111","productName":"1","requested":10,"available":5}]}
```

### 3. One transaction for each sale
1. Insert the order. This claims the `ClientRequestId` idempotency key.
2. For each line, in ProductId order, run an atomic conditional update:
   `UPDATE Inventories SET QuantityOnHand -= @q WHERE ProductId=@p AND QuantityOnHand >= @q`
   If zero rows are affected, the whole transaction rolls back, including the order.
3. Write one `Sale` movement per line.
4. Commit.

### 4. Concurrency
- The row lock on the inventory row serialises concurrent sales of the same product.
- The losing request sees the reduced stock and receives a 409.
- Deadlocks (SQL error 1205) are retried up to 3 times.

### 5. Duplicate submissions
- The desktop client sends a `clientRequestId` with every order.
- A repeated key returns the original order (`"duplicate": true`) and deducts nothing more. This holds even when the duplicates arrive concurrently.

### 6. Database-level last lines of defence
| Protection | What it guarantees |
|---|---|
| `CK_Inventories_QuantityOnHand_NonNegative` | Stock can never go below 0 |
| Unique index on `Inventories.ProductId` | Exactly one inventory row per product |
| Unique index `(SourceType, SourceId, MovementType, Bucket)` on the ledger | A given order line can only be deducted once |

### 7. Manual Set Stock
- Still works the same from the Inventory screen.
- Each change now writes an `Adjustment` or `StockCreated` movement with the before and after values. The row is locked while this happens, so a concurrent sale cannot slip between the read and the write.
- Whole units only.

---

## Stock movement history (`StockMovements`)

**Columns:** `ProductId`, `QuantityChange` (signed; a sale is negative), `QuantityBefore`/`QuantityAfter`, `MovementType`, `OrderId`, `SourceType`/`SourceId` (the order line), `OccurredAt` (UTC), `PerformedByUserId`/`PerformedByName`, `Reason`.

**Movement types:** `OpeningBalance`, `Sale`, `Adjustment`, `StockCreated`.

**Rules:**
- **Append-only:** a trigger blocks UPDATE and DELETE.
- **Reconciliation invariant:** for every product, `Inventories.QuantityOnHand = SUM(QuantityChange WHERE Bucket='Available')`.
- **Viewing:** `GET /tenant/{id}/stock-movements?productId=&orderId=` (Manager/Admin).

**Compatibility with branches (Stages C and D):**
- `BranchId` is NULL for now, meaning company-level stock (treated as MAIN). Stage C adds the Branches table and a nullable FK, and existing rows stay valid.
- `Bucket` is `Available` for now. Stage D adds `PendingInspection`, `Quarantine` and `AwaitingSupplier`.
- A move between buckets or branches is two rows sharing a `MovementGroupId`.
- No column will need to change meaning later.

---

## Migration `Phase8B_StockMovementsAndSaleIntegrity` (tenant)

Script files: `DB_SCRIPTS/Phase8B_Tenant_Up.sql` and `Phase8B_Tenant_Down.sql` (reviewed, idempotent).

| Step | Change |
|---|---|
| Pre-flight | Aborts if duplicate inventory rows or negative stock exist (nothing is auto-fixed) |
| 1 | `Inventories.ProductId` index becomes unique, and the non-negative CHECK is added |
| 2 | `Orders.ClientRequestId` is added as a nullable column, with a filtered unique index. **Existing orders stay NULL and no order row is changed.** |
| 3 | `StockMovements` is created, with its CHECK constraints, append-only trigger and indexes |
| 4 | One `OpeningBalance` movement is written per product with stock, and the migration verifies the ledger equals `Inventories`, else it rolls back. Inventories are only read. |

**Applying (API stopped):**
```powershell
sqlcmd -S "(localdb)\MSSQLLocalDB" -E -I -d PCStoreCRM_Tenant1 -b -i DB_SCRIPTS\Phase8B_Tenant_Up.sql
```

**Rollback:** run `Phase8B_Tenant_Down.sql` the same way. It drops the ledger (export it first), the column, the unique index and the CHECK. Orders and current stock are kept. For a full restore, use `C:\PCStoreCRM_Backups\Phase8B_PreChange_*`.

---

## Tests (isolated `*_StageBTest` copies only)

```powershell
powershell -ExecutionPolicy Bypass -File tests\StageB_InventoryTests.ps1 -BackupDir "<backup folder>" [-ApiBin <api build folder>]
powershell -ExecutionPolicy Bypass -File tests\StageA_SecurityTests.ps1 -BackupDir "<backup folder>" [-ApiBin <api build folder>]
```

| Suite | Result | What it covers |
|---|---|---|
| Stage B | 56/56 | Migration preservation, the 10 required scenarios, multi-line atomicity, audited adjustments, ledger reconciliation, append-only and non-negative enforcement |
| Stage A regression | 60/60 | Tenant security after the Stage B changes |

---

## Manual WinForms test

1. Stop the running API and WinForms, then **rebuild the solution** in Visual Studio.
2. Start `Printcconnect.api` (https), then `PrintConnect.WinForms`. Log in as `admin@pcstore.local`.
3. Inventory → **Set Stock** for a test product = **5**.
4. Sales Orders → choose a customer and that product. The preview shows **Available: 5**.
5. Quantity **10** → Create Order. **Expected:**
   - A dialog titled "Insufficient Stock" reading **"Insufficient Stock. Available: 5. Requested: 10."**
   - The form stays open, and no order is added to Recent Sales.
6. Quantity **3** → Create Order. **Expected:**
   - "Order created successfully. Remaining stock: 2."
   - The preview shows **Available: 2**, and the Inventory page shows 2.
7. Quantity **2** → success, then quantity **1** → "Insufficient Stock. Available: 0. Requested: 1."

---

## Remaining issues

- **Orders 212 and 213** (your manual test, qty 100 and 1,000 of TEST111) remain as historical records. They were never deducted, and they count toward "paid sales". Reverse them with the Stage D cancellation workflow; they were not edited.
- Stock is company-level until Stage C (branch inventory).
- The Inventory page loads fresh each time it is opened. It does not update live while it is left open.
- Set Stock is an absolute count: the last one entered wins. Every change is audited with accurate before and after values.
- From Stage A: Manager and Staff logins see dashboard-card errors (reports are Admin-only) until role-aware navigation arrives.
