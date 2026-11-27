BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    DROP TABLE [OrderItemReturnBalances];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    DROP TABLE [OrderStatusHistory];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    DROP TABLE [ReturnDispositions];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    DROP TABLE [ReturnInspections];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    DROP TABLE [SalesReturnItems];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    DROP TABLE [SalesReturns];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections';
END;

COMMIT;
GO

