PC STORE CRM — PHASE 7 (STEP 1: REPORTS)

BASELINE: PCStoreCRM_Phase5_HTTPS_WinForms_Fix.zip (last confirmed working release).

Changes:
- Added live read-only Reports UI (Inventory, Complaints, Sales).
- Added four protected API routes: reports/overview, inventory, complaints, sales.
- Changed dashboard Reports navigation from placeholder to ReportsForm.
- No schema changes, SQL scripts, or migrations required.
- Complaints remain in dbo.Inquiries with Type = Complaint; no data is moved.
- Existing login/HTTPS/tenant configuration unchanged.
- This step does NOT implement separate Complaints table, RBAC, customers UI, or stock deduction.

HOW TO TRY:
1. BACK UP your working project. Extract this ZIP to a separate new folder.
2. Open PrintConnectCRM.slnx in Visual Studio.
3. Start Printcconnect.api using HTTPS (https://localhost:7296).
4. Start PrintConnect.WinForms, log in, click Reports.
5. Switch Inventory / Complaints / Sales and refresh.

WARNING: Not built or executed here (Windows/.NET tooling unavailable).
If you encounter an error, use your previous working version and send the exact error.
Do not run database migrations for this update.
