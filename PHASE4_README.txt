PC STORE CRM — PHASE 4 (source-code update; not compiled in this environment)

WHAT CHANGED
- Products: list/search, add, edit, archive (not hard-delete).
- Inventory: list/search, set stock and reorder threshold, low-stock flag.
- API: product update/archive, inventory read/upsert, inventory summary.
- Login: use the bearer token from the person who logged in, rather than a borrowed hardcoded account.
- Removed embedded third-party cloud database credentials from configuration and EF design-time factories.

IMPORTANT SETUP
1. BACK UP your working Phase 3 project and databases before testing.
2. This archive intentionally DOES NOT contain your classmate's cloud SQL passwords.
3. appsettings.json now points the MASTER database to local SQL Server LocalDB PCStoreCRM_Master.
4. Create/migrate your own master database and a tenant database (suggest PCStoreCRM_Tenant).
5. Register a Company and its CompanyDatabase record pointing to (localdb)\\MSSQLLocalDB / PCStoreCRM_Tenant, with CredentialKey empty. The desktop currently uses CompanyId = 1 for development; update ApiClient.CompanyId if needed.
6. Register your own test account via the local API /register endpoint. Do not reuse borrowed credentials.
7. Start BOTH Printcconnect.api and PrintConnect.WinForms in Visual Studio. API expected on http://localhost:5214.
8. Use the Products and Inventory sidebar buttons. Stock edits are manual; orders do NOT automatically decrement stock yet.
9. Role-based access control is NOT implemented; API currently requires authentication only.
10. This phase uses existing Product fields (SKU, name, price) and Inventory fields (stock, reorder level). Category/brand/model will need a future migration.

SECURITY
The source ZIP you supplied contained live-looking third-party SQL credentials. Ask their owner to rotate those credentials. Do not commit or share passwords in source control. Move your own credentials into User Secrets or environment variables.

TESTS TO PERFORM
- Build solution; start API and desktop; log in with your own account.
- Add a product, edit it, search it, archive it.
- Set inventory quantity and reorder level; check low-stock status.
- Restart application and verify records persist in your own SQL Server.
- Test duplicate product code and negative-stock rejection.
