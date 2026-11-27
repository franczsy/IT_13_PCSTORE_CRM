/*
 PC STORE CRM - SAMPLE DATA FOR CLASSROOM DEMONSTRATION
 IMPORTANT: Creates fictional / DEMO records, not genuine sales or customers.
 Run ONLY in PCStoreCRM_Tenant1 AFTER tenant migrations including Complaints.
 Idempotent using DEMO- prefixes. Never deletes or overwrites existing data.
 Uses one transaction. Run as a query in SSMS, review counts afterward.
*/
USE [PCStoreCRM_Tenant1];
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF OBJECT_ID(N'dbo.Products', N'U') IS NULL OR
   OBJECT_ID(N'dbo.Inventories', N'U') IS NULL OR
   OBJECT_ID(N'dbo.Customers', N'U') IS NULL OR
   OBJECT_ID(N'dbo.Inquiries', N'U') IS NULL OR
   OBJECT_ID(N'dbo.Complaints', N'U') IS NULL OR
   OBJECT_ID(N'dbo.Orders', N'U') IS NULL OR
   OBJECT_ID(N'dbo.OrderItems', N'U') IS NULL OR
   OBJECT_ID(N'dbo.Suppliers', N'U') IS NULL
BEGIN
    THROW 51001, 'Required tenant tables missing. Apply Phase 7 tenant migrations before seeding.', 1;
END;

BEGIN TRY
 BEGIN TRANSACTION;
 ;WITH nums AS (
   SELECT TOP (250) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) n
   FROM sys.all_objects a CROSS JOIN sys.all_objects b
 )
 INSERT dbo.Products (ProductCode, ProductName, UnitPrice, IsActive, CreatedAt)
 SELECT CONCAT('DEMO-P-', RIGHT(CONCAT('0000', n), 4)),
        CONCAT(CHOOSE((n-1)%8+1,'Intel Core i5 Processor','AMD Ryzen CPU','NVIDIA GeForce GPU','Kingston DDR4 RAM','Samsung NVMe SSD','ASUS Motherboard','Corsair Power Supply','Logitech Gaming Mouse'), ' - Demo ',n),
        CAST(750 + ((n * 137) % 48000) AS decimal(18,2)), 1, DATEADD(day, -(n%140), SYSUTCDATETIME())
 FROM nums
 WHERE NOT EXISTS (SELECT 1 FROM dbo.Products p WHERE p.ProductCode = CONCAT('DEMO-P-', RIGHT(CONCAT('0000', n), 4)));

 ;WITH nums AS (
   SELECT TOP (220) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) n
   FROM sys.all_objects a CROSS JOIN sys.all_objects b
 )
 INSERT dbo.Customers (CustomerName, EmailAddress, PhoneNumber, Address, CreatedAt)
 SELECT CONCAT('DEMO Customer ', RIGHT(CONCAT('0000', n),4)),
        CONCAT('demo.customer.', RIGHT(CONCAT('0000', n),4),'@example.com'),
        CONCAT('09',RIGHT(CONCAT('000000000', n),9)),
        CONCAT('Demo Address ',n,', Davao City'), DATEADD(day,-(n%180),SYSUTCDATETIME())
 FROM nums
 WHERE NOT EXISTS (SELECT 1 FROM dbo.Customers c WHERE c.EmailAddress = CONCAT('demo.customer.',RIGHT(CONCAT('0000',n),4),'@example.com'));

 ;WITH nums AS (
   SELECT TOP (60) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) n
   FROM sys.all_objects a CROSS JOIN sys.all_objects b
 )
 INSERT dbo.Suppliers (SupplierCode, SupplierName, ContactPerson, ContactNumber, EmailAddress, Address, IsActive, CreatedAt)
 SELECT CONCAT('DEMO-S-',RIGHT(CONCAT('0000',n),4)), CONCAT('Demo PC Parts Supplier ', n),
        CONCAT('Demo Contact ',n), '09000000000', CONCAT('demo.supplier.',n,'@example.com'), 'Demo Supplier Location', 1, SYSUTCDATETIME()
 FROM nums
 WHERE NOT EXISTS (SELECT 1 FROM dbo.Suppliers s WHERE s.SupplierCode = CONCAT('DEMO-S-',RIGHT(CONCAT('0000',n),4)));

 INSERT dbo.Inventories (ProductId, QuantityOnHand, ReorderLevel, LastUpdatedAt)
 SELECT p.ProductId, CAST((p.ProductId*7)%53 AS decimal(18,2)), CAST(5 + (p.ProductId%6) AS decimal(18,2)), SYSUTCDATETIME()
 FROM dbo.Products p
 WHERE p.ProductCode LIKE 'DEMO-P-%'
   AND NOT EXISTS (SELECT 1 FROM dbo.Inventories i WHERE i.ProductId=p.ProductId);

 ;WITH nums AS (
   SELECT TOP (220) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) n
   FROM sys.all_objects a CROSS JOIN sys.all_objects b
 )
 INSERT dbo.Inquiries (CustomerName, EmailAddress, Subject, Message, [Type], Status, CreatedAt)
 SELECT CONCAT('DEMO Inquiry Customer ',n), CONCAT('demo.inquiry.',n,'@example.com'),
        CONCAT('DEMO-INQ-',RIGHT(CONCAT('0000',n),4),' product availability'),
        CONCAT('Fictional inquiry ',n,' for UI and reporting demonstration.'),
        CASE WHEN n%3=0 THEN 'Feedback' ELSE 'Inquiry' END,
        CASE WHEN n%4=0 THEN 'Resolved' ELSE 'Open' END,
        DATEADD(day,-(n%95),SYSUTCDATETIME())
 FROM nums
 WHERE NOT EXISTS (SELECT 1 FROM dbo.Inquiries i WHERE i.Subject = CONCAT('DEMO-INQ-',RIGHT(CONCAT('0000',n),4),' product availability'));

 ;WITH nums AS (
   SELECT TOP (220) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) n
   FROM sys.all_objects a CROSS JOIN sys.all_objects b
 )
 INSERT dbo.Complaints (LegacyInquiryId,CustomerName, EmailAddress, Subject, Message, Status, CreatedAt)
 SELECT NULL, CONCAT('DEMO Complaint Customer ',n), CONCAT('demo.complaint.',n,'@example.com'),
        CONCAT('DEMO-CMP-',RIGHT(CONCAT('0000',n),4),' support concern'),
        CONCAT('Fictional complaint ',n,' for coursework demonstration.'),
        CASE WHEN n%5=0 THEN 'Resolved' WHEN n%4=0 THEN 'In Progress' ELSE 'Open' END,
        DATEADD(day,-(n%100),SYSUTCDATETIME())
 FROM nums
 WHERE NOT EXISTS (SELECT 1 FROM dbo.Complaints c WHERE c.Subject = CONCAT('DEMO-CMP-',RIGHT(CONCAT('0000',n),4),' support concern'));

 /* 210 sample orders: unique marker via a reserved timestamp series on day 2020-01-01.
    All demo orders use only demo customers, and order items use demo products.
    We use the same marker to avoid inserting duplicates when script is rerun. */
 ;WITH nums AS (
   SELECT TOP (210) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) n
   FROM sys.all_objects a CROSS JOIN sys.all_objects b
 )
 INSERT dbo.Orders (CustomerId, OrderDate, TotalAmount, Status)
 SELECT c.CustomerId, DATEADD(minute,n,CAST('2020-01-01T00:00:00' AS datetime2)),
        p.UnitPrice * (1 + n%3),
        CASE WHEN n%4=0 THEN 'Paid' WHEN n%4=1 THEN 'Pending' ELSE 'Delivered' END
 FROM nums
 JOIN dbo.Customers c ON c.EmailAddress=CONCAT('demo.customer.',RIGHT(CONCAT('0000',n),4),'@example.com')
 JOIN dbo.Products p ON p.ProductCode=CONCAT('DEMO-P-',RIGHT(CONCAT('0000',n),4))
 WHERE NOT EXISTS (
    SELECT 1 FROM dbo.Orders o
    WHERE o.CustomerId = c.CustomerId
      AND o.OrderDate = DATEADD(minute,n,CAST('2020-01-01T00:00:00' AS datetime2))
 );

 ;WITH nums AS (
   SELECT TOP (210) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) n
   FROM sys.all_objects a CROSS JOIN sys.all_objects b
 )
 INSERT dbo.OrderItems (OrderId, ProductId, Quantity, UnitPrice)
 SELECT o.OrderId, p.ProductId, (1+n%3), p.UnitPrice
 FROM nums
 JOIN dbo.Customers c ON c.EmailAddress=CONCAT('demo.customer.',RIGHT(CONCAT('0000',n),4),'@example.com')
 JOIN dbo.Orders o ON o.CustomerId=c.CustomerId AND o.OrderDate=DATEADD(minute,n,CAST('2020-01-01T00:00:00' AS datetime2))
 JOIN dbo.Products p ON p.ProductCode=CONCAT('DEMO-P-',RIGHT(CONCAT('0000',n),4))
 WHERE NOT EXISTS (SELECT 1 FROM dbo.OrderItems i WHERE i.OrderId=o.OrderId AND i.ProductId=p.ProductId);
 COMMIT;
END TRY
BEGIN CATCH
 IF @@TRANCOUNT > 0 ROLLBACK;
 THROW;
END CATCH;

SELECT 'Products' AS TableName,COUNT(*) AS TotalRecords FROM dbo.Products
UNION ALL SELECT 'Inventory',COUNT(*) FROM dbo.Inventories
UNION ALL SELECT 'Customers',COUNT(*) FROM dbo.Customers
UNION ALL SELECT 'Orders',COUNT(*) FROM dbo.Orders
UNION ALL SELECT 'Order Items',COUNT(*) FROM dbo.OrderItems
UNION ALL SELECT 'Suppliers',COUNT(*) FROM dbo.Suppliers
UNION ALL SELECT 'Inquiries',COUNT(*) FROM dbo.Inquiries
UNION ALL SELECT 'Complaints',COUNT(*) FROM dbo.Complaints;
GO
