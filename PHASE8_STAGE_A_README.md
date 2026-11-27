# PC Store CRM: Phase 8 Stage A (Tenant Security)

**Status:** implemented, applied to `PCStoreCRM_Master` on 27 Nov 2026, and verified.
**Tenant database:** `PCStoreCRM_Tenant1` was **not** changed in Stage A.

---

## What Stage A does

| Area | Behaviour |
|---|---|
| Roles | Uses ASP.NET Core Identity roles: `SuperAdmin`, `Admin`, `Manager`, `Staff`. They are seeded by the migration. |
| Company membership | The new `CompanyUsers` table gives each user exactly one company. Super Admin accounts never have one. |
| Tenant routes | Every `/tenant/{companyId}/…` route requires an **active membership in that company**. Access is re-checked against the database on every request, covering lockout, inactive membership, suspended company and inactive DB mapping. |
| Super Admin | Gets **403 on all tenant routes**. Platform routes are `/platform/companies` and `/platform/devices`. |
| Role permissions | **Admin:** everything in its own company, including reports.<br>**Manager:** product/inventory/supplier maintenance, plus everything Staff can do.<br>**Staff:** products (read), inventory (read), customers, inquiries, complaints, orders, and `reports/sales`.<br>The other reports are Admin only. |
| Registration | The public `/register` endpoint returns **404**. |
| Startup guard | The API **refuses to start** if any `/tenant` or `/platform` route is missing its policy. |
| Audit | `PlatformAuditLogs` is append-only; a trigger blocks UPDATE and DELETE. Provisioning and platform actions are logged. |
| Desktop app | Reads its company and role from `GET /auth/me` after login. `CompanyId` is no longer hard-coded. A Super Admin login is told that tenant screens are unavailable. |

---

## Create the Super Admin (do this yourself; choose your own password)

The Super Admin is created **only** on the server with the provisioning CLI. There is no HTTP endpoint for it.

1. Stop the API.
2. Open PowerShell in the solution folder.
3. Build: `dotnet build PrintConnectCRM.slnx`
4. Run:
   ```powershell
   cd Printcconnect.api\bin\Debug\net10.0
   dotnet Printcconnect.api.dll provision create-super-admin --email <your-platform-admin-email>
   ```
5. Type the password at the **hidden** prompt. It must have an uppercase letter, a lowercase letter, a digit, a symbol, and at least 6 characters.

Rules the CLI enforces:
- It refuses an email that already exists.
- It never converts or overwrites an existing account.
- The password is never accepted as an argument and is never logged.

### Other commands
| Command | Effect |
|---|---|
| `provision verify` | Read-only. Lists roles, users, memberships, and warns about companies with no active Admin. |
| `provision link-company-user --email E --company N --role Admin\|Manager\|Staff` | Links an **existing** account to a company. Never creates accounts or changes credentials. |
| `provision create-company-user --email E --company N --role Manager --display-name "Name"` | Creates a **new** tenant user. Uses the same hidden password prompt. |

---

## Test the existing login (needs you; I don't know the password)

1. In Visual Studio, start `Printcconnect.api` with the **https** profile, then start `PrintConnect.WinForms`.
2. Log in as `admin@pcstore.local` with your existing password.
3. **Expected:** "Login Successful … PC Store CRM • Admin", then the dashboard loads its live cards.
4. Open Customers, Products, Inventory, Sales Orders, Inquiries, Complaints and Reports. All should load as before.
5. *(After creating the Super Admin)* Log in with it. **Expected:** the "platform Super Admin account" message, and no dashboard.

---

## Automated tests (isolated copies only)

```powershell
powershell -ExecutionPolicy Bypass -File tests\StageA_SecurityTests.ps1 -BackupDir "C:\PCStoreCRM_Backups\Phase8_StageA_PreChange_20261127_133511"
```

- The script restores `*_StageATest` copies from the backup and creates random-password test accounts.
- It runs the API on port 5299 against the copies and checks 60 assertions.
- It refuses to touch any database not named `*_StageATest`.

---

## Known issue (pre-existing, not Stage A)

`GET /tenant/{id}/orders` returns 500 because of a JSON reference cycle (`Order → OrderItems → Order`).
- The handler is unchanged from Phase 7, and the desktop app never calls it (Sales uses `reports/sales`).
- It will be fixed in Stage B together with the order/stock work.

---

## Rollback (Stage A only)

1. **Code:** `git checkout 1161331 -- .` (the Phase 7 baseline commit). The Phase 7 code works on the migrated Master: it ignores the new tables and roles. ⚠ Phase 7 has **no tenant isolation**.
2. **Schema:** with the API stopped, run:
   ```powershell
   sqlcmd -S "(localdb)\MSSQLLocalDB" -E -I -d PCStoreCRM_Master -b -i DB_SCRIPTS\Phase8A_Master_Down.sql
   ```
   This removes the 4 roles, `CompanyUsers`, `PlatformAuditLogs` and the migration-history row. Export `PlatformAuditLogs` first if you want to keep it.
3. **Full restore:** `C:\PCStoreCRM_Backups\Phase8A_ImmediatelyBeforeMasterMigration_<timestamp>\PCStoreCRM_Master.bak` (verified with CHECKSUM).

Always run `sqlcmd` with **`-I`**. The Identity tables have filtered indexes that require `QUOTED_IDENTIFIER ON`.
