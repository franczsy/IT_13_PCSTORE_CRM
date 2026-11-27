PC Store CRM - Phase 7 Advanced Dashboard WF0100 Fix

Changed: PrintConnect.WinForms/DashboardForm.cs
Added DesignerSerializationVisibility.Hidden to SparkChart.Items and SparkChart.Mode.
This addresses WinForms designer diagnostics for runtime-only chart properties.
No database SQL, migrations, server settings, or demo data changed.

On Windows:
1. Extract to a NEW folder and open PrintConnectCRM.slnx.
2. Stop debugging, Build > Rebuild Solution.
3. Inspect the Error List (Build Only) and Build Output.
4. In Package Manager Console run (if the tenant database still needs its tables):
   Update-Database -Context TenantCrmDbContext -Project PrintConnect.infrastructure -StartupProject Printcconnect.api -Connection "Server=(localdb)\MSSQLLocalDB;Database=PCStoreCRM_Tenant1;Trusted_Connection=True;TrustServerCertificate=True;"
5. Only after migrations succeed, seed demo data against PCStoreCRM_Tenant1.

The code was patched but cannot be compiled/tested on Windows in this environment.
