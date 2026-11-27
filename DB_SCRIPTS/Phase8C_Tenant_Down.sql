BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    ALTER TABLE [Orders] DROP CONSTRAINT [FK_Orders_Branches_BranchId];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    ALTER TABLE [StockMovements] DROP CONSTRAINT [FK_StockMovements_Branches_BranchId];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    DROP TABLE [BranchInventories];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    DROP TABLE [StockTransferItems];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    DROP TABLE [StockTransfers];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    DROP TABLE [Branches];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    DROP INDEX [IX_StockMovements_BranchId] ON [StockMovements];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    DROP INDEX [IX_Orders_BranchId] ON [Orders];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Orders]') AND [c].[name] = N'BranchId');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [Orders] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [Orders] DROP COLUMN [BranchId];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127062930_Phase8C_BranchesAndTransfers';
END;

COMMIT;
GO

