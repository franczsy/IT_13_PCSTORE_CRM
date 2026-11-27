PC STORE CRM — PHASE 7 SIDEBAR NAVIGATION + UI UPDATE

WHAT CHANGED
- Sidebar navigation now opens Products, Inventory, Sales Orders, Customer Inquiries,
  Complaints and Reports inside the MAIN DASHBOARD WINDOW, not separate desktop windows.
- Dashboard returns to analytics without opening a new window.
- Added selected-page highlighting and consistent navigation appearance.
- Reports screen styled to match the dark navy / electric blue CRM theme.
- The underlying API calls and SQL Server migrations are unchanged.
- Customers, User Management, and Settings remain planned placeholders (not implemented).

IMPORTANT: This is a source-code update. It has not been compiled on Windows.

HOW TO TEST
1. BACK UP the last working project and your two databases.
2. Extract this ZIP into a NEW directory (not on top of your old project).
3. Open PrintConnectCRM.slnx in Visual Studio.
4. Build -> Rebuild Solution and check the Error List.
5. Run Printcconnect.api and PrintConnect.WinForms.
6. Click sidebar items: each should appear inside the same dashboard window.
7. Click Dashboard to return to analytics.

This update does NOT run migrations or seed demo records.
If your classmate's laptop still shows Invalid object name 'Products', first apply the existing
TenantCrmDbContext migrations to PCStoreCRM_Tenant1 with the usual Update-Database command.
