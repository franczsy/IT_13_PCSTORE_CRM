PC STORE CRM — PHASE 7 SALES & LIVE DASHBOARD UPDATE
====================================================
Based on: PCStoreCRM_Phase7_Modern_UI_1640_Demo_Records.zip

Changes:
- PrintConnect.WinForms/OrderForm.cs: replaces sparse legacy sales input UI with dark blue PC Store CRM sales interface, customer and product dropdowns from tenant API, estimated order price, validated positive quantity, create order, and recent orders list from /reports/sales.
- PrintConnect.WinForms/DashboardForm.cs: replaces all six placeholder overview cards with live stats from /tenant/1/reports/overview (customers, orders, active products, low stock, complaints, paid sales).
- Other files retained from the supplied Phase 7 project, including the Complaints migration and DEMO_DATA seed script.

IMPORTANT:
- No SQL migration is required for this UI update. It reads existing tenant tables.
- Sales orders are created through the existing API; this backend records orders as Paid and DOES NOT deduct inventory. This should be addressed before production usage.
- Seed records are DEMONSTRATION data and should not be described as real transactions.
- Your master and tenant databases must already be configured and the API must be listening at https://localhost:7296.
- Keep your old working project and database backups before changing versions.
- Not compiled/tested on Windows in this environment. Test with Visual Studio before demonstrating.

How to test:
1. Extract into a NEW folder and open PrintConnectCRM.slnx.
2. Start Printcconnect.api over HTTPS.
3. Start PrintConnect.WinForms and login.
4. Open Dashboard; live cards should display your seeded records (e.g. ~220 customers, 210 orders, ~252 products).
5. Open Sales & Orders; dropdowns should list customers and products, and recent sales grid should list existing orders.
6. Submit a test order only if desired. This changes your database. The grid should update afterward.

If cards fail: check Reports form. Both depend on the existing /tenant/{companyId}/reports/overview endpoint. Ensure the tenant registration exists and Complaints migration has been applied.
