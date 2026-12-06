using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Infrastructure.Persistence;

/// <summary>
/// Canonical transaction-scoped SQL Server application lock resources and strict acquisition helper.
/// </summary>
/// <remarks>
/// Canonical lock hierarchy to prevent deadlocks across concurrent administrative, authentication,
/// employee, menu, daily session, and order workflows (API-05 through API-08):
/// 1. <see cref="ActiveAdminMembership"/>
/// 2. <see cref="SystemSettings"/>
/// 3. <see cref="UserSecurity(Guid)"/> (ordered lexicographically if multiple accounts are locked)
/// 4. <see cref="DailySession(DateOnly)"/> (ordered chronologically if multiple dates are locked)
/// 5. <see cref="MenuCatalog"/>
/// </remarks>
public static class AppLockResources
{
    public const string ActiveAdminMembership = "MasnadFood:ActiveAdminMembership";
    public const string SystemSettings = "MasnadFood:SystemSettings";
    public const string MenuCatalog = "MasnadFood:MenuCatalog";

    public static string UserSecurity(Guid userId) =>
        $"MasnadFood:UserSecurity:{userId:D}";

    public static string DailySession(DateOnly businessDate) =>
        $"MasnadFood:DailySession:{businessDate:yyyy-MM-dd}";
}

public static class AppLockHelper
{
    public static Task AcquireExclusiveTransactionLockAsync(
        ApplicationDbContext dbContext,
        string resourceName,
        CancellationToken cancellationToken,
        int timeoutMs = 5000) =>
        AcquireTransactionLockAsync(dbContext, resourceName, "Exclusive", cancellationToken, timeoutMs);

    public static Task AcquireSharedTransactionLockAsync(
        ApplicationDbContext dbContext,
        string resourceName,
        CancellationToken cancellationToken,
        int timeoutMs = 5000) =>
        AcquireTransactionLockAsync(dbContext, resourceName, "Shared", cancellationToken, timeoutMs);

    public static async Task AcquireUserSecurityPairLocksAsync(
        ApplicationDbContext dbContext,
        Guid actorUserId,
        Guid targetUserId,
        bool targetExclusive,
        CancellationToken cancellationToken,
        int timeoutMs = 5000)
    {
        if (actorUserId == targetUserId)
        {
            await AcquireTransactionLockAsync(
                dbContext,
                AppLockResources.UserSecurity(actorUserId),
                targetExclusive ? "Exclusive" : "Shared",
                cancellationToken,
                timeoutMs);
            return;
        }

        var actorResource = AppLockResources.UserSecurity(actorUserId);
        var targetResource = AppLockResources.UserSecurity(targetUserId);

        if (string.CompareOrdinal(actorResource, targetResource) <= 0)
        {
            await AcquireSharedTransactionLockAsync(dbContext, actorResource, cancellationToken, timeoutMs);
            await AcquireTransactionLockAsync(dbContext, targetResource, targetExclusive ? "Exclusive" : "Shared", cancellationToken, timeoutMs);
        }
        else
        {
            await AcquireTransactionLockAsync(dbContext, targetResource, targetExclusive ? "Exclusive" : "Shared", cancellationToken, timeoutMs);
            await AcquireSharedTransactionLockAsync(dbContext, actorResource, cancellationToken, timeoutMs);
        }
    }

    public static async Task AcquireTransactionLockAsync(
        ApplicationDbContext dbContext,
        string resourceName,
        string lockMode,
        CancellationToken cancellationToken,
        int timeoutMs = 5000)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);

        var resultParam = new SqlParameter("@Result", SqlDbType.Int)
        {
            Direction = ParameterDirection.Output
        };
        var resourceParam = new SqlParameter("@Resource", resourceName);
        var modeParam = new SqlParameter("@LockMode", lockMode);
        var timeoutParam = new SqlParameter("@LockTimeout", timeoutMs);

        await dbContext.Database.ExecuteSqlRawAsync(
            "EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = @LockMode, @LockOwner = 'Transaction', @LockTimeout = @LockTimeout;",
            [resultParam, resourceParam, modeParam, timeoutParam],
            cancellationToken);

        var lockCode = resultParam.Value is int code ? code : -999;
        if (lockCode < 0)
        {
            throw new InvalidOperationException(
                $"Could not acquire SQL Server transaction lock '{resourceName}' (mode={lockMode}, sp_getapplock={lockCode}).");
        }
    }
}
