PC STORE CRM — PHASE 5 (authentication fix and tenant setup guide)

Changes:
- Login explicitly requests bearer tokens (?useCookies=false), rather than cookie auth.
- Login and product/inventory forms share ApiClient.Http.
- After login, the desktop app verifies its token against a protected /auth/check endpoint.
- Logout clears the bearer token; password field is masked.
- No database migrations or existing user accounts are deleted.

INSTALL / TEST
1. Back up Phase 4. Extract this archive to a NEW PCStoreCRM_Phase5 folder.
2. Open PrintConnectCRM.slnx in Visual Studio. Build the solution.
3. Start Printcconnect.api (http://localhost:5214), then PrintConnect.WinForms.
4. Log in with the NEW password you registered in Phase 4. Do not share it.
5. If login succeeds, /auth/check accepted your bearer token. Try Products and Inventory.
6. If Products/Inventory now show HTTP 500, the next issue is tenant provisioning.

TENANT DATABASE SETUP (local development only)
A. Stop the API. In Package Manager Console run:
   Update-Database -Context TenantCrmDbContext -Project PrintConnect.infrastructure -StartupProject Printcconnect.api
   This project's design-time tenant context targets (localdb)\MSSQLLocalDB / PCStoreCRM_Tenant.
B. Refresh SQL Server Object Explorer and verify PCStoreCRM_Tenant and its tables exist.
C. The desktop client currently requests company ID 1. The master database must have an
   ACTIVE Company with CompanyId=1 and an ACTIVE CompanyDatabase row with matching CompanyId,
   ServerName=(localdb)\MSSQLLocalDB and DatabaseName=PCStoreCRM_Tenant.
   Check existing records before adding any. Do NOT assume a company exists just because
   you registered an Identity user: user registration does not provision a tenant.
D. For local setup, the existing POST /companies endpoint can create a company plus its
   database mapping, but it requires authentication and may assign a DIFFERENT CompanyId.
   Use that returned CompanyId in ApiClient.cs instead of assuming 1.
   The existing endpoint has no role restrictions; secure it before production.
E. If you need help creating the mapping safely, share the current Companies and
   CompanyDatabases rows (no passwords) or API errors. Do not run arbitrary INSERTs.

LIMITATIONS
- No Windows/.NET build or live SQL test was possible in this environment.
- Company authorization remains incomplete: the API authorizes login, not membership
  in the requested tenant. Do not deploy multi-tenant access to production yet.
- Product/Inventory screens were not otherwise redesigned.
