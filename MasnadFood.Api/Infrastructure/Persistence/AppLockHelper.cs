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
/// employee, menu, daily session, order, approval, and payment workflows (API-05 through API-10):
/// 1. <see cref="ActiveAdminMembership"/>
/// 2. <see cref="SystemSettings"/>
/// 3. <see cref="UserSecurity(Guid)"/> (ordered lexicographically if multiple accounts are locked)
/// 3.5. <see cref="OperationId(Guid)"/> (acquired strictly between UserSecurity and DailySession)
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

    public static string OperationId(Guid operationId) =>
        $"MasnadFood:OperationId:{operationId:D}";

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

    /// <summary>
    /// Acquires multiple transaction-scoped Shared locks strictly in the caller-supplied canonical order
    /// within a single SQL round-trip to avoid per-date network latency overhead during range queries.
    /// </summary>
    public static async Task AcquireSharedTransactionLocksAsync(
        ApplicationDbContext dbContext,
        IReadOnlyList<string> resourceNames,
        CancellationToken cancellationToken,
        int timeoutMs = 5000)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(resourceNames);

        if (resourceNames.Count == 0)
        {
            return;
        }

        if (resourceNames.Count == 1)
        {
            await AcquireSharedTransactionLockAsync(dbContext, resourceNames[0], cancellationToken, timeoutMs);
            return;
        }

        var parameters = new List<SqlParameter>(resourceNames.Count + 2)
        {
            new("@LockTimeout", timeoutMs)
        };
        var failedResourceParam = new SqlParameter("@FailedResource", SqlDbType.NVarChar, 255)
        {
            Direction = ParameterDirection.Output
        };
        var failedCodeParam = new SqlParameter("@FailedCode", SqlDbType.Int)
        {
            Direction = ParameterDirection.Output
        };
        parameters.Add(failedResourceParam);
        parameters.Add(failedCodeParam);

        var sql = new System.Text.StringBuilder();
        sql.AppendLine("DECLARE @rc int;");
        for (var i = 0; i < resourceNames.Count; i++)
        {
            var res = resourceNames[i];
            if (string.IsNullOrWhiteSpace(res))
            {
                throw new ArgumentException("Lock resource name cannot be blank.", nameof(resourceNames));
            }

            var paramName = $"@Res{i}";
            parameters.Add(new SqlParameter(paramName, res));
            sql.AppendLine($"EXEC @rc = sp_getapplock @Resource = {paramName}, @LockMode = 'Shared', @LockOwner = 'Transaction', @LockTimeout = @LockTimeout;");
            sql.AppendLine($"IF @rc < 0 BEGIN SET @FailedResource = {paramName}; SET @FailedCode = @rc; RETURN; END");
        }

        sql.AppendLine("SET @FailedCode = 0;");

        await dbContext.Database.ExecuteSqlRawAsync(
            sql.ToString(),
            parameters.Cast<object>().ToArray(),
            cancellationToken);

        var code = failedCodeParam.Value is int c ? c : -999;
        if (code < 0)
        {
            var failedResource = failedResourceParam.Value as string ?? "<unknown>";
            throw new InvalidOperationException(
                $"Could not acquire SQL Server shared transaction lock '{failedResource}' (sp_getapplock={code}).");
        }
    }
}
