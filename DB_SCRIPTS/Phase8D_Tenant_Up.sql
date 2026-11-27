BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE TABLE [OrderItemReturnBalances] (
        [OrderItemId] int NOT NULL,
        [EligibleQuantity] int NOT NULL,
        [ReturnedQuantity] int NOT NULL,
        CONSTRAINT [PK_OrderItemReturnBalances] PRIMARY KEY ([OrderItemId]),
        CONSTRAINT [CK_OrderItemReturnBalances_Range] CHECK ([EligibleQuantity] >= 0 AND [ReturnedQuantity] >= 0 AND [ReturnedQuantity] <= [EligibleQuantity]),
        CONSTRAINT [FK_OrderItemReturnBalances_OrderItems_OrderItemId] FOREIGN KEY ([OrderItemId]) REFERENCES [OrderItems] ([OrderItemId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE TABLE [OrderStatusHistory] (
        [OrderStatusHistoryId] bigint NOT NULL IDENTITY,
        [OrderId] int NOT NULL,
        [FromStatus] nvarchar(30) NOT NULL,
        [ToStatus] nvarchar(30) NOT NULL,
        [Reason] nvarchar(500) NULL,
        [StockEffect] nvarchar(500) NULL,
        [ChangedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [ChangedByUserId] nvarchar(450) NULL,
        [ChangedByName] nvarchar(256) NULL,
        CONSTRAINT [PK_OrderStatusHistory] PRIMARY KEY ([OrderStatusHistoryId]),
        CONSTRAINT [FK_OrderStatusHistory_Orders_OrderId] FOREIGN KEY ([OrderId]) REFERENCES [Orders] ([OrderId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE TABLE [SalesReturns] (
        [SalesReturnId] int NOT NULL IDENTITY,
        [ReturnNumber] AS CONCAT('RET-', RIGHT(CONCAT('000000', [SalesReturnId]), 6)) PERSISTED,
        [OrderId] int NOT NULL,
        [ReturnType] nvarchar(30) NOT NULL,
        [Status] nvarchar(30) NOT NULL,
        [Reason] nvarchar(500) NOT NULL,
        [SellingBranchId] int NOT NULL,
        [ReceivingBranchId] int NULL,
        [ClientRequestId] uniqueidentifier NULL,
        [RequestedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [RequestedByUserId] nvarchar(450) NULL,
        [RequestedByName] nvarchar(256) NULL,
        [ReceivedAt] datetime2 NULL,
        [ReceivedByUserId] nvarchar(450) NULL,
        [ReceivedByName] nvarchar(256) NULL,
        [CompletedAt] datetime2 NULL,
        [CancelledAt] datetime2 NULL,
        [CancelledByName] nvarchar(256) NULL,
        CONSTRAINT [PK_SalesReturns] PRIMARY KEY ([SalesReturnId]),
        CONSTRAINT [CK_SalesReturns_Status] CHECK ([Status] IN ('AwaitingReceipt','Received','Inspected','Completed','Cancelled')),
        CONSTRAINT [CK_SalesReturns_Type] CHECK ([ReturnType] IN ('CustomerReturn','DeliveryRejection')),
        CONSTRAINT [FK_SalesReturns_Branches_ReceivingBranchId] FOREIGN KEY ([ReceivingBranchId]) REFERENCES [Branches] ([BranchId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_SalesReturns_Branches_SellingBranchId] FOREIGN KEY ([SellingBranchId]) REFERENCES [Branches] ([BranchId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_SalesReturns_Orders_OrderId] FOREIGN KEY ([OrderId]) REFERENCES [Orders] ([OrderId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE TABLE [SalesReturnItems] (
        [SalesReturnItemId] int NOT NULL IDENTITY,
        [SalesReturnId] int NOT NULL,
        [OrderItemId] int NOT NULL,
        [ProductId] int NOT NULL,
        [Quantity] int NOT NULL,
        [UnitPriceSnapshot] decimal(18,2) NOT NULL,
        [InspectedAt] datetime2 NULL,
        CONSTRAINT [PK_SalesReturnItems] PRIMARY KEY ([SalesReturnItemId]),
        CONSTRAINT [CK_SalesReturnItems_Quantity_Positive] CHECK ([Quantity] > 0),
        CONSTRAINT [FK_SalesReturnItems_OrderItems_OrderItemId] FOREIGN KEY ([OrderItemId]) REFERENCES [OrderItems] ([OrderItemId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_SalesReturnItems_Products_ProductId] FOREIGN KEY ([ProductId]) REFERENCES [Products] ([ProductId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_SalesReturnItems_SalesReturns_SalesReturnId] FOREIGN KEY ([SalesReturnId]) REFERENCES [SalesReturns] ([SalesReturnId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE TABLE [ReturnInspections] (
        [ReturnInspectionId] int NOT NULL IDENTITY,
        [SalesReturnItemId] int NOT NULL,
        [ProductId] int NOT NULL,
        [BranchId] int NOT NULL,
        [Quantity] int NOT NULL,
        [Condition] nvarchar(20) NOT NULL,
        [Notes] nvarchar(500) NULL,
        [Disposition] nvarchar(30) NOT NULL,
        [InspectedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [InspectedByUserId] nvarchar(450) NULL,
        [InspectedByName] nvarchar(256) NULL,
        [DecidedAt] datetime2 NULL,
        [DecidedByName] nvarchar(256) NULL,
        CONSTRAINT [PK_ReturnInspections] PRIMARY KEY ([ReturnInspectionId]),
        CONSTRAINT [CK_ReturnInspections_Condition] CHECK ([Condition] IN ('Resellable','Defective')),
        CONSTRAINT [CK_ReturnInspections_Disposition] CHECK ([Disposition] IN ('AwaitingDecision','Restocked','Quarantined','SupplierReturned','Repaired','WrittenOff')),
        CONSTRAINT [CK_ReturnInspections_Quantity_Positive] CHECK ([Quantity] > 0),
        CONSTRAINT [CK_ReturnInspections_RestockResellable] CHECK ([Disposition] <> 'Restocked' OR [Condition] = 'Resellable'),
        CONSTRAINT [FK_ReturnInspections_Branches_BranchId] FOREIGN KEY ([BranchId]) REFERENCES [Branches] ([BranchId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_ReturnInspections_Products_ProductId] FOREIGN KEY ([ProductId]) REFERENCES [Products] ([ProductId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_ReturnInspections_SalesReturnItems_SalesReturnItemId] FOREIGN KEY ([SalesReturnItemId]) REFERENCES [SalesReturnItems] ([SalesReturnItemId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE TABLE [ReturnDispositions] (
        [ReturnDispositionId] bigint NOT NULL IDENTITY,
        [ReturnInspectionId] int NOT NULL,
        [Action] nvarchar(30) NOT NULL,
        [FromDisposition] nvarchar(30) NOT NULL,
        [ToDisposition] nvarchar(30) NOT NULL,
        [Quantity] int NOT NULL,
        [Reason] nvarchar(500) NULL,
        [SupplierId] int NULL,
        [Reference] nvarchar(100) NULL,
        [DecidedAt] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [DecidedByUserId] nvarchar(450) NULL,
        [DecidedByName] nvarchar(256) NULL,
        CONSTRAINT [PK_ReturnDispositions] PRIMARY KEY ([ReturnDispositionId]),
        CONSTRAINT [FK_ReturnDispositions_ReturnInspections_ReturnInspectionId] FOREIGN KEY ([ReturnInspectionId]) REFERENCES [ReturnInspections] ([ReturnInspectionId]) ON DELETE NO ACTION,
        CONSTRAINT [FK_ReturnDispositions_Suppliers_SupplierId] FOREIGN KEY ([SupplierId]) REFERENCES [Suppliers] ([SupplierId]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE INDEX [IX_OrderStatusHistory_OrderId] ON [OrderStatusHistory] ([OrderId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE INDEX [IX_ReturnDispositions_ReturnInspectionId] ON [ReturnDispositions] ([ReturnInspectionId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE INDEX [IX_ReturnDispositions_SupplierId] ON [ReturnDispositions] ([SupplierId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE INDEX [IX_ReturnInspections_BranchId] ON [ReturnInspections] ([BranchId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE INDEX [IX_ReturnInspections_Disposition] ON [ReturnInspections] ([Disposition]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE INDEX [IX_ReturnInspections_ProductId] ON [ReturnInspections] ([ProductId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE INDEX [IX_ReturnInspections_SalesReturnItemId] ON [ReturnInspections] ([SalesReturnItemId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE INDEX [IX_SalesReturnItems_OrderItemId] ON [SalesReturnItems] ([OrderItemId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE INDEX [IX_SalesReturnItems_ProductId] ON [SalesReturnItems] ([ProductId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE UNIQUE INDEX [IX_SalesReturnItems_SalesReturnId_OrderItemId] ON [SalesReturnItems] ([SalesReturnId], [OrderItemId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [IX_SalesReturns_ClientRequestId] ON [SalesReturns] ([ClientRequestId]) WHERE [ClientRequestId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE INDEX [IX_SalesReturns_OrderId] ON [SalesReturns] ([OrderId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE INDEX [IX_SalesReturns_ReceivingBranchId] ON [SalesReturns] ([ReceivingBranchId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE INDEX [IX_SalesReturns_SellingBranchId] ON [SalesReturns] ([SellingBranchId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    CREATE INDEX [IX_SalesReturns_Status] ON [SalesReturns] ([Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN

    EXEC(N'CREATE TRIGGER dbo.TR_ReturnDispositions_AppendOnly ON dbo.ReturnDispositions INSTEAD OF UPDATE, DELETE AS
    BEGIN SET NOCOUNT ON; THROW 51090, ''ReturnDispositions is append-only.'', 1; END;');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN

    EXEC(N'CREATE TRIGGER dbo.TR_OrderStatusHistory_AppendOnly ON dbo.OrderStatusHistory INSTEAD OF UPDATE, DELETE AS
    BEGIN SET NOCOUNT ON; THROW 51091, ''OrderStatusHistory is append-only.'', 1; END;');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261127104238_Phase8D_ReturnsAndRejections'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261127104238_Phase8D_ReturnsAndRejections', N'10.0.15');
END;

COMMIT;
GO

