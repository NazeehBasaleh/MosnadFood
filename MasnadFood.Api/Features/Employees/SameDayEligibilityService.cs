using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.Employees;

public interface ISameDayEligibilityService
{
    /// <summary>
    /// Grants same-day ordering eligibility under AD-06 if today's authoritative <c>DailySession</c>
    /// in <c>Asia/Aden</c> is currently <c>Open</c> and current time is within <c>[OpeningTime, ClosingTime)</c>.
    /// Must be invoked inside an active database transaction.
    /// </summary>
    Task<bool> EnsureParticipantIfOpenAsync(ApplicationUser user, CancellationToken cancellationToken);
}

public sealed class SameDayEligibilityService(
    ApplicationDbContext dbContext,
    TimeProvider timeProvider) : ISameDayEligibilityService
{
    public async Task<bool> EnsureParticipantIfOpenAsync(
        ApplicationUser user,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);

        if (!user.IsActive)
        {
            return false;
        }

        var (initialBusinessDate, _, _, _) = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);

        // Coordinate with future session opener/closer and concurrent activations on the authoritative session lock.
        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.DailySession(initialBusinessDate),
            cancellationToken);

        // Re-read authoritative company time AFTER lock acquisition in case of midnight rollover.
        var (businessDate, localTime, _, _) = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);
        if (businessDate > initialBusinessDate)
        {
            await AppLockHelper.AcquireExclusiveTransactionLockAsync(
                dbContext,
                AppLockResources.DailySession(businessDate),
                cancellationToken);
        }

        var session = await dbContext.DailySessions
            .AsNoTracking()
            .Where(s => s.BusinessDate == businessDate)
            .Select(s => new
            {
                s.Id,
                s.Status,
                s.OpeningTime,
                s.ClosingTime
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (session is null
            || session.Status != DailySessionStatus.Open
            || localTime < session.OpeningTime
            || localTime >= session.ClosingTime)
        {
            return false;
        }

        var alreadyParticipant = await dbContext.DailyParticipants
            .AnyAsync(p => p.DailySessionId == session.Id && p.UserId == user.Id, cancellationToken);

        if (alreadyParticipant)
        {
            return false;
        }

        dbContext.DailyParticipants.Add(new DailyParticipant
        {
            DailySessionId = session.Id,
            UserId = user.Id,
            EmployeeFullNameSnapshot = user.FullName
        });

        return true;
    }
}
