# PC Store CRM: Phase 9 (use-case diagram alignment)

**Source of truth:** the four-actor use-case diagram (`Blank diagram.pdf`, 27 Oct 2026) and *CRM System – Project Documentation & Rationale* (14 Nov 2026).
The older three-actor diagram (`CRM_Use_Case_Diagram_Editable.pptx`) is superseded.

Everything is enforced in the API. WinForms buttons are hints: actions a role can never use are hidden on the new pages.

---

## Role matrix (what Phase 9 added or changed)

| Capability | Super Admin | Admin | Manager | Staff |
|---|:-:|:-:|:-:|:-:|
| Business dashboard (WinForms "Dashboard") | — | ✅ | — | — |
| Reports: overview / inventory / complaints (**was Admin-only**) | — | ✅ | ✅ own company | — |
| Sales history (`reports/sales`, `orders`) | — | ✅ all | ✅ all | authorized customers only |
| Customers: view | — | ✅ all | ✅ all | **authorized only** |
| Customers: create | — | ✅ | ✅ | ✅ (auto-assigned to the creator) |
| Customers: edit, grant/revoke Staff access | — | ✅ | ✅ | — |
| Team: create / rename / deactivate **Staff** | — | ✅ | ✅ | — |
| Team: same for **Managers**, Staff ↔ Manager role change | — | ✅ | — | — |
| Team: anything on **Admin / Super Admin** accounts, or on your own account | — | — | — | — |
| Leads & follow-ups: create, assign, edit, reassign | — | ✅ | ✅ | — |
| Leads: update stage / notes | — | ✅ | ✅ | own assignments |
| Follow-ups: schedule | — | ✅ (anyone) | ✅ (anyone) | self only, authorized customers / own leads |
| Follow-ups: complete / reschedule | — | ✅ | ✅ | own assignments |
| Follow-ups: cancel | — | ✅ | ✅ | — |
| Promotions: view | — | ✅ | ✅ | ✅ |
| Promotions: create / edit / activate / pause / end | — | ✅ | ✅ | — |
| Retention (repeat / lapsed customers → outreach follow-ups) | — | ✅ | — | — |
| Staff performance report | — | ✅ | — | — |
| Business settings: change | — | ✅ | — | — |
| Accept platform terms for the company | — | ✅ | — | — |
| Subscription plans, company subscriptions | ✅ | — | — | — |
| Terms and conditions: draft / publish / view acceptance | ✅ | — | — | — |
| Any `/tenant/*` data | **403** | own company | own company | own company |

Promotion types are the four on the diagram: **PC bundle, Free PC check-up (repeat client), Student discount, Seasonal sale.**

---

## "View Authorized Customer Records"

The 14 Nov documentation says Staff visibility is restricted to *assigned accounts/customers*. A customer is authorized for a Staff member when:

1. it is explicitly assigned to them (`CustomerAssignments`, granted by a Manager/Admin), or
2. they registered it themselves (auto-assignment, source `CreatedByStaff`), or
3. it is linked to a lead or follow-up currently assigned to them (this includes retention outreach).

**Enforced on:**
- customer list and detail;
- `POST /orders`;
- order list, lookup and returnable lines;
- `reports/sales`;
- dispatch and deliver;
- return request, list, receive and inspect.

A Staff member who is not authorized gets **403** with `"error": "CustomerNotAssigned"`.

**Transition:** existing customers have no assignments, so after the upgrade Staff see only customers they create until a Manager assigns access. To keep sales running while assignments are set up, an Admin can set **Business Settings → Staff customer access = `AllCustomers`** (old behaviour), then return it to `AssignedOnly` (the default). No existing order or customer row is changed.

---

## Schema (additive only)

| DB | Migration | New tables |
|---|---|---|
| Tenant | `20261129061249_Phase9_CrmWorkflows` | `CustomerAssignments`, `Leads`, `FollowUps`, `Promotions`, `BusinessSettings` |
| Master | `20261129061251_Phase9_SubscriptionsAndTerms` | `SubscriptionPlans`, `CompanySubscriptions`, `TermsVersions`, `CompanyTermsAcceptances` |

- Neither migration alters or drops any existing table, column or row.
- Reviewed idempotent scripts: `DB_SCRIPTS/Phase9_{Tenant,Master}_{Up,Down}.sql`. Run `sqlcmd` with `-I`.
- Constraints:
  - CHECK constraints on stages, statuses, types, dates and discounts.
  - At most one *current* subscription per company (filtered unique index).
  - At most one *published* terms version.
  - New tables reference `Customers` with `Restrict` (no cascade deletes).

**Before applying to the real databases:**

1. `BACKUP DATABASE … WITH COPY_ONLY, CHECKSUM`, then `RESTORE VERIFYONLY` for both `PCStoreCRM_Master` and `PCStoreCRM_Tenant1`.
2. Run `DB_SCRIPTS/Phase8_Preservation_Checksum.sql` and save the output.
3. Apply `Phase9_Tenant_Up.sql` and `Phase9_Master_Up.sql` with an explicit database.
4. Re-run the checksum and diff it. Any difference → restore.

> On 29 Nov 2026 neither original database was registered in LocalDB, and no `.mdf`/`.bak` of them existed on the machine, so these steps have **not** been run against real data. All verification used uniquely named disposable databases.

---

## Tests (all against disposable SQL Server LocalDB databases that are dropped afterwards)

```powershell
dotnet build PrintConnectCRM.slnx
# API: Stage A–E regression + Phase 9 workflows (forbidden roles, cross-company, Staff assignment boundaries)
dotnet run --project tests\StageE_LocalDbCheck -- Printcconnect.api\bin\Debug\net10.0\Printcconnect.api.dll <data dir>
# WinForms logic (no API): role gating on every screen
dotnet run --project tests\StageC_UiLogicCheck
# Real WinForms screens as Admin / Manager / Staff / Super Admin against seeded SQL Server data (+ screenshots).
# Opens visible windows: do not use the desktop while it runs.
dotnet run --project tests\Phase9_UiLiveCheck -- Printcconnect.api\bin\Debug\net10.0\Printcconnect.api.dll <data dir> <screenshot dir>
# Migration preservation: Phase 7 schema + DEMO seed -> Phase 8 -> Phase 9 -> Down -> Up, checksums compared
powershell -ExecutionPolicy Bypass -File tests\Phase9_MigrationPreservation.ps1 -DataDir <data dir>
```

---

## Decisions to confirm / open access rules

1. **Staff may create customers** (walk-in sales keep working); the new customer is auto-assigned to them. The diagram puts "manage customer records" under Manager. To make creation Manager-only, add `.RequireAuthorization(Policies.TenantManagerOrAdmin)` to `POST /customers`.
2. **Inquiries and complaints are not assignment-scoped.** Staff still see all of them, because they carry only a name/email with no customer link. The proposal's "inquiries … permitted by their assignments" needs an inquiry-to-customer link or an inquiry assignee first.
3. **Returns warehouse work is scoped by customer** (receive/inspect). Staff cannot receive goods for a customer they are not authorized for. If receiving staff should handle any return, relax `DenyReturnAsync` for those two routes.
4. **Staff performance and retention are Admin-only**, as drawn on the diagram. Managers might reasonably need both.
5. **Permissions = role + customer/lead/follow-up assignments.** There are no per-permission toggles. Managers cannot reset Staff passwords; they deactivate and recreate.
6. **Subscriptions are recorded, not enforced.** Plan limits (users/branches), billing and expiry do not block access.
7. **Terms acceptance is recorded, not enforced.** Companies that have not accepted are not blocked.
8. **Promotions do not change prices.** They are tracked and drive retention outreach; order totals are unchanged.
9. **Orders recorded before stock tracking carry no user**, so staff performance cannot attribute them.
