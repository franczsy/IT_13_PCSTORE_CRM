BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261130053153_Phase10_ComplaintReviewAndRatings'
)
BEGIN
    ALTER TABLE [Inquiries] DROP CONSTRAINT [CK_Inquiries_Rating];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261130053153_Phase10_ComplaintReviewAndRatings'
)
BEGIN
    DECLARE @var nvarchar(max);
    SELECT @var = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Inquiries]') AND [c].[name] = N'Rating');
    IF @var IS NOT NULL EXEC(N'ALTER TABLE [Inquiries] DROP CONSTRAINT ' + @var + ';');
    ALTER TABLE [Inquiries] DROP COLUMN [Rating];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261130053153_Phase10_ComplaintReviewAndRatings'
)
BEGIN
    DECLARE @var1 nvarchar(max);
    SELECT @var1 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Complaints]') AND [c].[name] = N'UpdatedAt');
    IF @var1 IS NOT NULL EXEC(N'ALTER TABLE [Complaints] DROP CONSTRAINT ' + @var1 + ';');
    ALTER TABLE [Complaints] DROP COLUMN [UpdatedAt];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261130053153_Phase10_ComplaintReviewAndRatings'
)
BEGIN
    DECLARE @var2 nvarchar(max);
    SELECT @var2 = QUOTENAME([d].[name])
    FROM [sys].[default_constraints] [d]
    INNER JOIN [sys].[columns] [c] ON [d].[parent_column_id] = [c].[column_id] AND [d].[parent_object_id] = [c].[object_id]
    WHERE ([d].[parent_object_id] = OBJECT_ID(N'[Complaints]') AND [c].[name] = N'UpdatedByName');
    IF @var2 IS NOT NULL EXEC(N'ALTER TABLE [Complaints] DROP CONSTRAINT ' + @var2 + ';');
    ALTER TABLE [Complaints] DROP COLUMN [UpdatedByName];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261130053153_Phase10_ComplaintReviewAndRatings'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261130053153_Phase10_ComplaintReviewAndRatings';
END;

COMMIT;
GO

