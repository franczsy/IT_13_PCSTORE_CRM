/*
 PC STORE CRM - PHASE 8 PRESERVATION CHECKSUM (READ-ONLY)
 Run before and after every Phase 8 schema change and diff the output.
 Any difference in an ORIGINAL column set means: stop and restore from backup.
 Columns are listed explicitly so new Phase 8 columns never affect the result.
 Usage:
   sqlcmd -S "(localdb)\MSSQLLocalDB" -E -W -i DB_SCRIPTS\Phase8_Preservation_Checksum.sql
*/
SET NOCOUNT ON;

USE [PCStoreCRM_Tenant1];
SELECT 'Tenant1' AS Db, 'Products' AS TableName, COUNT(*) AS Rows_,
       CHECKSUM_AGG(BINARY_CHECKSUM(ProductId, ProductCode, ProductName, UnitPrice, IsActive, CreatedAt)) AS Checksum_
FROM dbo.Products
UNION ALL SELECT 'Tenant1','Inventories', COUNT(*),
       CHECKSUM_AGG(BINARY_CHECKSUM(InventoryId, ProductId, QuantityOnHand, ReorderLevel, LastUpdatedAt))
FROM dbo.Inventories
UNION ALL SELECT 'Tenant1','Customers', COUNT(*),
       CHECKSUM_AGG(BINARY_CHECKSUM(CustomerId, CustomerName, EmailAddress, PhoneNumber, Address, CreatedAt))
FROM dbo.Customers
UNION ALL SELECT 'Tenant1','Orders', COUNT(*),
       CHECKSUM_AGG(BINARY_CHECKSUM(OrderId, CustomerId, OrderDate, TotalAmount, Status))
FROM dbo.Orders
UNION ALL SELECT 'Tenant1','OrderItems', COUNT(*),
       CHECKSUM_AGG(BINARY_CHECKSUM(OrderItemId, OrderId, ProductId, Quantity, UnitPrice))
FROM dbo.OrderItems
UNION ALL SELECT 'Tenant1','Suppliers', COUNT(*),
       CHECKSUM_AGG(BINARY_CHECKSUM(SupplierId, SupplierCode, SupplierName, ContactPerson, ContactNumber, EmailAddress, Address, IsActive, CreatedAt))
FROM dbo.Suppliers
UNION ALL SELECT 'Tenant1','Inquiries', COUNT(*),
       CHECKSUM_AGG(BINARY_CHECKSUM(InquiryId, CustomerName, EmailAddress, Subject, [Type], Status, CreatedAt))
FROM dbo.Inquiries
UNION ALL SELECT 'Tenant1','Complaints', COUNT(*),
       CHECKSUM_AGG(BINARY_CHECKSUM(ComplaintId, LegacyInquiryId, CustomerName, EmailAddress, Subject, Status, CreatedAt))
FROM dbo.Complaints;

USE [PCStoreCRM_Master];
SELECT 'Master' AS Db, 'AspNetUsers' AS TableName, COUNT(*) AS Rows_,
       CHECKSUM_AGG(BINARY_CHECKSUM(Id, UserName, NormalizedUserName, Email, PasswordHash, SecurityStamp)) AS Checksum_
FROM dbo.AspNetUsers
UNION ALL SELECT 'Master','Companies', COUNT(*),
       CHECKSUM_AGG(BINARY_CHECKSUM(CompanyId, CompanyCode, CompanyName, IsActive, CreatedAt))
FROM dbo.Companies
UNION ALL SELECT 'Master','CompanyDatabases', COUNT(*),
       CHECKSUM_AGG(BINARY_CHECKSUM(CompanyDatabaseId, CompanyId, ServerName, DatabaseName, CredentialKey, IsActive))
FROM dbo.CompanyDatabases;
