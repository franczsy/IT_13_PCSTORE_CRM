BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN

    SET XACT_ABORT ON;
    IF EXISTS (SELECT 1 FROM dbo.Inventories GROUP BY ProductId HAVING COUNT(*) > 1)
        THROW 51081, 'Phase8B pre-flight: duplicate Inventories rows per ProductId exist. Resolve manually before migrating.', 1;
    IF EXISTS (SELECT 1 FROM dbo.Inventories WHERE QuantityOnHand < 0)
        THROW 51081, 'Phase8B pre-flight: negative QuantityOnHand exists. Resolve manually before migrating.', 1;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    DROP INDEX [IX_Inventories_ProductId] ON [Inventories];
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    ALTER TABLE [Orders] ADD [ClientRequestId] uniqueidentifier NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    CREATE TABLE [StockMovements] (
        [StockMovementId] bigint NOT NULL IDENTITY,
        [OccurredAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [ProductId] int NOT NULL,
        [BranchId] int NULL,
        [Bucket] nvarchar(30) NOT NULL,
        [MovementType] nvarchar(40) NOT NULL,
        [QuantityChange] decimal(18,2) NOT NULL,
        [QuantityBefore] decimal(18,2) NOT NULL,
        [QuantityAfter] decimal(18,2) NOT NULL,
        [MovementGroupId] uniqueidentifier NOT NULL,
        [SourceType] nvarchar(40) NULL,
        [SourceId] int NULL,
        [OrderId] int NULL,
        [PerformedByUserId] nvarchar(450) NULL,
        [PerformedByName] nvarchar(256) NULL,
        [Reason] nvarchar(500) NULL,
        CONSTRAINT [PK_StockMovements] PRIMARY KEY ([StockMovementId]),
        CONSTRAINT [CK_StockMovements_Balance] CHECK ([QuantityAfter] = [QuantityBefore] + [QuantityChange]),
        CONSTRAINT [CK_StockMovements_NonNegative] CHECK ([QuantityBefore] >= 0 AND [QuantityAfter] >= 0),
        CONSTRAINT [CK_StockMovements_QuantityChange_NonZero] CHECK ([QuantityChange] <> 0),
        CONSTRAINT [FK_StockMovements_Orders_OrderId] FOREIGN KEY ([OrderId]) REFERENCES [Orders] ([OrderId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_StockMovements_Products_ProductId] FOREIGN KEY ([ProductId]) REFERENCES [Products] ([ProductId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_Orders_ClientRequestId] ON [Orders] ([ClientRequestId]) WHERE [ClientRequestId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Inventories_ProductId] ON [Inventories] ([ProductId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    EXEC(N'ALTER TABLE [Inventories] ADD CONSTRAINT [CK_Inventories_QuantityOnHand_NonNegative] CHECK ([QuantityOnHand] >= 0)');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    CREATE INDEX [IX_StockMovements_MovementGroupId] ON [StockMovements] ([MovementGroupId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    CREATE INDEX [IX_StockMovements_OrderId] ON [StockMovements] ([OrderId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    CREATE INDEX [IX_StockMovements_ProductId_OccurredAt] ON [StockMovements] ([ProductId], [OccurredAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UX_StockMovements_Source] ON [StockMovements] ([SourceType], [SourceId], [MovementType], [Bucket]) WHERE [SourceId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN

    EXEC(N'CREATE TRIGGER dbo.TR_StockMovements_AppendOnly
    ON dbo.StockMovements
    INSTEAD OF UPDATE, DELETE
    AS
    BEGIN
        SET NOCOUNT ON;
        THROW 51082, ''StockMovements is append-only; record a correcting movement instead.'', 1;
    END;');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN

    DECLARE @group uniqueidentifier = NEWID();
    INSERT INTO dbo.StockMovements
        (OccurredAt, ProductId, BranchId, Bucket, MovementType, QuantityChange, QuantityBefore, QuantityAfter,
         MovementGroupId, SourceType, SourceId, OrderId, PerformedByUserId, PerformedByName, Reason)
    SELECT SYSUTCDATETIME(), i.ProductId, NULL, N'Available', N'OpeningBalance', i.QuantityOnHand, 0, i.QuantityOnHand,
           @group, N'Migration', i.InventoryId, NULL, NULL, N'Phase 8B migration',
           N'Opening balance from existing Inventories.QuantityOnHand'
    FROM dbo.Inventories i
    WHERE i.QuantityOnHand > 0;

    IF EXISTS (
        SELECT 1
        FROM dbo.Inventories i
        LEFT JOIN (SELECT ProductId, SUM(QuantityChange) AS Total
                   FROM dbo.StockMovements WHERE Bucket = N'Available' GROUP BY ProductId) m ON m.ProductId = i.ProductId
        WHERE i.QuantityOnHand <> ISNULL(m.Total, 0))
        THROW 51083, 'Phase8B verification failed: opening balances do not match Inventories.QuantityOnHand.', 1;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity', N'10.0.15');
END;

COMMIT;
GO

