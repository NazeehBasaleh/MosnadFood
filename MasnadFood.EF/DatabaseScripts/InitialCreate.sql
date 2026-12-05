IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
BEGIN
    CREATE TABLE [__EFMigrationsHistory] (
        [MigrationId] nvarchar(150) NOT NULL,
        [ProductVersion] nvarchar(32) NOT NULL,
        CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
    );
END;
GO

BEGIN TRANSACTION;
IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetRoles] (
        [Id] uniqueidentifier NOT NULL,
        [Name] nvarchar(256) NULL,
        [NormalizedName] nvarchar(256) NULL,
        [ConcurrencyStamp] nvarchar(max) NULL,
        CONSTRAINT [PK_AspNetRoles] PRIMARY KEY ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetUsers] (
        [Id] uniqueidentifier NOT NULL,
        [FullName] nvarchar(200) NOT NULL,
        [Gender] int NOT NULL,
        [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
        [MustChangePassword] bit NOT NULL DEFAULT CAST(1 AS bit),
        [CreatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [UpdatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [UserName] nvarchar(256) NOT NULL,
        [NormalizedUserName] nvarchar(256) NULL,
        [Email] nvarchar(256) NULL,
        [NormalizedEmail] nvarchar(256) NULL,
        [EmailConfirmed] bit NOT NULL,
        [PasswordHash] nvarchar(max) NULL,
        [SecurityStamp] nvarchar(max) NULL,
        [ConcurrencyStamp] nvarchar(max) NULL,
        [PhoneNumber] nvarchar(30) NOT NULL,
        [PhoneNumberConfirmed] bit NOT NULL,
        [TwoFactorEnabled] bit NOT NULL,
        [LockoutEnd] datetimeoffset NULL,
        [LockoutEnabled] bit NOT NULL,
        [AccessFailedCount] int NOT NULL,
        CONSTRAINT [PK_AspNetUsers] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_AspNetUsers_FullName_NotEmpty] CHECK (LEN(LTRIM(RTRIM([FullName]))) > 0),
        CONSTRAINT [CK_AspNetUsers_Gender] CHECK ([Gender] IN (1, 2)),
        CONSTRAINT [CK_AspNetUsers_PhoneNumber_NotEmpty] CHECK ([PhoneNumber] IS NOT NULL AND LEN(LTRIM(RTRIM([PhoneNumber]))) > 0),
        CONSTRAINT [CK_AspNetUsers_UserName_NotEmpty] CHECK ([UserName] IS NOT NULL AND LEN(LTRIM(RTRIM([UserName]))) > 0)
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [FoodCategories] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(150) NOT NULL,
        [IsActive] bit NOT NULL DEFAULT CAST(1 AS bit),
        [CreatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [UpdatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_FoodCategories] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_FoodCategories_Name_NotEmpty] CHECK (LEN(LTRIM(RTRIM([Name]))) > 0)
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [SystemSettings] (
        [Id] int NOT NULL,
        [CompanyName] nvarchar(150) NOT NULL DEFAULT N'Mosnad',
        [RestaurantName] nvarchar(200) NULL,
        [RestaurantPhone] nvarchar(30) NULL,
        [DailyBudget] decimal(18,2) NOT NULL DEFAULT 5000.0,
        [AllowedBudgetExcess] decimal(18,2) NULL,
        [OpeningTime] time(0) NULL,
        [ClosingTime] time(0) NOT NULL DEFAULT '10:50:00',
        [TimeZoneId] nvarchar(100) NOT NULL DEFAULT N'Asia/Aden',
        [CurrencyCode] nvarchar(10) NOT NULL DEFAULT N'YER',
        [UpdatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [RowVersion] rowversion NOT NULL,
        CONSTRAINT [PK_SystemSettings] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_SystemSettings_AllowedBudgetExcess_NonNegative] CHECK ([AllowedBudgetExcess] IS NULL OR [AllowedBudgetExcess] >= 0),
        CONSTRAINT [CK_SystemSettings_CurrencyCode] CHECK ([CurrencyCode] = N'YER'),
        CONSTRAINT [CK_SystemSettings_DailyBudget_Positive] CHECK ([DailyBudget] > 0),
        CONSTRAINT [CK_SystemSettings_OpeningBeforeClosing] CHECK ([OpeningTime] IS NULL OR [OpeningTime] < [ClosingTime]),
        CONSTRAINT [CK_SystemSettings_RestaurantName_NotBlank] CHECK ([RestaurantName] IS NULL OR LEN(LTRIM(RTRIM([RestaurantName]))) > 0),
        CONSTRAINT [CK_SystemSettings_SingleRow] CHECK ([Id] = 1),
        CONSTRAINT [CK_SystemSettings_TimeZoneId] CHECK ([TimeZoneId] = N'Asia/Aden')
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetRoleClaims] (
        [Id] int NOT NULL IDENTITY,
        [RoleId] uniqueidentifier NOT NULL,
        [ClaimType] nvarchar(max) NULL,
        [ClaimValue] nvarchar(max) NULL,
        CONSTRAINT [PK_AspNetRoleClaims] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_AspNetRoleClaims_AspNetRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [AspNetRoles] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetUserClaims] (
        [Id] int NOT NULL IDENTITY,
        [UserId] uniqueidentifier NOT NULL,
        [ClaimType] nvarchar(max) NULL,
        [ClaimValue] nvarchar(max) NULL,
        CONSTRAINT [PK_AspNetUserClaims] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_AspNetUserClaims_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetUserLogins] (
        [LoginProvider] nvarchar(450) NOT NULL,
        [ProviderKey] nvarchar(450) NOT NULL,
        [ProviderDisplayName] nvarchar(max) NULL,
        [UserId] uniqueidentifier NOT NULL,
        CONSTRAINT [PK_AspNetUserLogins] PRIMARY KEY ([LoginProvider], [ProviderKey]),
        CONSTRAINT [FK_AspNetUserLogins_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetUserRoles] (
        [UserId] uniqueidentifier NOT NULL,
        [RoleId] uniqueidentifier NOT NULL,
        CONSTRAINT [PK_AspNetUserRoles] PRIMARY KEY ([UserId], [RoleId]),
        CONSTRAINT [FK_AspNetUserRoles_AspNetRoles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [AspNetRoles] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_AspNetUserRoles_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [AspNetUserTokens] (
        [UserId] uniqueidentifier NOT NULL,
        [LoginProvider] nvarchar(450) NOT NULL,
        [Name] nvarchar(450) NOT NULL,
        [Value] nvarchar(max) NULL,
        CONSTRAINT [PK_AspNetUserTokens] PRIMARY KEY ([UserId], [LoginProvider], [Name]),
        CONSTRAINT [FK_AspNetUserTokens_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE CASCADE
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [AuditLogs] (
        [Id] bigint NOT NULL IDENTITY,
        [ActorUserId] uniqueidentifier NULL,
        [ActorType] int NOT NULL,
        [Action] nvarchar(100) NOT NULL,
        [EntityType] nvarchar(100) NOT NULL,
        [EntityId] nvarchar(64) NOT NULL,
        [OldValuesJson] nvarchar(max) NULL,
        [NewValuesJson] nvarchar(max) NULL,
        [OccurredAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_AuditLogs] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_AuditLogs_Action_NotEmpty] CHECK (LEN(LTRIM(RTRIM([Action]))) > 0),
        CONSTRAINT [CK_AuditLogs_ActorConsistency] CHECK (([ActorType] = 1 AND [ActorUserId] IS NOT NULL) OR ([ActorType] = 2 AND [ActorUserId] IS NULL)),
        CONSTRAINT [CK_AuditLogs_ActorType] CHECK ([ActorType] IN (1, 2)),
        CONSTRAINT [CK_AuditLogs_EntityId_NotEmpty] CHECK (LEN(LTRIM(RTRIM([EntityId]))) > 0),
        CONSTRAINT [CK_AuditLogs_EntityType_NotEmpty] CHECK (LEN(LTRIM(RTRIM([EntityType]))) > 0),
        CONSTRAINT [CK_AuditLogs_NewValuesJson_Valid] CHECK ([NewValuesJson] IS NULL OR ISJSON([NewValuesJson]) = 1),
        CONSTRAINT [CK_AuditLogs_OldValuesJson_Valid] CHECK ([OldValuesJson] IS NULL OR ISJSON([OldValuesJson]) = 1),
        CONSTRAINT [FK_AuditLogs_AspNetUsers_ActorUserId] FOREIGN KEY ([ActorUserId]) REFERENCES [AspNetUsers] ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [DailySessions] (
        [Id] int NOT NULL IDENTITY,
        [BusinessDate] date NOT NULL,
        [Status] int NOT NULL DEFAULT 1,
        [BasicBudget] decimal(18,2) NOT NULL,
        [AllowedBudgetExcess] decimal(18,2) NOT NULL,
        [OpeningTime] time(0) NOT NULL,
        [ClosingTime] time(0) NOT NULL,
        [RestaurantName] nvarchar(200) NOT NULL,
        [DeliveryFee] decimal(18,2) NULL,
        [OpenedAtUtc] datetime2 NULL,
        [ClosedAtUtc] datetime2 NULL,
        [ExportedAtUtc] datetime2 NULL,
        [ExportedByUserId] uniqueidentifier NULL,
        [CompletedAtUtc] datetime2 NULL,
        [CompletedByUserId] uniqueidentifier NULL,
        [CreatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [UpdatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [RowVersion] rowversion NOT NULL,
        CONSTRAINT [PK_DailySessions] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_DailySessions_AllowedBudgetExcess_NonNegative] CHECK ([AllowedBudgetExcess] >= 0),
        CONSTRAINT [CK_DailySessions_BasicBudget_Positive] CHECK ([BasicBudget] > 0),
        CONSTRAINT [CK_DailySessions_CompletedRequiresDeliveryFee] CHECK ([Status] <> 5 OR ([DeliveryFee] IS NOT NULL AND [CompletedAtUtc] IS NOT NULL AND [CompletedByUserId] IS NOT NULL)),
        CONSTRAINT [CK_DailySessions_CompleteMetadataPair] CHECK (([CompletedAtUtc] IS NULL AND [CompletedByUserId] IS NULL) OR ([CompletedAtUtc] IS NOT NULL AND [CompletedByUserId] IS NOT NULL)),
        CONSTRAINT [CK_DailySessions_DeliveryFee_NonNegative] CHECK ([DeliveryFee] IS NULL OR [DeliveryFee] >= 0),
        CONSTRAINT [CK_DailySessions_ExportedStatusMetadata] CHECK ([Status] NOT IN (4, 5) OR ([ExportedAtUtc] IS NOT NULL AND [ExportedByUserId] IS NOT NULL)),
        CONSTRAINT [CK_DailySessions_ExportMetadataPair] CHECK (([ExportedAtUtc] IS NULL AND [ExportedByUserId] IS NULL) OR ([ExportedAtUtc] IS NOT NULL AND [ExportedByUserId] IS NOT NULL)),
        CONSTRAINT [CK_DailySessions_OpenedClosedOrder] CHECK ([OpenedAtUtc] IS NULL OR [ClosedAtUtc] IS NULL OR [ClosedAtUtc] >= [OpenedAtUtc]),
        CONSTRAINT [CK_DailySessions_OpeningBeforeClosing] CHECK ([OpeningTime] < [ClosingTime]),
        CONSTRAINT [CK_DailySessions_RestaurantName_NotEmpty] CHECK (LEN(LTRIM(RTRIM([RestaurantName]))) > 0),
        CONSTRAINT [CK_DailySessions_Status] CHECK ([Status] IN (1, 2, 3, 4, 5)),
        CONSTRAINT [FK_DailySessions_AspNetUsers_CompletedByUserId] FOREIGN KEY ([CompletedByUserId]) REFERENCES [AspNetUsers] ([Id]),
        CONSTRAINT [FK_DailySessions_AspNetUsers_ExportedByUserId] FOREIGN KEY ([ExportedByUserId]) REFERENCES [AspNetUsers] ([Id])
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [FoodItems] (
        [Id] int NOT NULL IDENTITY,
        [FoodCategoryId] int NOT NULL,
        [Name] nvarchar(200) NOT NULL,
        [Unit] nvarchar(50) NOT NULL,
        [Price] decimal(18,2) NOT NULL,
        [IsAvailable] bit NOT NULL DEFAULT CAST(1 AS bit),
        [IsArchived] bit NOT NULL DEFAULT CAST(0 AS bit),
        [CreatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [UpdatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [RowVersion] rowversion NOT NULL,
        CONSTRAINT [PK_FoodItems] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_FoodItems_ArchivedNotAvailable] CHECK ([IsArchived] = 0 OR [IsAvailable] = 0),
        CONSTRAINT [CK_FoodItems_Name_NotEmpty] CHECK (LEN(LTRIM(RTRIM([Name]))) > 0),
        CONSTRAINT [CK_FoodItems_Price_Positive] CHECK ([Price] > 0),
        CONSTRAINT [CK_FoodItems_Unit_NotEmpty] CHECK (LEN(LTRIM(RTRIM([Unit]))) > 0),
        CONSTRAINT [FK_FoodItems_FoodCategories_FoodCategoryId] FOREIGN KEY ([FoodCategoryId]) REFERENCES [FoodCategories] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [DailyParticipants] (
        [Id] int NOT NULL IDENTITY,
        [DailySessionId] int NOT NULL,
        [UserId] uniqueidentifier NOT NULL,
        [EmployeeFullNameSnapshot] nvarchar(200) NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_DailyParticipants] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_DailyParticipants_FullName_NotEmpty] CHECK (LEN(LTRIM(RTRIM([EmployeeFullNameSnapshot]))) > 0),
        CONSTRAINT [FK_DailyParticipants_AspNetUsers_UserId] FOREIGN KEY ([UserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_DailyParticipants_DailySessions_DailySessionId] FOREIGN KEY ([DailySessionId]) REFERENCES [DailySessions] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [Orders] (
        [Id] int NOT NULL IDENTITY,
        [DailyParticipantId] int NOT NULL,
        [Status] int NOT NULL DEFAULT 1,
        [OrderRevision] int NOT NULL DEFAULT 1,
        [SubmittedAtUtc] datetime2 NULL,
        [CancelledAtUtc] datetime2 NULL,
        [CreatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [UpdatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [RowVersion] rowversion NOT NULL,
        CONSTRAINT [PK_Orders] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_Orders_OrderRevision_Positive] CHECK ([OrderRevision] >= 1),
        CONSTRAINT [CK_Orders_Status] CHECK ([Status] IN (1, 2, 3, 4, 5)),
        CONSTRAINT [CK_Orders_StatusTimestamps] CHECK (([Status] = 1 AND [SubmittedAtUtc] IS NULL AND [CancelledAtUtc] IS NULL) OR ([Status] IN (2, 3, 4) AND [SubmittedAtUtc] IS NOT NULL AND [CancelledAtUtc] IS NULL) OR ([Status] = 5 AND [CancelledAtUtc] IS NOT NULL AND ([SubmittedAtUtc] IS NULL OR [CancelledAtUtc] >= [SubmittedAtUtc]))),
        CONSTRAINT [FK_Orders_DailyParticipants_DailyParticipantId] FOREIGN KEY ([DailyParticipantId]) REFERENCES [DailyParticipants] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [OrderApprovals] (
        [Id] int NOT NULL IDENTITY,
        [OrderId] int NOT NULL,
        [OrderRevision] int NOT NULL,
        [ReviewedByUserId] uniqueidentifier NOT NULL,
        [Decision] int NOT NULL,
        [DecisionNote] nvarchar(500) NULL,
        [OrderTotalSnapshot] decimal(18,2) NOT NULL,
        [ExcessAmountSnapshot] decimal(18,2) NOT NULL,
        [DecisionAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_OrderApprovals] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_OrderApprovals_Decision] CHECK ([Decision] IN (1, 2)),
        CONSTRAINT [CK_OrderApprovals_ExcessAmount_Positive] CHECK ([ExcessAmountSnapshot] > 0),
        CONSTRAINT [CK_OrderApprovals_ExcessLessThanTotal] CHECK ([ExcessAmountSnapshot] < [OrderTotalSnapshot]),
        CONSTRAINT [CK_OrderApprovals_OrderRevision_Positive] CHECK ([OrderRevision] >= 1),
        CONSTRAINT [CK_OrderApprovals_OrderTotal_Positive] CHECK ([OrderTotalSnapshot] > 0),
        CONSTRAINT [FK_OrderApprovals_AspNetUsers_ReviewedByUserId] FOREIGN KEY ([ReviewedByUserId]) REFERENCES [AspNetUsers] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_OrderApprovals_Orders_OrderId] FOREIGN KEY ([OrderId]) REFERENCES [Orders] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE TABLE [OrderItems] (
        [Id] int NOT NULL IDENTITY,
        [OrderId] int NOT NULL,
        [FoodItemId] int NOT NULL,
        [FoodItemNameSnapshot] nvarchar(200) NOT NULL,
        [UnitSnapshot] nvarchar(50) NOT NULL,
        [UnitPriceSnapshot] decimal(18,2) NOT NULL,
        [Quantity] int NOT NULL,
        [CreatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        [UpdatedAtUtc] datetime2 NOT NULL DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT [PK_OrderItems] PRIMARY KEY ([Id]),
        CONSTRAINT [CK_OrderItems_Name_NotEmpty] CHECK (LEN(LTRIM(RTRIM([FoodItemNameSnapshot]))) > 0),
        CONSTRAINT [CK_OrderItems_Quantity_Positive] CHECK ([Quantity] > 0),
        CONSTRAINT [CK_OrderItems_Unit_NotEmpty] CHECK (LEN(LTRIM(RTRIM([UnitSnapshot]))) > 0),
        CONSTRAINT [CK_OrderItems_UnitPrice_Positive] CHECK ([UnitPriceSnapshot] > 0),
        CONSTRAINT [FK_OrderItems_FoodItems_FoodItemId] FOREIGN KEY ([FoodItemId]) REFERENCES [FoodItems] ([Id]) ON DELETE NO ACTION,
        CONSTRAINT [FK_OrderItems_Orders_OrderId] FOREIGN KEY ([OrderId]) REFERENCES [Orders] ([Id]) ON DELETE NO ACTION
    );
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_AspNetRoleClaims_RoleId] ON [AspNetRoleClaims] ([RoleId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [RoleNameIndex] ON [AspNetRoles] ([NormalizedName]) WHERE [NormalizedName] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_AspNetUserClaims_UserId] ON [AspNetUserClaims] ([UserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_AspNetUserLogins_UserId] ON [AspNetUserLogins] ([UserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_AspNetUserRoles_RoleId] ON [AspNetUserRoles] ([RoleId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [EmailIndex] ON [AspNetUsers] ([NormalizedEmail]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    EXEC(N'CREATE UNIQUE INDEX [UserNameIndex] ON [AspNetUsers] ([NormalizedUserName]) WHERE [NormalizedUserName] IS NOT NULL');
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_AuditLogs_ActorUserId_OccurredAtUtc] ON [AuditLogs] ([ActorUserId], [OccurredAtUtc]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_AuditLogs_EntityType_EntityId_OccurredAtUtc] ON [AuditLogs] ([EntityType], [EntityId], [OccurredAtUtc]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_AuditLogs_OccurredAtUtc] ON [AuditLogs] ([OccurredAtUtc]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_DailyParticipants_UserId] ON [DailyParticipants] ([UserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [UX_DailyParticipants_DailySessionId_UserId] ON [DailyParticipants] ([DailySessionId], [UserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_DailySessions_CompletedByUserId] ON [DailySessions] ([CompletedByUserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_DailySessions_ExportedByUserId] ON [DailySessions] ([ExportedByUserId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [UX_DailySessions_BusinessDate] ON [DailySessions] ([BusinessDate]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_FoodItems_FoodCategoryId] ON [FoodItems] ([FoodCategoryId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_OrderApprovals_DecisionAtUtc] ON [OrderApprovals] ([DecisionAtUtc]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_OrderApprovals_ReviewedByUserId_DecisionAtUtc] ON [OrderApprovals] ([ReviewedByUserId], [DecisionAtUtc]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [UX_OrderApprovals_OrderId_OrderRevision] ON [OrderApprovals] ([OrderId], [OrderRevision]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_OrderItems_FoodItemId] ON [OrderItems] ([FoodItemId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [UX_OrderItems_OrderId_FoodItemId] ON [OrderItems] ([OrderId], [FoodItemId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE INDEX [IX_Orders_Status] ON [Orders] ([Status]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    CREATE UNIQUE INDEX [UX_Orders_DailyParticipantId] ON [Orders] ([DailyParticipantId]);
END;

IF NOT EXISTS (
    SELECT * FROM [__EFMigrationsHistory]
    WHERE [MigrationId] = N'20261205203525_InitialCreate'
)
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261205203525_InitialCreate', N'10.0.15');
END;

COMMIT;
GO

