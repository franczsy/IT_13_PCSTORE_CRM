BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit'
)
BEGIN
    CREATE TABLE [CompanyUsers] (
        [CompanyUserId] int NOT NULL IDENTITY,
        [UserId] nvarchar(450) NOT NULL,
        [CompanyId] int NOT NULL,
        [DisplayName] nvarchar(150) NOT NULL,
        [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [CreatedByUserId] nvarchar(450) NULL,
        [DeactivatedAt] datetime2 NULL,
        [DeactivatedByUserId] nvarchar(450) NULL,
        [RowVersion] rowversion NOT NULL,
        CONSTRAINT [PK_CompanyUsers] PRIMARY KEY ([CompanyUserId]),
        CONSTRAINT [FK_CompanyUsers_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_CompanyUsers_Companies_CompanyId] FOREIGN KEY ([CompanyId]) REFERENCES [Companies] ([CompanyId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit'
)
BEGIN
    CREATE TABLE [PlatformAuditLogs] (
        [PlatformAuditLogId] bigint NOT NULL IDENTITY,
        [OccurredAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [ActorUserId] nvarchar(450) NULL,
        [ActorEmail] nvarchar(256) NULL,
        [Action] nvarchar(100) NOT NULL,
        [TargetType] nvarchar(100) NULL,
        [TargetId] nvarchar(100) NULL,
        [CompanyId] int NULL,
        [Succeeded] bit NOT NULL,
        [DetailsJson] nvarchar(max) NULL,
        [IpAddress] nvarchar(64) NULL,
        CONSTRAINT [PK_PlatformAuditLogs] PRIMARY KEY ([PlatformAuditLogId])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit'
)
BEGIN
    CREATE INDEX [IX_CompanyUsers_CompanyId] ON [CompanyUsers] ([CompanyId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit'
)
BEGIN
    CREATE UNIQUE INDEX [IX_CompanyUsers_UserId] ON [CompanyUsers] ([UserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit'
)
BEGIN
    CREATE INDEX [IX_PlatformAuditLogs_CompanyId_OccurredAt] ON [PlatformAuditLogs] ([CompanyId], [OccurredAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit'
)
BEGIN
    CREATE INDEX [IX_PlatformAuditLogs_OccurredAt] ON [PlatformAuditLogs] ([OccurredAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit'
)
BEGIN

    EXEC(N'CREATE TRIGGER dbo.TR_PlatformAuditLogs_AppendOnly
    ON dbo.PlatformAuditLogs
    INSTEAD OF UPDATE, DELETE
    AS
    BEGIN
        SET NOCOUNT ON;
        THROW 51080, ''PlatformAuditLogs is append-only; UPDATE and DELETE are not permitted.'', 1;
    END;');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit'
)
BEGIN

    INSERT INTO dbo.AspNetRoles (Id, Name, NormalizedName, ConcurrencyStamp)
    SELECT v.Id, v.Name, UPPER(v.Name), CONVERT(nvarchar(36), NEWID())
    FROM (VALUES
        (N'8a000000-0000-0000-0000-000000000001', N'SuperAdmin'),
        (N'8a000000-0000-0000-0000-000000000002', N'Admin'),
        (N'8a000000-0000-0000-0000-000000000003', N'Manager'),
        (N'8a000000-0000-0000-0000-000000000004', N'Staff')
    ) AS v(Id, Name)
    WHERE NOT EXISTS (SELECT 1 FROM dbo.AspNetRoles r WHERE r.NormalizedName = UPPER(v.Name));
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127054254_Phase8A_TenantMembershipAndAudit'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261127054254_Phase8A_TenantMembershipAndAudit', N'10.0.15');
END;

COMMIT;
GO

