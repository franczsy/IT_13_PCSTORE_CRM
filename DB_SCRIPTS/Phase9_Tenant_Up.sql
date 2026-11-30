BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    CREATE TABLE [BusinessSettings] (
        [SettingKey] nvarchar(100) NOT NULL,
        [SettingValue] nvarchar(2000) NOT NULL,
        [UpdatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [UpdatedByUserId] nvarchar(450) NULL,
        [UpdatedByName] nvarchar(256) NULL,
        CONSTRAINT [PK_BusinessSettings] PRIMARY KEY ([SettingKey])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    CREATE TABLE [CustomerAssignments] (
        [CustomerAssignmentId] int NOT NULL IDENTITY,
        [CustomerId] int NOT NULL,
        [UserId] nvarchar(450) NOT NULL,
        [UserName] nvarchar(256) NOT NULL,
        [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
        [Source] nvarchar(30) NOT NULL,
        [AssignedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [AssignedByUserId] nvarchar(450) NULL,
        [AssignedByName] nvarchar(256) NULL,
        [RevokedAt] datetime2 NULL,
        [RevokedByName] nvarchar(256) NULL,
        CONSTRAINT [PK_CustomerAssignments] PRIMARY KEY ([CustomerAssignmentId]),
        CONSTRAINT [CK_CustomerAssignments_Source] CHECK ([Source] IN ('Manual','CreatedByStaff')),
        CONSTRAINT [FK_CustomerAssignments_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([CustomerId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    CREATE TABLE [Leads] (
        [LeadId] int NOT NULL IDENTITY,
        [CustomerId] int NULL,
        [ContactName] nvarchar(150) NOT NULL,
        [EmailAddress] nvarchar(150) NULL,
        [PhoneNumber] nvarchar(50) NULL,
        [Source] nvarchar(50) NOT NULL,
        [Interest] nvarchar(300) NOT NULL,
        [Stage] nvarchar(20) NOT NULL,
        [EstimatedValue] decimal(18,2) NULL,
        [Notes] nvarchar(1000) NULL,
        [AssignedToUserId] nvarchar(450) NULL,
        [AssignedToName] nvarchar(256) NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [CreatedByUserId] nvarchar(450) NULL,
        [CreatedByName] nvarchar(256) NULL,
        [UpdatedAt] datetime2 NULL,
        [UpdatedByUserId] nvarchar(450) NULL,
        [UpdatedByName] nvarchar(256) NULL,
        [ClosedAt] datetime2 NULL,
        CONSTRAINT [PK_Leads] PRIMARY KEY ([LeadId]),
        CONSTRAINT [CK_Leads_EstimatedValue] CHECK ([EstimatedValue] IS NULL OR [EstimatedValue] >= 0),
        CONSTRAINT [CK_Leads_Stage] CHECK ([Stage] IN ('New','Contacted','Qualified','Proposal','Won','Lost')),
        CONSTRAINT [FK_Leads_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([CustomerId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    CREATE TABLE [Promotions] (
        [PromotionId] int NOT NULL IDENTITY,
        [PromotionCode] nvarchar(30) NOT NULL,
        [Name] nvarchar(150) NOT NULL,
        [PromotionType] nvarchar(40) NOT NULL,
        [Description] nvarchar(1000) NULL,
        [DiscountPercent] decimal(5,2) NULL,
        [DiscountAmount] decimal(18,2) NULL,
        [StartDate] date NOT NULL,
        [EndDate] date NOT NULL,
        [Status] nvarchar(20) NOT NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [CreatedByUserId] nvarchar(450) NULL,
        [CreatedByName] nvarchar(256) NULL,
        [UpdatedAt] datetime2 NULL,
        [UpdatedByName] nvarchar(256) NULL,
        CONSTRAINT [PK_Promotions] PRIMARY KEY ([PromotionId]),
        CONSTRAINT [CK_Promotions_Dates] CHECK ([EndDate] >= [StartDate]),
        CONSTRAINT [CK_Promotions_Discount] CHECK (([DiscountPercent] IS NULL OR ([DiscountPercent] > 0 AND [DiscountPercent] <= 100)) AND ([DiscountAmount] IS NULL OR [DiscountAmount] >= 0)),
        CONSTRAINT [CK_Promotions_Status] CHECK ([Status] IN ('Draft','Active','Paused','Ended')),
        CONSTRAINT [CK_Promotions_Type] CHECK ([PromotionType] IN ('PcBundle','FreeCheckupRepeatClient','StudentDiscount','SeasonalSale'))
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    CREATE TABLE [FollowUps] (
        [FollowUpId] int NOT NULL IDENTITY,
        [LeadId] int NULL,
        [CustomerId] int NULL,
        [PromotionId] int NULL,
        [FollowUpType] nvarchar(20) NOT NULL,
        [Subject] nvarchar(200) NOT NULL,
        [Notes] nvarchar(1000) NULL,
        [DueAt] datetime2 NOT NULL,
        [Status] nvarchar(20) NOT NULL,
        [Outcome] nvarchar(500) NULL,
        [AssignedToUserId] nvarchar(450) NOT NULL,
        [AssignedToName] nvarchar(256) NOT NULL,
        [CreatedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [CreatedByUserId] nvarchar(450) NULL,
        [CreatedByName] nvarchar(256) NULL,
        [CompletedAt] datetime2 NULL,
        [CompletedByUserId] nvarchar(450) NULL,
        [CompletedByName] nvarchar(256) NULL,
        CONSTRAINT [PK_FollowUps] PRIMARY KEY ([FollowUpId]),
        CONSTRAINT [CK_FollowUps_Status] CHECK ([Status] IN ('Open','Completed','Cancelled')),
        CONSTRAINT [CK_FollowUps_Type] CHECK ([FollowUpType] IN ('General','Retention')),
        CONSTRAINT [FK_FollowUps_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers] ([CustomerId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_FollowUps_Leads_LeadId] FOREIGN KEY ([LeadId]) REFERENCES [Leads] ([LeadId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_FollowUps_Promotions_PromotionId] FOREIGN KEY ([PromotionId]) REFERENCES [Promotions] ([PromotionId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    CREATE INDEX [IX_CustomerAssignments_UserId_IsActive] ON [CustomerAssignments] ([UserId], [IsActive]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UX_CustomerAssignments_Active] ON [CustomerAssignments] ([CustomerId], [UserId]) WHERE [IsActive] = 1');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    CREATE INDEX [IX_FollowUps_AssignedToUserId_Status_DueAt] ON [FollowUps] ([AssignedToUserId], [Status], [DueAt]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    CREATE INDEX [IX_FollowUps_CustomerId] ON [FollowUps] ([CustomerId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    CREATE INDEX [IX_FollowUps_LeadId] ON [FollowUps] ([LeadId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    CREATE INDEX [IX_FollowUps_PromotionId] ON [FollowUps] ([PromotionId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    CREATE INDEX [IX_Leads_AssignedToUserId_Stage] ON [Leads] ([AssignedToUserId], [Stage]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    CREATE INDEX [IX_Leads_CustomerId] ON [Leads] ([CustomerId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    CREATE UNIQUE INDEX [IX_Promotions_PromotionCode] ON [Promotions] ([PromotionCode]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261129061249_Phase9_CrmWorkflows'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261129061249_Phase9_CrmWorkflows', N'10.0.15');
END;

COMMIT;
GO

