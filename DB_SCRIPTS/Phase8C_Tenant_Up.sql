BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN

    SET XACT_ABORT ON;
    IF EXISTS (
        SELECT 1 FROM dbo.Inventories i
        LEFT JOIN (SELECT ProductId, SUM(QuantityChange) AS Total FROM dbo.StockMovements
                   WHERE Bucket = N'Available' GROUP BY ProductId) m ON m.ProductId = i.ProductId
        WHERE i.QuantityOnHand <> ISNULL(m.Total, 0))
        THROW 51084, 'Phase8C pre-flight: StockMovements do not reconcile with Inventories. Investigate before migrating.', 1;
    IF EXISTS (SELECT 1 FROM dbo.StockMovements m WHERE NOT EXISTS (SELECT 1 FROM dbo.Inventories i WHERE i.ProductId = m.ProductId))
        THROW 51084, 'Phase8C pre-flight: StockMovements reference products without an Inventories row.', 1;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    ALTER TABLE [Orders] ADD [BranchId] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE TABLE [Branches] (
        [BranchId] int NOT NULL IDENTITY,
        [BranchCode] nvarchar(20) NOT NULL,
        [BranchName] nvarchar(150) NOT NULL,
        [Address] nvarchar(300) NULL,
        [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [UpdatedAt] datetime2 NULL,
        [UpdatedByUserId] nvarchar(450) NULL,
        [UpdatedByName] nvarchar(256) NULL,
        CONSTRAINT [PK_Branches] PRIMARY KEY ([BranchId])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE TABLE [BranchInventories] (
        [BranchInventoryId] int NOT NULL IDENTITY,
        [BranchId] int NOT NULL,
        [ProductId] int NOT NULL,
        [Bucket] nvarchar(30) NOT NULL,
        [Quantity] decimal(18,2) NOT NULL,
        [UpdatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_BranchInventories] PRIMARY KEY ([BranchInventoryId]),
        CONSTRAINT [CK_BranchInventories_Quantity_NonNegative] CHECK ([Quantity] >= 0),
        CONSTRAINT [FK_BranchInventories_Branches_BranchId] FOREIGN KEY ([BranchId]) REFERENCES [Branches] ([BranchId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_BranchInventories_Products_ProductId] FOREIGN KEY ([ProductId]) REFERENCES [Products] ([ProductId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE TABLE [StockTransfers] (
        [StockTransferId] int NOT NULL IDENTITY,
        [TransferNumber] AS CONCAT('TRF-', RIGHT(CONCAT('000000', [StockTransferId]), 6)) PERSISTED,
        [FromBranchId] int NOT NULL,
        [ToBranchId] int NOT NULL,
        [Status] nvarchar(20) NOT NULL,
        [Notes] nvarchar(500) NULL,
        [ClientRequestId] uniqueidentifier NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [CreatedByUserId] nvarchar(450) NULL,
        [CreatedByName] nvarchar(256) NULL,
        [CompletedAt] datetime2 NULL,
        CONSTRAINT [PK_StockTransfers] PRIMARY KEY ([StockTransferId]),
        CONSTRAINT [CK_StockTransfers_DifferentBranches] CHECK ([FromBranchId] <> [ToBranchId]),
        CONSTRAINT [FK_StockTransfers_Branches_FromBranchId] FOREIGN KEY ([FromBranchId]) REFERENCES [Branches] ([BranchId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_StockTransfers_Branches_ToBranchId] FOREIGN KEY ([ToBranchId]) REFERENCES [Branches] ([BranchId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE TABLE [StockTransferItems] (
        [StockTransferItemId] int NOT NULL IDENTITY,
        [StockTransferId] int NOT NULL,
        [ProductId] int NOT NULL,
        [Quantity] int NOT NULL,
        CONSTRAINT [PK_StockTransferItems] PRIMARY KEY ([StockTransferItemId]),
        CONSTRAINT [CK_StockTransferItems_Quantity_Positive] CHECK ([Quantity] > 0),
        CONSTRAINT [FK_StockTransferItems_Products_ProductId] FOREIGN KEY ([ProductId]) REFERENCES [Products] ([ProductId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_StockTransferItems_StockTransfers_StockTransferId] FOREIGN KEY ([StockTransferId]) REFERENCES [StockTransfers] ([StockTransferId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE INDEX [IX_StockMovements_BranchId] ON [StockMovements] ([BranchId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE INDEX [IX_Orders_BranchId] ON [Orders] ([BranchId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Branches_BranchCode] ON [Branches] ([BranchCode]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE UNIQUE INDEX [IX_BranchInventories_BranchId_ProductId_Bucket] ON [BranchInventories] ([BranchId], [ProductId], [Bucket]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE INDEX [IX_BranchInventories_ProductId_Bucket] ON [BranchInventories] ([ProductId], [Bucket]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE INDEX [IX_StockTransferItems_ProductId] ON [StockTransferItems] ([ProductId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE UNIQUE INDEX [IX_StockTransferItems_StockTransferId_ProductId] ON [StockTransferItems] ([StockTransferId], [ProductId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_StockTransfers_ClientRequestId] ON [StockTransfers] ([ClientRequestId]) WHERE [ClientRequestId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE INDEX [IX_StockTransfers_CreatedAt] ON [StockTransfers] ([CreatedAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE INDEX [IX_StockTransfers_FromBranchId] ON [StockTransfers] ([FromBranchId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    CREATE INDEX [IX_StockTransfers_ToBranchId] ON [StockTransfers] ([ToBranchId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Branches_BranchId] FOREIGN KEY ([BranchId]) REFERENCES [Branches] ([BranchId]) ON DELETE NO ACTION;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    ALTER TABLE [StockMovements] ADD CONSTRAINT [FK_StockMovements_Branches_BranchId] FOREIGN KEY ([BranchId]) REFERENCES [Branches] ([BranchId]) ON DELETE NO ACTION;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN

    EXEC(N'SET IDENTITY_INSERT dbo.Branches ON;
    INSERT INTO dbo.Branches (BranchId, BranchCode, BranchName, Address, IsActive, CreatedAt, UpdatedAt, UpdatedByName)
    VALUES (1, N''MAIN'', N''Main Branch'', NULL, 1, SYSUTCDATETIME(), SYSUTCDATETIME(), N''Phase 8C migration'');
    SET IDENTITY_INSERT dbo.Branches OFF;');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN

    INSERT INTO dbo.BranchInventories (BranchId, ProductId, Bucket, Quantity, UpdatedAt)
    SELECT 1, i.ProductId, N'Available', i.QuantityOnHand, SYSUTCDATETIME()
    FROM dbo.Inventories i;

    IF (SELECT ISNULL(SUM(QuantityOnHand), 0) FROM dbo.Inventories)
       <> (SELECT ISNULL(SUM(Quantity), 0) FROM dbo.BranchInventories WHERE Bucket = N'Available')
        THROW 51085, 'Phase8C verification failed: company stock total differs from branch stock total.', 1;

    IF EXISTS (
        SELECT 1 FROM dbo.Inventories i
        LEFT JOIN dbo.BranchInventories b ON b.ProductId = i.ProductId AND b.BranchId = 1 AND b.Bucket = N'Available'
        WHERE b.Quantity IS NULL OR b.Quantity <> i.QuantityOnHand)
        THROW 51085, 'Phase8C verification failed: MAIN branch stock differs from Inventories for at least one product.', 1;

    IF EXISTS (
        SELECT 1 FROM dbo.BranchInventories b
        LEFT JOIN (SELECT ISNULL(BranchId, 1) AS BranchId, ProductId, Bucket, SUM(QuantityChange) AS Total
                   FROM dbo.StockMovements GROUP BY ISNULL(BranchId, 1), ProductId, Bucket) m
               ON m.BranchId = b.BranchId AND m.ProductId = b.ProductId AND m.Bucket = b.Bucket
        WHERE b.Quantity <> ISNULL(m.Total, 0))
        THROW 51085, 'Phase8C verification failed: branch stock does not reconcile with the movement ledger.', 1;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261127062930_Phase8C_BranchesAndTransfers', N'10.0.15');
END;

COMMIT;
GO

