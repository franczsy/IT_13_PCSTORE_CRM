PC Store CRM — Phase 7 UI Refresh + Fictional Demo Data
========================================================
Source baseline: PCStoreCRM_Phase7_Complaints_Separated.zip

DESIGN
- Customer Inquiries: navy/blue form, full-width inputs, dedicated message box, quick actions.
- Complaints: navy/blue search and table layout, dedicated complaints endpoint retained.
- Products and Inventory: navy/blue listing, basic summary counts, corrected Edit Product handler,
  safer stock ComboBox selection, separate OUT OF STOCK/LOW STOCK/IN STOCK labels.
- The application's existing Dashboard sidebar remains intact. These screens are styled child windows.
- Styling is implemented in WinForms/C#; generated reference images are NOT used as static backgrounds.
- All current ASP.NET Core API endpoints, HTTPS settings, and EF Core entities/migrations preserved.

DEMO DATA
- DEMO_DATA/01_Seed_PCStoreCRM_Tenant1.sql inserts up to:
  250 fictional products, 250 inventory rows, 220 customers, 60 suppliers,
  220 inquiries, 220 complaints, 210 orders, 210 order items.
  Total ~1,640 sample rows if starting from zero.
- All data is visibly marked DEMO; these are NOT real customer or sales records.
- It checks for required tables and does not modify existing records.
- Script is idempotent for seed records, and runs inside a transaction.
- Existing real PCStoreCRM_Tenant1 data is preserved.

INSTALL / RUN
1. BACK UP your working project and PCStoreCRM_Tenant1 database first.
2. Extract this ZIP into a NEW folder, open PrintConnectCRM.slnx in Visual Studio.
3. Stop other APIs using port 7296. Build solution. Start Printcconnect.api,
   then PrintConnect.WinForms. Ensure API HTTPS is https://localhost:7296.
4. Check Phase 7 tenant migration has been applied to PCStoreCRM_Tenant1:
   dbo.Complaints must exist. If not, use EF Core Update-Database with
   -Context TenantCrmDbContext -Project PrintConnect.infrastructure
   -StartupProject Printcconnect.api and explicit PCStoreCRM_Tenant1 connection.
5. Open SQL Server Management Studio, select (localdb)\\MSSQLLocalDB.
   Open DEMO_DATA/01_Seed_PCStoreCRM_Tenant1.sql and review it.
   Execute it only on YOUR OWN test/local database (never classmate's project DB).
6. Refresh Products, Inventory, Complaints, and Reports in WinForms.
7. To show your instructor, run the final SELECT count query from the SQL file.

LIMITATIONS
- This archive is SOURCE CODE, not a precompiled tested Windows build.
- Windows/.NET 10 build and UI behavior must be checked in Visual Studio.
- Existing database is NOT bundled, and demo records do not populate until you run the SQL.
- Demo orders are historical illustrative records, not genuine transactions; the seed does not deduct inventory.
- Keep the local database private and avoid using your original password on shared computers.
