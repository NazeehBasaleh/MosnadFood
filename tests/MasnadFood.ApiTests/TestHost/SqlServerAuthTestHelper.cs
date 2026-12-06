using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;
using MasnadFood.EF.Seed;

namespace MasnadFood.ApiTests.TestHost;

/// <summary>
/// Isolated SQL Server fixture targeting MasnadFood_Test exclusively with explicit database safety guards
/// and parameterized cleanup restricted strictly to test-owned fixtures created during the test run.
/// </summary>
public sealed class SqlServerAuthTestHelper : IAsyncDisposable
{
    public const string ExpectedDatabaseName = "MasnadFood_Test";
    public const string LatestApprovedMigration = "20261205221326_AllowZeroOrderSessionCompletion";

    private readonly IServiceProvider _services;
    private readonly List<Guid> _createdUserIds = [];
    private readonly List<int> _createdSessionIds = [];
    private readonly List<int> _createdCategoryIds = [];
    private readonly List<int> _createdItemIds = [];
    private readonly List<int> _createdOrderIds = [];
    private SystemSettingSnapshot? _originalSystemSetting;
    private bool _systemSettingSnapshotCaptured;
    private bool _systemSettingModified;

    private sealed record SystemSettingSnapshot(
        string CompanyName,
        string? RestaurantName,
        string? RestaurantPhone,
        decimal DailyBudget,
        decimal? AllowedBudgetExcess,
        TimeOnly? OpeningTime,
        TimeOnly ClosingTime);

    public SqlServerAuthTestHelper(IServiceProvider services)
    {
        _services = services;
    }

    public async Task VerifySafeTestDatabaseAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var configuredCatalog = new SqlConnectionStringBuilder(db.Database.GetDbConnection().ConnectionString).InitialCatalog;
        if (!string.Equals(configuredCatalog, ExpectedDatabaseName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: Auth tests may only run against '{ExpectedDatabaseName}', got '{configuredCatalog}'.");
        }

        var liveDatabase = await db.Database
            .SqlQueryRaw<string>("SELECT DB_NAME() AS [Value]")
            .SingleAsync(cancellationToken);

        if (!string.Equals(liveDatabase, ExpectedDatabaseName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: Connected SQL database is '{liveDatabase}', expected '{ExpectedDatabaseName}'.");
        }

        var appliedMigrations = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToArray();
        if (!appliedMigrations.Contains(LatestApprovedMigration, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                $"SAFETY ABORT: Required migration '{LatestApprovedMigration}' is missing on '{ExpectedDatabaseName}'.");
        }

        // Idempotently ensure Admin and Employee roles exist without running migrations or deleting shared rows.
        var roleSeeder = scope.ServiceProvider.GetRequiredService<RoleSeeder>();
        await roleSeeder.SeedAsync(cancellationToken);
    }

    public void TrackUser(Guid userId)
    {
        if (userId != Guid.Empty && !_createdUserIds.Contains(userId))
        {
            _createdUserIds.Add(userId);
        }
    }

    public void TrackSession(int sessionId)
    {
        if (sessionId > 0 && !_createdSessionIds.Contains(sessionId))
        {
            _createdSessionIds.Add(sessionId);
        }
    }

    public void TrackCategory(int categoryId)
    {
        if (categoryId > 0 && !_createdCategoryIds.Contains(categoryId))
        {
            _createdCategoryIds.Add(categoryId);
        }
    }

    public void TrackItem(int itemId)
    {
        if (itemId > 0 && !_createdItemIds.Contains(itemId))
        {
            _createdItemIds.Add(itemId);
        }
    }

    public void TrackOrder(int orderId)
    {
        if (orderId > 0 && !_createdOrderIds.Contains(orderId))
        {
            _createdOrderIds.Add(orderId);
        }
    }

    public async Task<SystemSetting> EnsureTestSystemSettingAsync()
    {
        await VerifySafeTestDatabaseAsync();
        await CaptureOriginalSystemSettingAsync();
        _systemSettingModified = true;

        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var existing = await db.SystemSettings.SingleOrDefaultAsync(s => s.Id == SystemDefaults.SystemSettingId);
        if (existing is not null)
        {
            if (!existing.IsConfigured)
            {
                existing.RestaurantName ??= "Initial Test Kitchen";
                existing.RestaurantPhone ??= "777123456";
                existing.AllowedBudgetExcess ??= 500m;
                existing.OpeningTime ??= new TimeOnly(8, 0, 0);
                if (existing.DailyBudget <= 0m)
                {
                    existing.DailyBudget = SystemDefaults.DefaultDailyBudget;
                }

                await db.SaveChangesAsync();
            }

            return existing;
        }

        var seeded = new SystemSetting
        {
            Id = SystemDefaults.SystemSettingId,
            CompanyName = SystemDefaults.CompanyName,
            RestaurantName = "Initial Test Kitchen",
            RestaurantPhone = "777123456",
            DailyBudget = SystemDefaults.DefaultDailyBudget,
            AllowedBudgetExcess = 500m,
            OpeningTime = new TimeOnly(8, 0, 0),
            ClosingTime = new TimeOnly(10, 50, 0)
        };
        db.SystemSettings.Add(seeded);
        await db.SaveChangesAsync();
        return seeded;
    }

    public async Task DeleteSystemSettingIfExistsAsync()
    {
        await VerifySafeTestDatabaseAsync();
        await CaptureOriginalSystemSettingAsync();
        _systemSettingModified = true;

        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.ExecuteSqlRawAsync("DELETE FROM [SystemSettings] WHERE [Id] = 1;");
    }

    private async Task CaptureOriginalSystemSettingAsync()
    {
        if (_systemSettingSnapshotCaptured)
        {
            return;
        }

        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var existing = await db.SystemSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == SystemDefaults.SystemSettingId);

        if (existing is not null)
        {
            _originalSystemSetting = new SystemSettingSnapshot(
                existing.CompanyName,
                existing.RestaurantName,
                existing.RestaurantPhone,
                existing.DailyBudget,
                existing.AllowedBudgetExcess,
                existing.OpeningTime,
                existing.ClosingTime);
        }

        _systemSettingSnapshotCaptured = true;
    }

    public async Task<DailySession> CreateTestDailySessionAsync(
        DateOnly businessDate,
        DailySessionStatus status,
        TimeOnly openingTime,
        TimeOnly closingTime,
        Action<DailySession>? configure = null)
    {
        await VerifySafeTestDatabaseAsync();

        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var session = new DailySession
        {
            BusinessDate = businessDate,
            Status = status,
            BasicBudget = 5000m,
            AllowedBudgetExcess = 500m,
            OpeningTime = openingTime,
            ClosingTime = closingTime,
            RestaurantName = "Snapshot Kitchen"
        };
        configure?.Invoke(session);
        db.DailySessions.Add(session);
        await db.SaveChangesAsync();
        TrackSession(session.Id);
        return session;
    }

    public async Task<ApplicationUser> CreateTestUserAsync(
        string prefix,
        string password,
        bool isActive = true,
        bool mustChangePassword = false,
        params string[] roles)
    {
        await VerifySafeTestDatabaseAsync();

        await using var scope = _services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        var suffix = Guid.NewGuid().ToString("N")[..12];
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = $"{prefix}_{suffix}",
            FullName = $"Test {prefix} {suffix}",
            PhoneNumber = "777000111",
            Email = $"{prefix}_{suffix}@masnad.test",
            Gender = Gender.Male,
            IsActive = isActive,
            MustChangePassword = mustChangePassword
        };

        var createResult = await userManager.CreateAsync(user, password);
        if (!createResult.Succeeded)
        {
            throw new InvalidOperationException(
                $"Failed to seed test user: {string.Join("; ", createResult.Errors.Select(e => e.Code))}");
        }

        TrackUser(user.Id);

        if (roles.Length > 0)
        {
            var roleResult = await userManager.AddToRolesAsync(user, roles);
            if (!roleResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Failed to assign roles to test user: {string.Join("; ", roleResult.Errors.Select(e => e.Code))}");
            }
        }

        return user;
    }

    public async Task SetUserActiveAsync(Guid userId, bool isActive)
    {
        await using var scope = _services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await userManager.FindByIdAsync(userId.ToString("D"))
            ?? throw new InvalidOperationException("Test user missing.");
        user.IsActive = isActive;
        var res = await userManager.UpdateAsync(user);
        if (!res.Succeeded)
        {
            throw new InvalidOperationException("Failed updating user active flag.");
        }
    }

    public async Task ReplaceUserRolesAsync(Guid userId, params string[] roles)
    {
        await using var scope = _services.CreateAsyncScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await userManager.FindByIdAsync(userId.ToString("D"))
            ?? throw new InvalidOperationException("Test user missing.");

        var current = await userManager.GetRolesAsync(user);
        if (current.Count > 0)
        {
            await userManager.RemoveFromRolesAsync(user, current);
        }

        if (roles.Length > 0)
        {
            await userManager.AddToRolesAsync(user, roles);
        }
    }

    public async Task<ApplicationUser?> ReloadUserNoTrackingAsync(Guid userId)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId);
    }

    public async Task<IReadOnlyList<AuditLog>> GetAuditLogsForEntityAsync(Guid entityUserId)
    {
        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var entityId = entityUserId.ToString("D");
        return await db.AuditLogs
            .AsNoTracking()
            .Where(a => a.ActorUserId == entityUserId || a.EntityId == entityId)
            .OrderBy(a => a.Id)
            .ToListAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_createdUserIds.Count == 0
            && _createdOrderIds.Count == 0
            && _createdItemIds.Count == 0
            && _createdCategoryIds.Count == 0
            && _createdSessionIds.Count == 0
            && !_systemSettingModified)
        {
            return;
        }

        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var liveDatabase = await db.Database
            .SqlQueryRaw<string>("SELECT DB_NAME() AS [Value]")
            .SingleAsync();

        if (!string.Equals(liveDatabase, ExpectedDatabaseName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"SAFETY ABORT during cleanup: unexpected DB '{liveDatabase}'.");
        }

        // Strict parameterized cleanup scoped solely to test-created entities so AppendOnlySaveChangesInterceptor
        // remains intact and unrelated test/dev data is never touched.
        foreach (var orderId in _createdOrderIds)
        {
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [AuditLogs] WHERE [EntityType] = N'Order' AND [EntityId] = @OrdId;",
                new SqlParameter("@OrdId", orderId.ToString()));
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [OrderItems] WHERE [OrderId] = @OrderId;",
                new SqlParameter("@OrderId", orderId));
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [OrderApprovals] WHERE [OrderId] = @OrderId;",
                new SqlParameter("@OrderId", orderId));
            await db.Database.ExecuteSqlRawAsync(
                """
                DELETE FROM [AuditLogs]
                WHERE [EntityType] = N'OrderPayment'
                  AND [EntityId] IN (SELECT CAST([Id] AS NVARCHAR(100)) FROM [OrderPayments] WHERE [OrderId] = @OrderId);
                """,
                new SqlParameter("@OrderId", orderId));
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [OrderPayments] WHERE [OrderId] = @OrderId;",
                new SqlParameter("@OrderId", orderId));
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [Orders] WHERE [Id] = @OrderId;",
                new SqlParameter("@OrderId", orderId));
        }

        foreach (var sessionId in _createdSessionIds)
        {
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [AuditLogs] WHERE [EntityType] = N'DailySession' AND [EntityId] = @SessId;",
                new SqlParameter("@SessId", sessionId.ToString()));
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [DailyParticipants] WHERE [DailySessionId] = @SessionId;",
                new SqlParameter("@SessionId", sessionId));
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [DailySessions] WHERE [Id] = @SessionId;",
                new SqlParameter("@SessionId", sessionId));
        }

        foreach (var itemId in _createdItemIds)
        {
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [AuditLogs] WHERE [EntityType] = N'FoodItem' AND [EntityId] = @ItemId;",
                new SqlParameter("@ItemId", itemId.ToString()));
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [FoodItems] WHERE [Id] = @ItemId;",
                new SqlParameter("@ItemId", itemId));
        }

        foreach (var categoryId in _createdCategoryIds)
        {
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [AuditLogs] WHERE [EntityType] = N'FoodCategory' AND [EntityId] = @CatId;",
                new SqlParameter("@CatId", categoryId.ToString()));
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [FoodCategories] WHERE [Id] = @CatId;",
                new SqlParameter("@CatId", categoryId));
        }

        foreach (var userId in _createdUserIds)
        {
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [DailyParticipants] WHERE [UserId] = @UserId;",
                new SqlParameter("@UserId", userId));
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [AuditLogs] WHERE [ActorUserId] = @UserId OR [EntityId] = @EntityId;",
                new SqlParameter("@UserId", userId),
                new SqlParameter("@EntityId", userId.ToString("D")));

            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [AspNetUserRoles] WHERE [UserId] = @UserId;",
                new SqlParameter("@UserId", userId));

            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM [AspNetUsers] WHERE [Id] = @UserId;",
                new SqlParameter("@UserId", userId));
        }

        if (_systemSettingModified)
        {
            if (_originalSystemSetting is not null)
            {
                var current = await db.SystemSettings.SingleOrDefaultAsync(s => s.Id == SystemDefaults.SystemSettingId);
                if (current is null)
                {
                    db.SystemSettings.Add(new SystemSetting
                    {
                        Id = SystemDefaults.SystemSettingId,
                        CompanyName = _originalSystemSetting.CompanyName,
                        RestaurantName = _originalSystemSetting.RestaurantName,
                        RestaurantPhone = _originalSystemSetting.RestaurantPhone,
                        DailyBudget = _originalSystemSetting.DailyBudget,
                        AllowedBudgetExcess = _originalSystemSetting.AllowedBudgetExcess,
                        OpeningTime = _originalSystemSetting.OpeningTime,
                        ClosingTime = _originalSystemSetting.ClosingTime
                    });
                }
                else
                {
                    current.CompanyName = _originalSystemSetting.CompanyName;
                    current.RestaurantName = _originalSystemSetting.RestaurantName;
                    current.RestaurantPhone = _originalSystemSetting.RestaurantPhone;
                    current.DailyBudget = _originalSystemSetting.DailyBudget;
                    current.AllowedBudgetExcess = _originalSystemSetting.AllowedBudgetExcess;
                    current.OpeningTime = _originalSystemSetting.OpeningTime;
                    current.ClosingTime = _originalSystemSetting.ClosingTime;
                }

                await db.SaveChangesAsync();
            }
            else
            {
                var databaseSeeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
                await databaseSeeder.SeedAsync();
            }
        }
    }
}
