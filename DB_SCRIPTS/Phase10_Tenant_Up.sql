BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261130053153_Phase10_ComplaintReviewAndRatings'
)
BEGIN
    ALTER TABLE [Inquiries] ADD [Rating] int NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261130053153_Phase10_ComplaintReviewAndRatings'
)
BEGIN
    ALTER TABLE [Complaints] ADD [UpdatedAt] datetime2 NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261130053153_Phase10_ComplaintReviewAndRatings'
)
BEGIN
    ALTER TABLE [Complaints] ADD [UpdatedByName] nvarchar(256) NULL;
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261130053153_Phase10_ComplaintReviewAndRatings'
)
BEGIN
    EXEC(N'ALTER TABLE [Inquiries] ADD CONSTRAINT [CK_Inquiries_Rating] CHECK ([Rating] IS NULL OR ([Rating] >= 1 AND [Rating] <= 5))');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261130053153_Phase10_ComplaintReviewAndRatings'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261130053153_Phase10_ComplaintReviewAndRatings', N'10.0.15');
END;

COMMIT;
GO

