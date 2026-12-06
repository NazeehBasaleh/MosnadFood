BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205213811_AddOrderPayments'
)
BEGIN
    CREATE TABLE [OrderPayments] (
        [Id] int NOT NULL IDENTITY,
        [OperationId] uniqueidentifier NOT NULL,
        [OrderId] int NOT NULL,
        [OrderRevision] int NOT NULL,
        [Amount] decimal(18,2) NOT NULL,
        [TransactionType] int NOT NULL,
        [ReversedPaymentId] int NULL,
        [PerformedByUserId] uniqueidentifier NOT NULL,
        [OccurredAtUtc] datetime2 NOT NULL,
        [Note] nvarchar(500) NULL,
        CONSTRAINT [PK_OrderPayments] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_OrderPayments_Amount_Positive] CHECK ([Amount] > 0),
        CONSTRAINT [CK_OrderPayments_OperationId_NotEmpty] CHECK ([OperationId] <> '00000000-0000-0000-0000-000000000000'),
        CONSTRAINT [CK_OrderPayments_OrderRevision_Positive] CHECK ([OrderRevision] >= 1),
        CONSTRAINT [CK_OrderPayments_ReversalReason_Required] CHECK ([TransactionType] = 1 OR ([Note] IS NOT NULL AND LEN(LTRIM(RTRIM(REPLACE(REPLACE(REPLACE(REPLACE([Note], NCHAR(9), N''), NCHAR(10), N''), NCHAR(13), N''), NCHAR(160), N'')))) > 0)),
        CONSTRAINT [CK_OrderPayments_SelfReference_NotEqual] CHECK ([ReversedPaymentId] IS NULL OR [ReversedPaymentId] <> [Id]),
        CONSTRAINT [CK_OrderPayments_TransactionType_ReversedPayment] CHECK (([TransactionType] = 1 AND [ReversedPaymentId] IS NULL) OR ([TransactionType] = 2 AND [ReversedPaymentId] IS NOT NULL)),
        CONSTRAINT [CK_OrderPayments_TransactionType_Valid] CHECK ([TransactionType] IN (1, 2)),
        CONSTRAINT [FK_OrderPayments_AspNetUsers_PerformedByUserId] FOREIGN KEY ([PerformedByUserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_OrderPayments_OrderPayments_ReversedPaymentId] FOREIGN KEY ([ReversedPaymentId]) REFERENCES [OrderPayments] ([Id]),
        CONSTRAINT [FK_OrderPayments_Orders_OrderId] FOREIGN KEY ([OrderId]) REFERENCES [Orders] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205213811_AddOrderPayments'
)
BEGIN
    CREATE INDEX [IX_OrderPayments_OrderId_OrderRevision_OccurredAtUtc] ON [OrderPayments] ([OrderId], [OrderRevision], [OccurredAtUtc]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205213811_AddOrderPayments'
)
BEGIN
    CREATE INDEX [IX_OrderPayments_PerformedByUserId_OccurredAtUtc] ON [OrderPayments] ([PerformedByUserId], [OccurredAtUtc]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205213811_AddOrderPayments'
)
BEGIN
    CREATE UNIQUE INDEX [UX_OrderPayments_OperationId] ON [OrderPayments] ([OperationId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205213811_AddOrderPayments'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UX_OrderPayments_ReversedPaymentId] ON [OrderPayments] ([ReversedPaymentId]) WHERE [ReversedPaymentId] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205213811_AddOrderPayments'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261205213811_AddOrderPayments', N'10.0.15');
END;

COMMIT;
GO

