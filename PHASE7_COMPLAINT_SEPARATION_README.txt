PC STORE CRM - PHASE 7 COMPLAINT / INQUIRY SEPARATION
====================================================

This patch is based on PCStoreCRM_Phase7_Reports_Step1.zip.

IMPORTANT BEFORE APPLYING MIGRATION
- Back up PCStoreCRM_Tenant1 in SSMS (Tasks > Back Up).
- Keep the working Phase 5/6 project as a separate untouched backup.
- Stop any running API and WinForms clients before migrating.
- Test in a COPY of the solution.

TO APPLY (Visual Studio Package Manager Console)
Update-Database -Context TenantCrmDbContext -Project PrintConnect.infrastructure -StartupProject Printcconnect.api -Connection "Server=(localdb)\MSSQLLocalDB;Database=PCStoreCRM_Tenant1;Trusted_Connection=True;TrustServerCertificate=True;"

The new migration creates dbo.Complaints, copies all existing complaint rows
(case-insensitive Type = Complaint) with their full text and timestamp, verifies
the copied count, then removes ONLY the copied complaint rows from Inquiries.
These actions run in EF Core's normal transactional migration.
LegacyInquiryId maps old inquiry IDs to the new complaint rows.

VERIFY IN SSMS
SELECT ComplaintId, LegacyInquiryId, CustomerName, Subject, Status FROM PCStoreCRM_Tenant1.dbo.Complaints;
SELECT InquiryId, Type, CustomerName, Subject FROM PCStoreCRM_Tenant1.dbo.Inquiries;

New: GET/POST /tenant/{companyId}/complaints
     PUT /tenant/{companyId}/complaints/{id}/status
Existing GET/POST /tenant/{companyId}/inquiries now handles inquiry/feedback.
For compatibility, old clients submitting Type=Complaint via /inquiries still
write to the new Complaints table. Reports read the new table.

LIMITATIONS
- Not compiled/tested on your Windows machine. Rebuild and test there.
- This does NOT implement complete tenant ownership authorization; keep the API
  local/private until authorization is strengthened.
- No changes to login credentials or to PCStoreCRM_Master are required.
