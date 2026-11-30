# PC Store CRM: Phase 10 (complaint review, company rating, white & purple design)

Design source: the approved previews `pc-store-crm-screen-gallery.html` and `inventory-stock-workspace.html`,
**purple variant** (accent `#6D28D9`, deep `#3E218A`, selection tint `#EFE7FB`, navy text `#17233C`).

---

## 1. Complaints review and editing

- **Review complaint** button, double-click a row, or press Enter. The dialog shows:
  - the customer, email and subject;
  - the date filed and the last update (time and who made it);
  - the current status;
  - the **full message**.
- **Status** (Open / In Progress / Resolved, in any direction) uses the existing `PUT complaints/{id}/status`. It now also records who made the change and when.
- **Details** (customer, email, subject, message) use the new `PUT complaints/{id}`.
  - Validation: customer name required (max 100 characters); subject required (max 200); email valid or blank; message max 4,000 characters.
  - Stale-edit protection: if someone else saved after you opened the complaint, the save is refused (409) and you're asked to reopen it.
- **After saving:** the row and the summary cards update in place. The selection, scroll position, search and filters are kept. If the complaint no longer matches the current filter, a note says it's now hidden.
- **Failures:** the dialog stays open with the reason. If the details saved but the status change failed, it says exactly that.

| Action | Staff | Manager | Admin | Super Admin / other company |
|---|:-:|:-:|:-:|:-:|
| Review (`GET complaints/{id}`) | ✅ | ✅ | ✅ | 403 |
| Change status | ✅ | ✅ | ✅ | 403 |
| Edit details | 403 | ✅ | ✅ | 403 |

## 2. Company rating

- **Recording a rating:** when the inquiry type is **Feedback**, the Customer Inquiries form shows an optional 1–5 star control (mouse or keyboard: arrows, 1–5, Delete). Ratings are refused on other types, and values outside 1–5 are rejected.
- **Dashboard:** a **Customer rating** card shows the average of the ratings customers actually gave (`reports/overview`: `ratingAverage`, `ratingCount`), for example "4.5 / 5 · ★ average of 2 customer ratings". With none, it shows **No ratings yet**.
- **Unrated feedback:** older feedback and feedback saved without stars stay unrated and are ignored in the average.
- **Scope:** each company's database holds only its own feedback, so every company's rating is its own (tested).

## 3. Design

- **Shared theme:** `CrmTheme.cs` holds the palette, a single `StyleButton`, readable disabled buttons, light tables with pale purple selection, status chips, drop-downs and dialogs. `UiControls.cs` adds the light sidebar and scrollbar plus the gradient panel, stock meter and star rating.
- **Sign in:** a split layout with a purple brand panel. The email and password fields have icons, Show/Hide toggles the password, and errors appear inline (no pop-ups). Below 720 px the brand becomes a band above the form. Login and role routing are unchanged.
- **Super Admin:**
  - A left navigation rail like the main app replaces the default tab strip; all five sections are kept.
  - Subscriptions now has two separate cards: **Subscription plans** (New / Edit plan) and **Company subscriptions** (Change subscription).
  - The minimum window size is 900×620; Subscriptions scrolls below that.
- **Inventory (Stock watch):**
  - **Stock watch banner:** the number of products needing attention, with the two most urgent shown (including stock held at another branch).
  - **Product list:** search, branch selector, All / In stock / Low / Out / Alerts chips, and an On hand column that sorts.
  - **Details panel:** the branch stock with a reorder meter, balances at other branches, and recent activity.
  - **Actions:** **Update Stock** opens the existing stock adjustment dialog. **Transfer from …** uses the existing idempotent stock-transfer endpoint. Both are Manager/Admin only; Staff see availability only.
  - **Narrow widths:** below 980 px the details move under the list.
- **Clipping fixes:**
  - Tables hide low-priority columns before the last column would be cut off (Complaints, Sales Orders, Inquiries).
  - Page subtitles end with "…" instead of being cut mid-word.
  - "&" now displays in titles and buttons.
  - The Inventory header button and the dashboard rating detail are no longer clipped.

## 4. Schema (additive only)

| DB | Migration | Change |
|---|---|---|
| Tenant | `20261130053153_Phase10_ComplaintReviewAndRatings` | `Inquiries.Rating int NULL` + CHECK 1–5; `Complaints.UpdatedAt datetime2 NULL`, `Complaints.UpdatedByName nvarchar(256) NULL` |

- **Scripts:** reviewed idempotent scripts are `DB_SCRIPTS/Phase10_Tenant_Up.sql` and `Phase10_Tenant_Down.sql`. The Down script drops only the three new columns, which discards any recorded ratings and edit stamps.
- **Original databases:** `PCStoreCRM_Master` and `PCStoreCRM_Tenant1` are still not on this machine, so **nothing was applied to them**.
- **Demo databases:** `PCStoreCRM_Demo_*` were not migrated either. Run `C:\Users\franc\IT13_TestData\Upgrade-DemoDatabase.ps1`. It backs both demo databases up `WITH CHECKSUM`, runs `RESTORE VERIFYONLY`, then migrates. **Until then, Customer Inquiries and Complaints fail against the demo copy with the new API.**

## 5. Tests

```powershell
dotnet build PrintConnectCRM.slnx
dotnet run --project tests\StageE_LocalDbCheck -- Printcconnect.api\bin\Debug\net10.0\Printcconnect.api.dll <data dir>     # 329 checks
dotnet run --project tests\StageC_UiLogicCheck                                                                             # 103 checks
dotnet run --project tests\Phase9_UiLiveCheck -- Printcconnect.api\bin\Debug\net10.0\Printcconnect.api.dll <data dir> <screenshot dir>   # 56 checks
powershell -ExecutionPolicy Bypass -File tests\Phase9_MigrationPreservation.ps1 -DataDir <data dir>                        # Phase 9 + 10
```

## 6. Hands-on QA session (2026-11-30)

`tests/QA_Session` drives the real WinForms forms against the API and the isolated QA databases `PCStoreCRM_QA_Master`, `PCStoreCRM_QA_Tenant` and `PCStoreCRM_QA_Tenant2`. Its modes are `setup`, `run`, `verify` (restart), `retest`, `roles`, `extra`, `leads` and `returnsui`. Results and screenshots are saved under `C:\Users\franc\IT13_TestData\qa_session`. The session fixed two defects:

- **Products → Edit Product** always sent `isActive = true`, so editing an archived product silently re-activated it. The editor now keeps the product's current status.
- **Products toolbar:** at the minimum window width, the fixed 340 px search column covered **+ Add Product**. The search box now shrinks (to a 160 px minimum) so every action stays visible.

`Phase9_UiLiveCheck` opens real windows **off-screen**. Its modal dialogs still become the active window briefly, so avoid typing while it runs.
