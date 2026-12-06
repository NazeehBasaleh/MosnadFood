using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MasnadFood.Api.Infrastructure.Configuration;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Infrastructure.Health;

/// <summary>
/// Performs lightweight read-only SQL Server readiness verification with a bounded timeout.
/// Never runs migrations, seeds data, or exposes connection details.
/// </summary>
public sealed class SqlServerReadinessChecker(
    ApplicationDbContext dbContext,
    IOptions<HealthOptions> healthOptions,
    ILogger<SqlServerReadinessChecker> logger) : IDatabaseReadinessChecker
{
    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken)
    {
        var options = healthOptions.Value;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(options.ReadinessTimeoutSeconds));

        try
        {
            var canConnect = await dbContext.Database.CanConnectAsync(timeoutCts.Token);
            if (!canConnect)
            {
                return false;
            }

            if (options.CheckPendingMigrations)
            {
                var pending = await dbContext.Database.GetPendingMigrationsAsync(timeoutCts.Token);
                if (pending.Any())
                {
                    logger.LogWarning("Database readiness check detected unapplied migrations.");
                    return false;
                }
            }

            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Database readiness check failed with {ExceptionCategory}.",
                ex.GetType().Name);
            return false;
        }
    }
}
