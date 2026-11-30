BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    DROP TABLE [BusinessSettings];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    DROP TABLE [CustomerAssignments];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    DROP TABLE [FollowUps];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    DROP TABLE [Leads];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    DROP TABLE [Promotions];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows';
END;

COMMIT;
GO

