BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    CREATE TABLE [SubscriptionPlans] (
        [PlanId] int NOT NULL IDENTITY,
        [PlanCode] nvarchar(30) NOT NULL,
        [PlanName] nvarchar(100) NOT NULL,
        [MonthlyPrice] decimal(18,2) NOT NULL,
        [MaxUsers] int NOT NULL,
        [MaxBranches] int NOT NULL,
        [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_SubscriptionPlans] PRIMARY KEY ([PlanId]),
        CONSTRAINT [CK_SubscriptionPlans_Limits] CHECK ([MonthlyPrice] >= 0 AND [MaxUsers] > 0 AND [MaxBranches] > 0)
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    CREATE TABLE [TermsVersions] (
        [TermsVersionId] int NOT NULL IDENTITY,
        [VersionLabel] nvarchar(30) NOT NULL,
        [Title] nvarchar(200) NOT NULL,
        [Content] nvarchar(max) NOT NULL,
        [Status] nvarchar(20) NOT NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [CreatedByUserId] nvarchar(450) NULL,
        [PublishedAt] datetime2 NULL,
        [PublishedByUserId] nvarchar(450) NULL,
        [RetiredAt] datetime2 NULL,
        CONSTRAINT [PK_TermsVersions] PRIMARY KEY ([TermsVersionId]),
        CONSTRAINT [CK_TermsVersions_Status] CHECK ([Status] IN ('Draft','Published','Retired'))
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    CREATE TABLE [CompanySubscriptions] (
        [CompanySubscriptionId] int NOT NULL IDENTITY,
        [CompanyId] int NOT NULL,
        [PlanId] int NOT NULL,
        [Status] nvarchar(20) NOT NULL,
        [StartDate] date NOT NULL,
        [EndDate] date NULL,
        [Notes] nvarchar(500) NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [CreatedByUserId] nvarchar(450) NULL,
        [SupersededAt] datetime2 NULL,
        CONSTRAINT [PK_CompanySubscriptions] PRIMARY KEY ([CompanySubscriptionId]),
        CONSTRAINT [CK_CompanySubscriptions_Dates] CHECK ([EndDate] IS NULL OR [EndDate] >= [StartDate]),
        CONSTRAINT [CK_CompanySubscriptions_Status] CHECK ([Status] IN ('Trial','Active','PastDue','Cancelled','Expired','Superseded')),
        CONSTRAINT [FK_CompanySubscriptions_Companies_CompanyId] FOREIGN KEY ([CompanyId]) REFERENCES [Companies] ([CompanyId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_CompanySubscriptions_SubscriptionPlans_PlanId] FOREIGN KEY ([PlanId]) REFERENCES [SubscriptionPlans] ([PlanId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    CREATE TABLE [CompanyTermsAcceptances] (
        [CompanyTermsAcceptanceId] int NOT NULL IDENTITY,
        [CompanyId] int NOT NULL,
        [TermsVersionId] int NOT NULL,
        [AcceptedByUserId] nvarchar(450) NOT NULL,
        [AcceptedByName] nvarchar(256) NOT NULL,
        [AcceptedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_CompanyTermsAcceptances] PRIMARY KEY ([CompanyTermsAcceptanceId]),
        CONSTRAINT [FK_CompanyTermsAcceptances_Companies_CompanyId] FOREIGN KEY ([CompanyId]) REFERENCES [Companies] ([CompanyId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_CompanyTermsAcceptances_TermsVersions_TermsVersionId] FOREIGN KEY ([TermsVersionId]) REFERENCES [TermsVersions] ([TermsVersionId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    CREATE INDEX [IX_CompanySubscriptions_CompanyId_CompanySubscriptionId] ON [CompanySubscriptions] ([CompanyId], [CompanySubscriptionId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    CREATE INDEX [IX_CompanySubscriptions_PlanId] ON [CompanySubscriptions] ([PlanId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UX_CompanySubscriptions_Current] ON [CompanySubscriptions] ([CompanyId]) WHERE [Status] IN (''Trial'',''Active'',''PastDue'')');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    CREATE UNIQUE INDEX [IX_CompanyTermsAcceptances_CompanyId_TermsVersionId] ON [CompanyTermsAcceptances] ([CompanyId], [TermsVersionId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    CREATE INDEX [IX_CompanyTermsAcceptances_TermsVersionId] ON [CompanyTermsAcceptances] ([TermsVersionId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    CREATE UNIQUE INDEX [IX_SubscriptionPlans_PlanCode] ON [SubscriptionPlans] ([PlanCode]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    CREATE UNIQUE INDEX [IX_TermsVersions_VersionLabel] ON [TermsVersions] ([VersionLabel]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UX_TermsVersions_Published] ON [TermsVersions] ([Status]) WHERE [Status] = ''Published''');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061251_Phase9_SubscriptionsAndTerms'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261129061251_Phase9_SubscriptionsAndTerms', N'10.0.15');
END;

COMMIT;
GO

