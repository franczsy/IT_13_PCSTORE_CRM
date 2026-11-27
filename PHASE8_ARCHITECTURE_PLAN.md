# PC Store CRM: Phase 8 Architecture Plan

**Status:** PLAN ONLY. No code was written and no migrations were created or applied.
**Prepared:** Friday, 27 November 2026
**Deadline:** Tuesday, 1 December 2026 (2 working days plus a weekend)
**Baseline:** `PCStoreCRM_Phase7_Integrated_Navigation_Modern_UI`

**Scope:**
- Additional Requirement 1: Super Admin platform administration
- Additional Requirement 2: Returns and rejections workflow
- The four roles from the existing proposal: **Super Admin, Admin, Manager, Staff**

---

## 0. What the current system actually has (inspection findings)

I inspected the code and migrations before proposing any schema. I did not inspect the live databases, so the items marked *(verify)* need a read-only SQL check before migrating (see §7.1).

### 0.1 Master database (`PCStoreCRM_Master`, `MasterCrmDbContext`)

| Item | Current state | Phase 8 impact |
|---|---|---|
| Identity | `IdentityDbContext<IdentityUser>`. **`AspNetRoles`, `AspNetUserRoles`, and `AspNetRoleClaims` already exist** but nothing uses them. | We can use Identity roles with **no Identity schema change**. We only need `.AddRoles<IdentityRole>()` in `Program.cs`. |
| Identity endpoints | `AddIdentityApiEndpoints` + `MapIdentityApi`. Bearer tokens are used, and **`/register` is public**. | Anyone can self-register. This must be closed before a Super Admin exists. |
| `Companies` | `CompanyId`, `CompanyCode` (unique), `CompanyName`, `IsActive`, `CreatedAt` | Reuse `IsActive` as the activation/suspension switch. Add nullable suspension metadata only. |
| `CompanyDatabases` | `CompanyId` → `ServerName`, `DatabaseName`, `CredentialKey` (the secret lives in config), `IsActive` | Keep as is. This is the Master→Tenant router. |
| `Devices` | Per-company devices | Unchanged |
| User ↔ Company link | **None exists.** No table or claim connects an Identity user to a company. | This is the key gap. A new `CompanyUsers` table is required. |

### 0.2 Tenant database (`PCStoreCRM_Tenant1`, `TenantCrmDbContext`)

Tables: `Products`, `Inventories`, `Customers`, `Orders`, `OrderItems`, `Suppliers`, `Inquiries`, `Complaints`.

| Item | Current state | Phase 8 impact |
|---|---|---|
| Branches | **None.** No branch concept exists anywhere. | Add a `Branches` table **inside the tenant DB** (no per-branch databases). |
| `Inventories` | One row per product: `QuantityOnHand decimal(18,2)`, `ReorderLevel`. **The `ProductId` index is NOT unique.** | Duplicate rows per product are possible *(verify)*. This is a pre-flight blocker for the backfill. |
| Stock history | **None.** `PUT /inventory/{productId}` overwrites `QuantityOnHand` directly. | Add an append-only `StockMovements` ledger. The PUT endpoint must become an "adjustment" movement. |
| `Orders` | `Status nvarchar(max)` with values `Pending`/`Paid`/`Delivered`. The API always creates `Paid`. | Add the statuses `Dispatched`, `Cancelled`, and `DeliveryRejected` (no column change needed). |
| `OrderItems` | `Quantity int`, `UnitPrice decimal(18,2)`. There is a snapshot price, which is good. Cascade-deletes from `Orders`. | `UnitPrice` is the historical value we must never recalculate. |
| Stock deduction on sale | **Not implemented.** Orders never reduce stock. | This is critical for returns (see §5). |
| Existing tables / concurrency | No `rowversion`. Only Identity has concurrency stamps. | Add `rowversion` to the new tables. Use atomic conditional updates. |

### 0.3 API and authorization (`Printcconnect.api/Program.cs`)

- Every `/tenant/{companyId}/...` route only checks **"is logged in"**. **Any authenticated user can read any company's customers by changing `companyId`.** The Phase 5 and Phase 7 READMEs already flagged this.
- `POST /companies` and `POST /devices` are open to any logged-in user and bind EF entities directly (mass-assignment risk).
- `TenantCrmDbContextFactory` checks `CompanyDatabase.IsActive` but **not `Company.IsActive`**, so a suspended company would still work. It also throws a plain `Exception`, which becomes HTTP 500 instead of 403/404.
- The WinForms client hard-codes `ApiClient.CompanyId = 1`.

### 0.4 Environment risks found

- The design-time tenant factory targets **`PCStoreCRM_Tenant`**, but the seed script and READMEs use **`PCStoreCRM_Tenant1`**. Migrations must always pass an explicit `-Connection`, or they will hit the wrong database.
- The project folder is **not a git repository**. Rollback depends on folder copies.
- Demo data: 250 products, 250 inventory rows, 220 customers, 60 suppliers, 210 orders, and 210 order items, all `DEMO-` prefixed. The demo orders are dated 2020-01-01 and **never deducted stock**.

---

## 1. Target architecture (unchanged topology)

```
                 ┌─────────────────────────────────────────────┐
WinForms ──HTTPS─▶ Printcconnect.api (ASP.NET Core, Identity)  │
                 │  ├─ /platform/*   → policy: PlatformSuperAdmin
                 │  ├─ /tenant/{companyId}/* → policy: TenantMember(+role)
                 │  └─ /login, /refresh (public /register DISABLED)
                 └──────────┬───────────────────────┬──────────┘
                            │                       │
                 PCStoreCRM_Master          PCStoreCRM_Tenant1 (one DB per COMPANY)
                 Identity, Companies,       Products, Orders, Customers...
                 CompanyUsers, Subscriptions,  + Branches, BranchInventories,
                 PlatformSettings,             StockMovements, SalesReturns...
                 PlatformAuditLogs
```

- **Master/Tenant split is preserved.** There is one tenant DB per company and **no per-branch databases**. Branches are rows in the tenant DB.
- **No cross-database transactions.** Platform operations write to Master only, and stock/return operations write to the tenant only. Each audit trail lives in the same DB as the action it records, so a single local transaction covers both.

---

## 2. Roles and authorization model

### 2.1 Role responsibilities (assumed from the proposal; please confirm)

| Capability | Super Admin | Admin | Manager | Staff |
|---|:-:|:-:|:-:|:-:|
| Manage companies, activate/suspend | ✅ | — | — | — |
| Create/activate/deactivate **business admin** accounts | ✅ | — | — | — |
| Subscriptions, platform settings, platform audit log | ✅ | — | — | — |
| **Read tenant customers/orders/inventory** | ❌ | ✅ | ✅ | ✅ |
| Manage Managers/Staff of own company; branches | — | ✅ | — | — |
| Create orders, log return requests, receive goods, record inspection | — | ✅ | ✅ | ✅ |
| Cancel a paid order | — | ✅ | ✅ | — |
| **Approve restock**, send to supplier, **write-off** | — | ✅ | ✅ | ❌ |
| Manual stock adjustment | — | ✅ | ✅ | ❌ |

### 2.2 How it is enforced (in the API, not the client)

1. **Identity roles** (`AspNetRoles`, already present) hold one role per user: `SuperAdmin`, `Admin`, `Manager`, or `Staff`. Seed them insert-only and idempotently. Register them with `AddIdentityApiEndpoints<IdentityUser>().AddRoles<IdentityRole>()`.
2. **The new `CompanyUsers` table** (Master) scopes a tenant user to exactly one company. Super Admin accounts **have no `CompanyUsers` row**.
3. **Authorization policies:**
   - `PlatformSuperAdmin`: the user is in the `SuperAdmin` role. Applies to the `/platform/*` route group.
   - `TenantMember`: a custom `IAuthorizationHandler` that reads `{companyId}` from the route. It requires an **active** `CompanyUsers` row for (user, companyId), an active `Company`, an active `CompanyDatabase`, and a non-locked user. It applies to the **whole `/tenant` route group**, so no endpoint can forget it.
   - `TenantManager` = `TenantMember` + the `Admin` or `Manager` role. Used on approve, write-off, supplier, adjust, and cancel-paid endpoints.
4. **Super Admin is excluded from tenant data by construction.** Super Admin fails `TenantMember` because they have no membership row, so every `/tenant/*` request returns **403**. Platform endpoints return only Master data (company name, status, subscription, user counts). They never proxy tenant tables. Any future support "break-glass" access is **out of scope**. If ever added, it must be explicit, time-boxed, approved by the tenant Admin, and audited.
5. **Deactivation takes effect immediately.** Deactivating an admin sets Identity lockout (`LockoutEnabled = true`, `LockoutEnd = DateTimeOffset.MaxValue`) and calls `UpdateSecurityStampAsync`, which kills refresh tokens. It also sets `CompanyUsers.IsActive = 0`. The `TenantMember` handler checks this on **every request**, so an unexpired bearer token is also rejected.
6. **Company suspension:** set `Company.IsActive = 0`. Both the `TenantMember` handler and the hardened `TenantCrmDbContextFactory` refuse it with 403 "Company suspended".
7. **Close public `/register`.** Map the Identity endpoints so `/register` returns 404 (via an endpoint filter or by mapping only login/refresh/manage). Accounts are created only by the Super Admin (for business Admins) or a tenant Admin (for Managers/Staff).
8. **Super Admin bootstrap:** a one-time startup seeder reads `Bootstrap:SuperAdminEmail` and `Bootstrap:SuperAdminPassword` from **user-secrets**, never `appsettings.json`. It creates the account only if no `SuperAdmin` exists, then logs a `PlatformAuditLogs` entry.
9. **Request DTOs** replace bound EF entities on `/companies` and `/devices` to close the mass-assignment risk.

### 2.3 Existing account(s)

The account registered in Phase 4 currently uses the system as Company 1. After enforcement it would get 403 everywhere. The migration plan (§7.3 step M-4) **inserts** a `CompanyUsers` row that makes it **Admin of Company 1**, after you confirm the email. The Super Admin is a **separate, new account**. No existing `AspNetUsers` row is edited, apart from adding the role link.

---

## 3. Proposed schema: Master DB (Requirement 1)

All changes are **additive**. No existing Master column is altered or dropped.

### 3.1 `Companies` (existing): add nullable columns only
| Column | Type | Notes |
|---|---|---|
| `SuspendedAt` | datetime2 NULL | Set when suspended |
| `SuspensionReason` | nvarchar(500) NULL | Required by the API when suspending |
| `UpdatedAt` | datetime2 NULL | |

`IsActive` remains the single source of truth for activation, so existing rows keep their meaning without any backfill.

### 3.2 `CompanyUsers` (new)
| Column | Type | Notes |
|---|---|---|
| `CompanyUserId` | int PK identity | |
| `UserId` | nvarchar(450) NOT NULL | FK → `AspNetUsers.Id`. **UNIQUE**: one company per user. |
| `CompanyId` | int NOT NULL | FK → `Companies` (Restrict) |
| `DisplayName` | nvarchar(150) NOT NULL | Used for the "inspected by" snapshots |
| `IsActive` | bit NOT NULL DEFAULT 1 | |
| `CreatedAt`, `CreatedByUserId`, `DeactivatedAt`, `DeactivatedByUserId` | | |
| `RowVersion` | rowversion | |

### 3.3 `SubscriptionPlans` (new)
`PlanId` PK, `PlanCode` (unique), `PlanName`, `MaxBranches` int, `MaxUsers` int, `MonthlyPrice` decimal(18,2), `IsActive`, `CreatedAt`.

### 3.4 `CompanySubscriptions` (new)
`CompanySubscriptionId` PK, `CompanyId` FK, `PlanId` FK, `Status` (`Trial` | `Active` | `PastDue` | `Cancelled` | `Expired`), `StartDate`, `EndDate` NULL, `CreatedAt`, `CreatedByUserId`, `RowVersion`.
- A filtered unique index on `CompanyId WHERE Status IN ('Trial','Active','PastDue')` allows **one current subscription per company**.
- There is no payment gateway (out of scope). Enforcing plan limits (`MaxBranches`, `MaxUsers`) is post-MVP.

### 3.5 `PlatformSettings` (new)
`SettingKey` nvarchar(100) PK, `SettingValue` nvarchar(max), `ValueType` (`string` | `int` | `bool` | `json`), `Description`, `UpdatedAt`, `UpdatedByUserId`.
**Secrets are never stored here.** Connection credentials stay in configuration via `CredentialKey`.

### 3.6 `PlatformAuditLogs` (new, append-only)
| Column | Type |
|---|---|
| `PlatformAuditLogId` | bigint PK identity |
| `OccurredAt` | datetime2 NOT NULL DEFAULT SYSUTCDATETIME() |
| `ActorUserId`, `ActorEmail` | nvarchar(450) / nvarchar(256) |
| `Action` | nvarchar(100), e.g. `Company.Suspended`, `AdminUser.Deactivated`, `Subscription.Changed`, `Setting.Updated`, `Auth.SuperAdminLoginFailed` |
| `TargetType`, `TargetId` | nvarchar(100) / nvarchar(100) |
| `CompanyId` | int NULL |
| `Succeeded` | bit |
| `DetailsJson` | nvarchar(max), the before/after of **Master fields only** and never tenant data |
| `IpAddress` | nvarchar(64) NULL |

- A trigger `INSTEAD OF UPDATE, DELETE` raises an error, so the log is append-only even through the application's own connection.
- The audit entry is written **in the same Master transaction** as the change it records.

### 3.7 Platform API surface (`/platform`, SuperAdmin only)
`GET/POST /platform/companies` · `PUT /platform/companies/{id}` · `POST /platform/companies/{id}/suspend` · `POST /platform/companies/{id}/activate` · `GET/POST /platform/companies/{id}/admins` · `POST /platform/admins/{userId}/deactivate` · `POST /platform/admins/{userId}/activate` · `GET/POST /platform/plans` · `PUT /platform/companies/{id}/subscription` · `GET/PUT /platform/settings` · `GET /platform/audit-logs?from&to&action&companyId`

Creating a company registers the `Companies` and `CompanyDatabases` rows. **Provisioning a brand-new tenant database stays a manual, scripted ops step** for this phase.

---

## 4. Proposed schema: Tenant DB (Requirement 2)

### 4.1 Reconciliation with the suggested entities

| Suggested | Decision | Reason |
|---|---|---|
| `SalesReturns` | **New** | Nothing similar exists. `Complaints` stays separate (a complaint may *reference* a return later). |
| `SalesReturnItems` | **New** | |
| `ReturnInspections` | **New** | |
| `StockMovements` | **New** | No ledger exists today |
| `StockTransfers`, `StockTransferItems` | **New, but deferred** (post-MVP migration T3) | Only meaningful once there is more than one branch |
| `BranchInventories` | **New**. It **does not replace** `Inventories`. | See §4.3. This avoids two conflicting "stock" truths. |
| `PlatformAuditLogs` | Goes in the **Master** DB, not the tenant DB | It is a platform concern. Tenant stock auditing is `StockMovements`. |
| *(added)* `Branches` | **New** | Required to record the receiving branch. Absent today. |
| *(added)* `OrderItemReturnBalances` | **New** | A DB-enforced cap on returned quantity that does not touch `OrderItems` (§4.6) |

### 4.2 `Branches`
`BranchId` PK, `BranchCode` nvarchar(20) UNIQUE, `BranchName`, `Address`, `IsActive`, `CreatedAt`.
The migration seeds **one** row: `MAIN` / "Main Branch".

### 4.3 `BranchInventories`: stock by state ("buckets")
| Column | Type | Notes |
|---|---|---|
| `BranchInventoryId` | int PK | |
| `BranchId`, `ProductId` | int FK | **UNIQUE (BranchId, ProductId)** |
| `QtyAvailable` | decimal(18,2) | Sellable |
| `QtyPendingInspection` | decimal(18,2) | Received returns that have not been inspected or approved yet |
| `QtyQuarantine` | decimal(18,2) | Defective, not sellable |
| `QtyAwaitingSupplier` | decimal(18,2) | Sent to the supplier for replacement |
| `UpdatedAt` | datetime2 | |
| `RowVersion` | rowversion | |

- **CHECK constraints:** every `Qty*` value is `>= 0`.
- **Relationship with the existing `Inventories` table:** `Inventories.QuantityOnHand` is kept and **redefined as the company-wide *available-for-sale* total**, equal to `SUM(BranchInventories.QtyAvailable)`. The stock service updates it **in the same transaction** as every movement that changes `QtyAvailable`.
  - Every existing report, the dashboard, and the LOW/OUT OF STOCK logic keeps working unchanged.
  - Returned or quarantined goods **never appear as sellable in reports**, because they are not in `QtyAvailable`.
  - Quantities stay `decimal(18,2)` to match `Inventories` exactly during backfill. The API enforces whole units.

### 4.4 `StockMovements`: append-only ledger
| Column | Type | Notes |
|---|---|---|
| `StockMovementId` | bigint PK | |
| `OccurredAt` | datetime2 | |
| `BranchId`, `ProductId` | int FK | |
| `MovementType` | nvarchar(40) | See the list below |
| `FromBucket`, `ToBucket` | nvarchar(30) NULL | `Available`, `PendingInspection`, `Quarantine`, `AwaitingSupplier`, or NULL meaning outside the company (customer, supplier, scrap) |
| `Quantity` | decimal(18,2) | CHECK `> 0` |
| `SourceType`, `SourceId` | nvarchar(40) / int NULL | e.g. `OrderItem`, `SalesReturnItem`, `ReturnInspection`, `Adjustment`, `Migration` |
| `UnitValueSnapshot` | decimal(18,2) NULL | Copied from `OrderItems.UnitPrice` for returns. Products have no cost price today. |
| `PerformedByUserId`, `PerformedByName` | | Snapshot. There is no cross-DB FK. |
| `ApprovedByUserId`, `ApprovedByName` | NULL | |
| `Reason` | nvarchar(500) NULL | Required for adjustments and write-offs |

- **Movement types:** `OpeningBalance`, `Sale`, `CancelRelease`, `ReturnReceived`, `ReturnRestocked`, `ReturnQuarantined`, `SupplierReturnSent`, `SupplierReplacementReceived`, `SupplierCredited`, `WriteOff`, `Adjustment`, `TransferOut`, `TransferIn`.
- **Anti-double-posting:** a filtered UNIQUE index on `(SourceType, SourceId, MovementType) WHERE SourceId IS NOT NULL`. A second "restock" for the same inspection line is physically impossible.
- **Append-only:** an `INSTEAD OF UPDATE, DELETE` trigger. Corrections are new, opposite movements.

### 4.5 `SalesReturns`
| Column | Notes |
|---|---|
| `SalesReturnId` PK, `ReturnNumber` UNIQUE | e.g. `RET-2026-000123` |
| `OrderId` FK → Orders (Restrict) | |
| `ReturnType` | `CustomerReturn` \| `DeliveryRejection` |
| `Status` | `Requested` → `InTransit` (rejections only) → `Received` → `Inspected` → `Completed`, or `Cancelled` |
| `Reason` | |
| `ReceivingBranchId` FK NULL | Set at physical receipt |
| `RequestedAt/ByUserId/ByName` · `ReceivedAt/ByUserId/ByName` | |
| `RefundAmount` decimal(18,2) NULL | Recorded only; no payment integration |
| `ClientRequestId` uniqueidentifier **UNIQUE** | Idempotency key from the client, so a double-click or retry cannot create two returns |
| `RowVersion` | |

### 4.6 `SalesReturnItems` and `OrderItemReturnBalances`
**`SalesReturnItems`:** `SalesReturnItemId` PK, `SalesReturnId` FK, `OrderItemId` FK → OrderItems (Restrict), `ProductId`, `Quantity int` (CHECK `> 0`), `UnitPriceSnapshot` (copied from `OrderItems.UnitPrice`), `CustomerReportedCondition`, `QuantityReceived int DEFAULT 0` (CHECK `<= Quantity`), `Status`. UNIQUE `(SalesReturnId, OrderItemId)`.

**`OrderItemReturnBalances`:** `OrderItemId` **PK** + FK, `SoldQuantity int` (snapshot of `OrderItems.Quantity`), `ReturnedQuantity int`, **CHECK (`ReturnedQuantity <= SoldQuantity` AND `ReturnedQuantity >= 0`)**, and `RowVersion`.

- The row is created on the first return of that line, and increased with one atomic statement:
  `UPDATE ... SET ReturnedQuantity = ReturnedQuantity + @q WHERE OrderItemId = @id AND ReturnedQuantity + @q <= SoldQuantity`. If zero rows are affected, the return is rejected.
- This enforces **"return ≤ sold"** in the database even under concurrent requests, **without modifying any `OrderItems` row**, including the demo records.
- Cancelling a return request before receipt decrements the balance in the same transaction.

### 4.7 `ReturnInspections`
`ReturnInspectionId` PK, `SalesReturnItemId` FK, `Quantity int > 0`, `Condition` (`Resellable` | `Defective`), `Findings` nvarchar(1000), `InspectedAt`, `InspectedByUserId`, `InspectedByName`, `BranchId`, `Disposition` (`PendingApproval` | `Restocked` | `Quarantined` | `SentToSupplier` | `ReplacementReceived` | `SupplierCredited` | `WrittenOff`), `DecidedAt`, `DecidedByUserId`, `DecidedByName`, `SupplierId` NULL, `SupplierReference` NULL, and `RowVersion`.
- An application rule, checked in the same transaction, requires `SUM(Quantity)` per return item to be `<= QuantityReceived`.
- To split one returned line (2 resellable + 1 defective), the inspector records **separate inspection rows**. Each row is then decided as a whole.

### 4.8 `Orders` (existing): one additive column
`BranchId int NULL` FK → Branches, the selling branch for **new** orders. **Existing rows stay NULL**, and code treats NULL as a "legacy order, MAIN branch, stock never deducted". No backfill UPDATE is needed.

### 4.9 `StockTransfers` / `StockTransferItems` (designed now, built later)
- **`StockTransfers`:** `StockTransferId`, `TransferNumber` UNIQUE, `FromBranchId`, `ToBranchId` (CHECK they differ), `Status` (`Draft` → `Dispatched` → `Received` | `Cancelled`), `Purpose` (`Rebalance` | `ReturnToHub`), dispatched/received by/at, and `RowVersion`.
- **`StockTransferItems`:** `ProductId`, `Quantity`, `FromBucket`, `ToBucket`, `QuantityReceived`.
- Dispatch posts `TransferOut`. Receipt posts `TransferIn`. Goods in transit are tracked on the transfer, not in any branch bucket.

---

## 5. Return and rejection workflows

All stock changes go through **one `StockService`**. Each command does three things in **one tenant transaction**:
1. Validate the state transition with a conditional `UPDATE … WHERE Status = @expected`.
2. Change the buckets with conditional `UPDATE BranchInventories … WHERE Qty<Bucket> >= @q`.
3. Insert the `StockMovements` row(s), and update `Inventories.QuantityOnHand` if `QtyAvailable` changed.

If any step affects 0 rows, the whole transaction rolls back and the API returns **409 Conflict**.

### 5.0 Prerequisite: stock deduction on new sales
Today, orders don't deduct stock. If returns restocked goods that were never deducted, stock would inflate.
- **From Phase 8 onward, `POST /orders` posts a `Sale` movement** (`Available` → out) at the selling branch, and rejects the order if stock is insufficient.
- **Legacy orders are never retro-deducted.** This behaviour sits behind the feature flag `Features:DeductStockOnSale`, so it can be turned off without a schema rollback.

### 5.1 Case 1: Order cancelled before fulfillment
- **Allowed when:** `Status` is `Pending` or `Paid` (not yet `Dispatched` or `Delivered`). Cancelling a `Paid` order requires a Manager.
- **Steps:**
  1. `UPDATE Orders SET Status='Cancelled' WHERE OrderId=@id AND Status IN ('Pending','Paid')`.
  2. If the order has `Sale` movements, post `CancelRelease` back to `Available`.
  3. If it is a legacy order, no stock movement is posted.
- **Why it skips inspection:** the goods never left the store's custody. This is a release, not a return. The rule "returns must not auto-become available" is therefore respected.
- `paidSales` in the reports already excludes the `Cancelled` status.

### 5.2 Case 2: Customer returns a resellable product
1. **Request (Staff):** creates `SalesReturn` (`CustomerReturn`, `Requested`) and its items, and reserves the quantity in `OrderItemReturnBalances`. The order must be `Delivered`. No stock moves.
2. **Receive (Staff):** records `ReceivingBranchId` and the receiver, sets `QuantityReceived`, and posts `ReturnReceived` (out → `PendingInspection`). **The goods are not sellable.**
3. **Inspect (Staff):** creates `ReturnInspection` (`Resellable`, `PendingApproval`) with the inspecting employee. The goods stay in `PendingInspection`.
4. **Approve (Manager or Admin):** a conditional `UPDATE ReturnInspections SET Disposition='Restocked' WHERE Id=@id AND Disposition='PendingApproval'`, then posts `ReturnRestocked` (`PendingInspection` → `Available`) and increases `Inventories.QuantityOnHand`.
5. When every line is decided, the return becomes `Completed`.

### 5.3 Case 3: Customer returns a defective product
- Steps 1–2 are the same as Case 2.
- **Inspect:** `Condition='Defective'` immediately posts `ReturnQuarantined` (`PendingInspection` → `Quarantine`), with Disposition = `Quarantined`. Quarantine is the safe direction, so no approval is needed.
- The goods leave quarantine only through Case 5 or Case 6.

### 5.4 Case 4: Customer rejects a delivery
- **Allowed when:** `Status = 'Dispatched'`. This is a new status, set by a "mark dispatched" endpoint.
- **Steps:**
  1. Create a `SalesReturn` (`DeliveryRejection`) for the full quantities by default, and set `Orders.Status = 'DeliveryRejected'`.
  2. The return's `Status` is `InTransit`. **No stock moves** while the courier holds the goods, and the open-rejections list tracks them.
  3. When the goods physically arrive, the same **Receive** step as Case 2 runs: the receiving branch and employee are recorded, and the goods go to `PendingInspection`.
  4. Inspection follows Case 2 or Case 3.
- **Report change:** "in transit for more than N days" is surfaced in a report.

### 5.5 Case 5: Returned product sent for supplier replacement
1. **Send (Manager):** from a `Quarantined` inspection, records the `SupplierId` and the RMA reference, and posts `SupplierReturnSent` (`Quarantine` → `AwaitingSupplier`).
2. **The outcome is one of two (Manager):**
   - **Replacement received:** posts `SupplierReplacementReceived` (`AwaitingSupplier` → `Available`). The replacement is a new, sealed unit from the supplier.
   - **Supplier credit/refund:** posts `SupplierCredited` (`AwaitingSupplier` → out).

### 5.6 Case 6: Written off or scrapped
- **Write off (Manager or Admin):** from `Quarantined`, a reason is mandatory. Posts `WriteOff` (`Quarantine` → out) with `UnitValueSnapshot`, so a write-off value report is possible.

### 5.7 Guarantees mapped to the inventory rules
| Rule | Mechanism |
|---|---|
| Returns never auto-available | Receipt only goes to `PendingInspection`. `Available` only increases through `ReturnRestocked`, which requires the `TenantManager` policy. |
| Receive/inspect state first | State machine guarded by conditional UPDATEs |
| Defective → quarantine | Inspection with `Defective` can only post `ReturnQuarantined` |
| Rejections tracked until received | `InTransit` status, no stock until the Receive step |
| No duplicate returns | `ClientRequestId` UNIQUE + `OrderItemReturnBalances` CHECK |
| No double restock | Conditional disposition UPDATE + UNIQUE `(SourceType, SourceId, MovementType)` |
| Return ≤ sold | DB CHECK on `OrderItemReturnBalances` |
| Branch + inspector recorded | `ReceivingBranchId`, `ReceivedBy*`, `InspectedBy*`, plus `PerformedBy*` on every movement |
| History preserved | Append-only triggers. Corrections are new movements. |
| Transactions + concurrency | One transaction per command, conditional updates, CHECK constraints, and `rowversion` for UI edits (stale → 409) |

### 5.8 Manual stock adjustments (existing `PUT /inventory/{productId}`)
The PUT stays for compatibility with the current WinForms screen. It now computes the delta against MAIN's `QtyAvailable` and posts an `Adjustment` movement with a required reason. It is restricted to Manager/Admin, and it no longer overwrites stock without leaving history. `POST /inventory` likewise creates the `BranchInventories` row plus an `OpeningBalance` movement.

---

## 6. Preserving historical orders and existing inventory values

| Data | Guarantee |
|---|---|
| `Orders`, `OrderItems` (including 210 demo orders) | The migrations **issue no UPDATE or DELETE** on them. The only schema change is the nullable `Orders.BranchId`, added with **no backfill**. `TotalAmount` and `UnitPrice` are never recalculated. Return values copy `UnitPrice` into `UnitPriceSnapshot`, so historical prices travel with the return. |
| `Inventories.QuantityOnHand` (250 demo rows) | **Values unchanged.** The migration *reads* them to create one `BranchInventories` row per product at MAIN (`QtyAvailable = QuantityOnHand`, other buckets 0) plus one `OpeningBalance` movement (`SourceType='Migration'`). A verification block **THROWs and rolls back** if any product's `SUM(QtyAvailable)` ≠ `QuantityOnHand`, or if the counts differ. This is the same pattern the Phase 7 `SeparateComplaints` migration used. |
| `Products`, `Customers`, `Suppliers`, `Inquiries`, `Complaints` | Not touched |
| Legacy orders vs. stock | Legacy orders have no `Sale` movement and are recognised by `BranchId IS NULL`. Cancelling one changes status only. Returning one is allowed up to the sold quantity, and the physically returned unit enters inspection like any other. Restocking it is correct, because a real unit came back through the door. The opening balance is the audit baseline. |
| Reports | `paidSales` keeps its current definition for historical comparability. A **separate** "net of returns" figure is added later. Existing numbers will not shift on the day Phase 8 goes live. |
| Demo data during testing | Test the return workflows on **new `TEST-` orders created after migration**, not on `DEMO-` orders. Testing a return against a demo order would write only to new tables and never to the demo rows, but using separate test data keeps the demo baseline clean. |

**Proof of preservation.** Before and after each migration, run a checksum script that captures `COUNT(*)` and `CHECKSUM_AGG(BINARY_CHECKSUM(*))` for `Products`, `Inventories` (excluding new columns), `Orders` (original columns), `OrderItems`, and `Customers`, then diff the results.

---

## 7. Migration strategy

### 7.1 Pre-flight (read-only, before generating anything)
1. `SELECT name FROM sys.databases`: confirm `PCStoreCRM_Master` and `PCStoreCRM_Tenant1` are the live DBs, not `PCStoreCRM_Tenant`.
2. `SELECT * FROM __EFMigrationsHistory` in both DBs: confirm all 6 tenant and 2 master migrations are applied.
3. `SELECT ProductId, COUNT(*) FROM Inventories GROUP BY ProductId HAVING COUNT(*) > 1`. **If any rows come back, stop**, review them with you, and fix them manually. The migration also re-checks and THROWs.
4. `SELECT COUNT(*) FROM Inventories WHERE QuantityOnHand < 0 OR QuantityOnHand <> FLOOR(QuantityOnHand)`. If any are found, stop and review.
5. `SELECT Id, Email FROM AspNetUsers` and `SELECT * FROM Companies, CompanyDatabases`: identify the account to become Admin of Company 1.
6. Run the baseline checksum script (§6) and save the output.

### 7.2 Migrations (each reviewed as an idempotent SQL script before applying)
| # | DB | Migration | Contents |
|---|---|---|---|
| M1 | Master | `Phase8_PlatformAdministration` | Company suspension columns; `CompanyUsers`, `SubscriptionPlans`, `CompanySubscriptions`, `PlatformSettings`, `PlatformAuditLogs` + append-only trigger; insert-only seed of the 4 roles |
| T1 | Tenant | `Phase8_BranchesAndStockLedger` | Pre-flight THROWs; `Branches` + MAIN seed; `BranchInventories`; `StockMovements` + trigger + unique index; `Orders.BranchId`; backfill + verification THROW |
| T2 | Tenant | `Phase8_SalesReturns` | `SalesReturns`, `SalesReturnItems`, `ReturnInspections`, `OrderItemReturnBalances` |
| T3 | Tenant | `Phase8_StockTransfers` (**post-deadline**) | `StockTransfers`, `StockTransferItems` |

### 7.3 Application order (when you approve implementation)
1. Back up both DBs (§8, L0).
2. Generate the scripts with `Script-Migration -Idempotent` and review them together **before** running anything.
3. Apply M1 with an explicit `-Connection` to `PCStoreCRM_Master`.
4. **M-4:** run a reviewed script that inserts the `CompanyUsers` row and the role link, making your existing account Admin of Company 1. Then start the API once with user-secrets set, so it bootstraps the Super Admin.
5. Apply T1, then T2, with explicit `-Connection` to `PCStoreCRM_Tenant1`.
6. Re-run the checksum script and diff it against the baseline. Any difference in the original columns means **roll back**.
7. Deploy the Phase 8 API in a **new folder**, as in previous phases. Phase 7 stays untouched.

---

## 8. Rollback procedure

| Level | Trigger | Action | Data loss |
|---|---|---|---|
| **L0: Preparation** | Always, before M1 | `BACKUP DATABASE … TO DISK=… WITH COPY_ONLY, CHECKSUM` for both DBs, then `RESTORE VERIFYONLY`. Keep the Phase 7 folder untouched. **Recommend `git init` + a commit of the Phase 7 baseline.** | — |
| **L1: Feature flags** | The returns or sale-deduction behaviour is wrong | `Features:Returns:Enabled=false` and/or `Features:DeductStockOnSale=false`. Schema and data stay. | None |
| **L2: Redeploy Phase 7 binaries** | The Phase 8 API is broken | Run the Phase 7 folder. The schema is additive, so Phase 7 code still works: nullable `BranchId`, new tables ignored. **Caveat:** Phase 7's PUT /inventory would bypass the ledger, so run a reconciliation (§6 checksum + `SUM(QtyAvailable)` vs `QuantityOnHand`) before returning to Phase 8. **Also caveat:** Phase 7 has no tenant isolation; acceptable for local use only. | None |
| **L3: Migration Down** | Schema defect | First **export `StockMovements`, `SalesReturns*`, `ReturnInspections`, and `PlatformAuditLogs` to CSV**. Then run `Update-Database <previous migration>` in reverse order T2 → T1 → M1. Each `Down()` drops only the new objects and columns. `Inventories.QuantityOnHand` keeps its *current* values, which already reflect any Phase 8 movements; that is correct physical stock, but the movement history is lost apart from the export. | Ledger history (exported) |
| **L4: Restore backup** | Data corruption or a failed preservation checksum | `RESTORE DATABASE … WITH REPLACE` from L0. | Everything since the backup |

Rule: a **failed preservation checksum after migration goes straight to L4**.

---

## 9. Risk assessment

| # | Risk | Likelihood | Impact | Mitigation |
|---|---|:-:|:-:|---|
| R1 | **Deadline:** 4 calendar days including a weekend; no automated test project exists | High | High | Strict MVP (§10); `.http` test scripts; deferrals stated up front |
| R2 | Enforcing tenant authorization locks out the existing user and WinForms | High | High | Step M-4 assigns Admin of Company 1 *before* enforcement; test login first |
| R3 | Migration hits the wrong DB (`PCStoreCRM_Tenant` vs `PCStoreCRM_Tenant1`) | Medium | High | Always pass explicit `-Connection`; pre-flight step 1 |
| R4 | Duplicate `Inventories` rows per product break the backfill | Low–Med | High | Pre-flight query + THROW in the migration; manual review, never auto-merge |
| R5 | Stock deduction on sale blocks demo orders when stock is 0 | Medium | Medium | Feature flag; demo-script products with stock; clear 409 message |
| R6 | Double restock or over-return under concurrent clicks | Medium | High | DB CHECKs, unique indexes, conditional UPDATEs, idempotency keys; explicit parallel-request tests |
| R7 | Super Admin sees tenant data through a forgotten endpoint | Low | High | Group-level `TenantMember` policy on `/tenant`; a test asserting 403 for Super Admin on every tenant GET |
| R8 | Deactivated user keeps access with an unexpired token | Medium | Medium | Per-request membership/lockout check + security stamp rotation |
| R9 | Public `/register` lets anyone create accounts | High (today) | High | Disable it in M1's code release |
| R10 | Ledger and `Inventories.QuantityOnHand` drift | Medium | Medium | Single `StockService`; same-transaction updates; reconciliation query in Reports |
| R11 | Tenant isolation is application-level only (one SQL login reaches all tenant DBs) | Existing | Medium | Accepted for this phase; per-tenant SQL logins via `CredentialKey` later |
| R12 | No git history makes it hard to see what changed | High | Medium | `git init` before Phase 8 work |
| R13 | `Orders → OrderItems` cascade delete could destroy history | Low (no delete endpoint) | High | Do not add an order delete endpoint. Returns reference `OrderItems` with Restrict, which also blocks the cascade once a return exists. |
| R14 | The four role responsibilities differ from the original proposal | Medium | Medium | Confirm §2.1 before coding |

---

## 10. Minimum viable implementation (testable before Tue 1 Dec 2026)

### In MVP
**Security and Super Admin**
- `AddRoles`, 4 seeded roles, `CompanyUsers`, `TenantMember` / `TenantManager` / `PlatformSuperAdmin` policies on route groups
- `/register` disabled; Super Admin bootstrap from user-secrets
- Platform: list/create companies, **suspend/activate a company**, **create/list/activate/deactivate business Admin accounts**, `PlatformAuditLogs` written for each of those, and read-only `GET /platform/audit-logs`
- Hardened tenant factory: checks `Company.IsActive`, returns 403 instead of 500

**Returns**
- T1 and T2 migrations; MAIN branch only
- `StockService`; sale deduction (flagged)
- **Case 1** cancel; **Cases 2, 3, and 4** request → (in transit) → receive → inspect → approve restock or quarantine; **Case 6** write-off; **Case 5** *send to supplier* (`Quarantine` → `AwaitingSupplier`)
- `PUT /inventory` converted to an Adjustment movement

**Client and tests**
- WinForms: a minimal **Returns** screen (list + action buttons), if time allows on Monday. Otherwise all flows are demonstrated with `Printcconnect.api.http`.
- A test checklist (below) and SQL verification queries

### Stretch (only if MVP is done by Monday midday)
- Subscription plans and assigning a plan to a company (CRUD, no enforcement)
- Platform settings get/put
- Supplier replacement received / supplier credited (Case 5 completion)

### Deferred (after 1 Dec)
- Stock transfers (T3) and multi-branch UI; branch management screens
- Super Admin WinForms UI
- Net-of-returns sales report and refund processing
- Plan-limit enforcement
- Per-tenant SQL logins
- An automated integration test project

### Suggested schedule
| Day | Work |
|---|---|
| Fri 27 (today) | Plan approval; pre-flight queries; backups; `git init` |
| Sat 28 | M1 + authorization policies + platform endpoints + audit logs; lock-out test of the existing user |
| Sun 29 | T1 + T2 + `StockService` + returns endpoints |
| Mon 30 | Test matrix; concurrency tests; preservation checksum; WinForms Returns screen if time allows |
| Tue 1 | Buffer, fixes, demo |

### MVP acceptance tests
**Authorization**
1. Super Admin → `GET /tenant/1/customers` → **403**
2. Staff → approve restock → **403**
3. Admin of Company 1 → `/tenant/2/...` → **403**
4. Suspend Company 1 → its Admin gets 403; activate → access restored; both actions appear in the audit log
5. Deactivate an Admin → login fails, and the existing token is rejected on its next request
6. `POST /register` → 404

**Returns**

7. Return quantity greater than sold → 409. Two parallel returns that together exceed the sold quantity → exactly one succeeds.
8. The same `ClientRequestId` submitted twice → one return
9. Two parallel "approve restock" calls on one inspection → exactly one `ReturnRestocked` movement, and `Available` rises once
10. A received return does **not** change `Inventories.QuantityOnHand` until approval
11. A defective item never reaches `Available`; it can be written off with a reason
12. A delivery rejection shows `InTransit`, with no stock change until Receive records the branch and employee
13. Cancelling a `Pending` new order releases stock; cancelling a `Delivered` order → 409
14. An UPDATE or DELETE on `StockMovements` / `PlatformAuditLogs` → error
15. **The preservation checksum for all demo tables is identical before and after migration**

---

## 12. APPROVED DECISIONS AND REVISED IMPLEMENTATION ORDER (27 Nov 2026)

These **supersede** §2.1, §10 and §11 where they differ.

### 12.1 Roles (from the original proposal), enforced in the API
| Role | Scope |
|---|---|
| Super Admin | Companies, administrator accounts (activate/deactivate), subscriptions, platform settings. **No tenant operational data.** |
| Admin | Business dashboard and reports, business settings and branches, staff performance oversight. As the business owner, also inherits Manager and Staff permissions inside **its own company only**, so the existing `admin@pcstore.local` workflows keep working. |
| Manager | Customer records, products and inventory, staff management, leads/promotions/follow-ups. Inherits Staff permissions. |
| Staff | Authorized customer records, inquiries, product availability, assigned leads/follow-ups, sales and orders |

Stage A mapping of the **existing** endpoints:

| Endpoints | Allowed roles |
|---|---|
| `/reports/overview`, `/reports/inventory`, `/reports/complaints` | Admin |
| Product write, inventory write, suppliers | Admin, Manager |
| Product/inventory read, customers, inquiries, complaints, orders, `/reports/sales` (the order list used by the Sales screen) | Admin, Manager, Staff |
| `/companies`, `/devices` | Super Admin |

"Authorized customer records" for Staff (assignment-based visibility) needs a lead/assignment model and is **deferred**. Until then, Staff can read the customer list.

### 12.2 Other decisions
- **Stock deduction:** approved. New completed sales deduct atomically, overselling is rejected, there is no retroactive deduction, and duplicates are prevented. → Stage B.
- **Company 1 Admin:** the existing `admin@pcstore.local` is linked (not recreated, credentials untouched) **before** enforcement goes live. The Super Admin is created through the server-side provisioning CLI (§12.4). There is no public registration endpoint.
- **Returns:** a working WinForms Returns screen is required, with branch-specific return records. → Stage D.
- **Git:** initialised only after the full source backup. Secrets, DB backups, bin, obj and .vs are excluded. Git does not replace DB backups.
- **Branch Management and basic Stock Transfers are back in pre-deadline scope.** WinForms screens are required for Branches, Stock Transfers, Returns/Inspections and Super Admin, keeping the current modern UI and sidebar.

### 12.3 Stage order (each stage verified before the next)
| Stage | Content |
|---|---|
| **A** | Backups, live DB preflight, migration readiness, **tenant security** (membership, roles, policies, `/register` closed, provisioning CLI, `/auth/me`, WinForms takes CompanyId from the login) |
| **B** | Overselling prevention + atomic stock deduction (`BranchInventories`/`StockMovements` foundation for MAIN) |
| **C** | Branch management, branch inventory, basic stock transfers + WinForms screens |
| **D** | Returns, inspections, quarantine, write-offs, movement history + WinForms Returns screen |
| **E** | Super Admin interface: companies, admin accounts, activate/deactivate, suspension, audit view; subscriptions/settings if time allows |

If time runs short, cut subscriptions, promotions and UI polish, never transaction safety.

### 12.4 Stage A schema (master migration `Phase8A_TenantMembershipAndAudit`)
- `CompanyUsers` and `PlatformAuditLogs` (§3.2, §3.6), plus an idempotent seed of the 4 Identity roles
- Company suspension columns, subscriptions and settings move to the Stage E migration
- Tenant DB: **no change in Stage A**

---

## 11. Decisions needed from you before implementation (resolved, see §12)
1. Confirm the role matrix in §2.1, especially whether Staff may receive and inspect, and whether only Managers may approve.
2. Confirm that **stock deduction on new sales** should be switched on in Phase 8 (recommended; without it, restocking inflates stock).
3. Provide the email of the existing account to become **Admin of Company 1**. You supply this when running the M-4 script; it is not stored in any file.
4. Decide whether the MVP demo must show a WinForms Returns screen, or whether API (`.http`) demonstration is acceptable.
5. Approve `git init` of the project folder before work begins.
