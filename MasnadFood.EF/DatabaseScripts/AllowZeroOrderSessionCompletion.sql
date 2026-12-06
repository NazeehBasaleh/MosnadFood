BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205221326_AllowZeroOrderSessionCompletion'
)
BEGIN
    ALTER TABLE [DailySessions] DROP CONSTRAINT [CK_DailySessions_ExportedStatusMetadata];
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205221326_AllowZeroOrderSessionCompletion'
)
BEGIN
    EXEC(N'ALTER TABLE [DailySessions] ADD CONSTRAINT [CK_DailySessions_ExportedStatusMetadata] CHECK ([Status] NOT IN (4, 5) OR ([Status] = 4 AND [ExportedAtUtc] IS NOT NULL AND [ExportedByUserId] IS NOT NULL) OR ([Status] = 5 AND (([ExportedAtUtc] IS NOT NULL AND [ExportedByUserId] IS NOT NULL) OR ([ExportedAtUtc] IS NULL AND [ExportedByUserId] IS NULL AND [DeliveryFee] IS NOT NULL AND [DeliveryFee] = 0))))');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205221326_AllowZeroOrderSessionCompletion'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261205221326_AllowZeroOrderSessionCompletion', N'10.0.15');
END;

COMMIT;
GO

