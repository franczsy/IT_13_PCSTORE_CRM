BEGIN TRANSACTION;
IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit'
)
BEGIN

    DELETE FROM dbo.AspNetRoles WHERE Id IN (
        N'8a000000-0000-0000-0000-000000000001', N'8a000000-0000-0000-0000-000000000002',
        N'8a000000-0000-0000-0000-000000000003', N'8a000000-0000-0000-0000-000000000004');
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit'
)
BEGIN
    DROP TABLE [CompanyUsers];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit'
)
BEGIN
    DROP TABLE [PlatformAuditLogs];
END;

IF EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit'
)
BEGIN
    DELETE FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit';
END;

COMMIT;
GO

