BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    DROP TABLE [StockMovements];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    DROP INDEX [IX_Orders_ClientRequestId] ON [Orders];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    DROP INDEX [IX_Inventories_ProductId] ON [Inventories];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    ALTER TABLE [Inventories] DROP CONSTRAINT [CK_Inventories_QuantityOnHand_NonNegative];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Orders]') AND [c].[name] = N'ClientRequestId');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [Orders] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [Orders] DROP COLUMN [ClientRequestId];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    CREATE INDEX [IX_Inventories_ProductId] ON [Inventories] ([ProductId]);
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127060237_Phase8B_StockMovementsAndSaleIntegrity';
END;

COMMIT;
GO

