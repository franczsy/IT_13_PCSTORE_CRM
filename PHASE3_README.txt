PC Store CRM - Phase 3

What's changed:
- New DashboardForm with sidebar navigation.
- Login now opens DashboardForm after successful API authentication.
- Existing inquiry, sales/order, and complaints windows are preserved and accessible.
- Other navigation entries are clearly marked as planned, not falsely represented as implemented.
- Form1 window title identifies Customer Inquiries.

Run:
1. Open the existing solution in Visual Studio.
2. Start Printcconnect.api and PrintConnect.WinForms together.
3. Log in using your own development account.
4. Use the dashboard sidebar to open Sales & Orders, Customer Inquiries and Complaints.

Important:
- This change has not been built or runtime-tested on Windows here.
- Do not treat the dashboard as proof that RBAC or reports are implemented.
- Do not use a shared development password for production.
