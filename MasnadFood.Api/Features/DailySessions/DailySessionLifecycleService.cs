using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Infrastructure.Auditing;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.DailySessions;

public enum SessionOpeningOutcome
{
    Opened = 1,
    AlreadyOpen = 2,
    SystemNotConfigured = 3,
    BeforeOpeningWindow = 4,
    AfterClosingWindow = 5,
    SessionNotOpenableState = 6
}

public sealed record SessionOpeningResult(
    SessionOpeningOutcome Outcome,
    DateOnly BusinessDate,
    int? DailySessionId,
    int ParticipantsCreated);

public enum SessionClosingOutcome
{
    Closed = 1,
    AlreadyClosed = 2,
    SessionNotFound = 3,
    BeforeCutoff = 4,
    InvalidState = 5
}

public sealed record SessionClosingResult(
    SessionClosingOutcome Outcome,
    DateOnly BusinessDate,
    int? DailySessionId);

public sealed record SessionRecoveryResult(
    IReadOnlyList<SessionClosingResult> OverdueClosings,
    SessionOpeningResult TodayOpening,
    bool TodayIsMissedSession);

public interface IDailySessionLifecycleService
{
    Task<SessionOpeningResult> OpenTodaySessionAsync(CancellationToken cancellationToken = default);

    Task<SessionClosingResult> CloseTodaySessionAsync(CancellationToken cancellationToken = default);

    Task<SessionClosingResult> CloseSessionForDateAsync(DateOnly businessDate, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SessionClosingResult>> CloseOverdueOpenSessionsAsync(CancellationToken cancellationToken = default);

    Task<SessionRecoveryResult> ReconcileStartupAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Internal transactional lifecycle operations for opening, closing, and recovering daily lunch sessions
/// without exposing manual open/close HTTP endpoints. Ready for consumption by API-13 scheduling.
/// </summary>
public sealed class DailySessionLifecycleService(
    ApplicationDbContext dbContext,
    RoleManager<ApplicationRole> roleManager,
    IAuditWriter auditWriter,
    TimeProvider timeProvider) : IDailySessionLifecycleService
{
    private const decimal MaxMonetaryDecimal18_2 = 9_999_999_999_999_999.99m;

    public async Task<SessionOpeningResult> OpenTodaySessionAsync(CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var initialBusinessDate = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider).BusinessDate;

            await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            // Enforce strict lock order: SystemSettings (2) -> DailySession:{date} (4).
            await AppLockHelper.AcquireExclusiveTransactionLockAsync(
                dbContext,
                AppLockResources.SystemSettings,
                cancellationToken);

            await AppLockHelper.AcquireExclusiveTransactionLockAsync(
                dbContext,
                AppLockResources.DailySession(initialBusinessDate),
                cancellationToken);

            // Re-read authoritative Asia/Aden time AFTER lock acquisition to handle midnight rollover safely.
            var (businessDate, localTime, _, utcNow) = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);
            if (businessDate != initialBusinessDate && attempt == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                continue;
            }

            var existingSession = await dbContext.DailySessions
                .SingleOrDefaultAsync(s => s.BusinessDate == businessDate, cancellationToken);

            if (existingSession is not null && existingSession.Status != DailySessionStatus.Scheduled)
            {
                return new SessionOpeningResult(
                    existingSession.Status == DailySessionStatus.Open
                        ? SessionOpeningOutcome.AlreadyOpen
                        : SessionOpeningOutcome.SessionNotOpenableState,
                    businessDate,
                    existingSession.Id,
                    ParticipantsCreated: 0);
            }

            var setting = await dbContext.SystemSettings
                .AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == SystemDefaults.SystemSettingId, cancellationToken);

            if (setting is null || !setting.IsConfigured || setting.AllowedBudgetExcess is null || setting.OpeningTime is null)
            {
                return new SessionOpeningResult(
                    SessionOpeningOutcome.SystemNotConfigured,
                    businessDate,
                    existingSession?.Id,
                    ParticipantsCreated: 0);
            }

            if (setting.DailyBudget > MaxMonetaryDecimal18_2 - setting.AllowedBudgetExcess.Value)
            {
                return new SessionOpeningResult(
                    SessionOpeningOutcome.SystemNotConfigured,
                    businessDate,
                    existingSession?.Id,
                    ParticipantsCreated: 0);
            }

            var openingTime = setting.OpeningTime.Value;
            var closingTime = setting.ClosingTime;

            if (localTime < openingTime)
            {
                return new SessionOpeningResult(
                    SessionOpeningOutcome.BeforeOpeningWindow,
                    businessDate,
                    existingSession?.Id,
                    ParticipantsCreated: 0);
            }

            if (localTime >= closingTime)
            {
                return new SessionOpeningResult(
                    SessionOpeningOutcome.AfterClosingWindow,
                    businessDate,
                    existingSession?.Id,
                    ParticipantsCreated: 0);
            }

            var restaurantName = setting.RestaurantName!.Trim();
            DailySession session;
            string? previousStatus;

            if (existingSession is null)
            {
                previousStatus = null;
                session = new DailySession
                {
                    BusinessDate = businessDate,
                    Status = DailySessionStatus.Open,
                    BasicBudget = setting.DailyBudget,
                    AllowedBudgetExcess = setting.AllowedBudgetExcess.Value,
                    OpeningTime = openingTime,
                    ClosingTime = closingTime,
                    RestaurantName = restaurantName,
                    OpenedAtUtc = utcNow
                };
                dbContext.DailySessions.Add(session);
            }
            else
            {
                // Lock authoritative snapshots at the moment a Scheduled session transitions to Open.
                previousStatus = existingSession.Status.ToString();
                existingSession.BasicBudget = setting.DailyBudget;
                existingSession.AllowedBudgetExcess = setting.AllowedBudgetExcess.Value;
                existingSession.OpeningTime = openingTime;
                existingSession.ClosingTime = closingTime;
                existingSession.RestaurantName = restaurantName;
                existingSession.Status = DailySessionStatus.Open;
                existingSession.OpenedAtUtc = utcNow;
                session = existingSession;
            }

            await dbContext.SaveChangesAsync(cancellationToken);

            var adminRoleNorm = roleManager.NormalizeKey(RoleNames.Admin);
            var employeeRoleNorm = roleManager.NormalizeKey(RoleNames.Employee);

            var eligibleUsers = await dbContext.Users
                .AsNoTracking()
                .Where(u => u.IsActive && (
                    from ur in dbContext.UserRoles
                    join r in dbContext.Roles on ur.RoleId equals r.Id
                    where ur.UserId == u.Id && (r.NormalizedName == employeeRoleNorm || r.NormalizedName == adminRoleNorm)
                    select ur.UserId).Any())
                .Select(u => new { u.Id, u.FullName })
                .ToListAsync(cancellationToken);

            var existingParticipantUserIds = (await dbContext.DailyParticipants
                .AsNoTracking()
                .Where(p => p.DailySessionId == session.Id)
                .Select(p => p.UserId)
                .ToListAsync(cancellationToken))
                .ToHashSet();

            var participantsCreated = 0;
            foreach (var eligible in eligibleUsers)
            {
                if (existingParticipantUserIds.Contains(eligible.Id))
                {
                    continue;
                }

                dbContext.DailyParticipants.Add(new DailyParticipant
                {
                    DailySessionId = session.Id,
                    UserId = eligible.Id,
                    EmployeeFullNameSnapshot = eligible.FullName
                });
                participantsCreated++;
            }

            auditWriter.StageSystemEvent(
                "DailySessionAutoOpened",
                nameof(DailySession),
                session.Id.ToString(),
                oldValues: previousStatus is null ? null : new { status = previousStatus },
                newValues: new
                {
                    dailySessionId = session.Id,
                    businessDate = session.BusinessDate,
                    previousStatus,
                    newStatus = nameof(DailySessionStatus.Open),
                    basicBudget = session.BasicBudget,
                    allowedBudgetExcess = session.AllowedBudgetExcess,
                    openingTime = session.OpeningTime,
                    closingTime = session.ClosingTime,
                    restaurantName = session.RestaurantName,
                    openedAtUtc = utcNow,
                    participantsCreated
                });

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return new SessionOpeningResult(
                SessionOpeningOutcome.Opened,
                session.BusinessDate,
                session.Id,
                participantsCreated);
        }

        throw new InvalidOperationException("Unable to stabilize business date across session opening retry.");
    }

    public Task<SessionClosingResult> CloseTodaySessionAsync(CancellationToken cancellationToken = default)
    {
        var (businessDate, _, _, _) = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);
        return CloseSessionForDateAsync(businessDate, cancellationToken);
    }

    public async Task<SessionClosingResult> CloseSessionForDateAsync(
        DateOnly businessDate,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.DailySession(businessDate),
            cancellationToken);

        // Re-read authoritative time AFTER acquiring the session lock.
        var (currentBusinessDate, localTime, _, utcNow) = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);

        var session = await dbContext.DailySessions
            .SingleOrDefaultAsync(s => s.BusinessDate == businessDate, cancellationToken);

        if (session is null)
        {
            return new SessionClosingResult(SessionClosingOutcome.SessionNotFound, businessDate, DailySessionId: null);
        }

        if (session.Status is DailySessionStatus.Closed or DailySessionStatus.Exported or DailySessionStatus.Completed)
        {
            return new SessionClosingResult(SessionClosingOutcome.AlreadyClosed, businessDate, session.Id);
        }

        if (session.Status != DailySessionStatus.Open)
        {
            return new SessionClosingResult(SessionClosingOutcome.InvalidState, businessDate, session.Id);
        }

        var isPastDay = businessDate < currentBusinessDate;
        var isCutoffReachedToday = businessDate == currentBusinessDate && localTime >= session.ClosingTime;
        if (!isPastDay && !isCutoffReachedToday)
        {
            return new SessionClosingResult(SessionClosingOutcome.BeforeCutoff, businessDate, session.Id);
        }

        session.Status = DailySessionStatus.Closed;
        session.ClosedAtUtc = utcNow;

        var participantsCount = await dbContext.DailyParticipants
            .AsNoTracking()
            .CountAsync(p => p.DailySessionId == session.Id, cancellationToken);

        auditWriter.StageSystemEvent(
            "DailySessionAutoClosed",
            nameof(DailySession),
            session.Id.ToString(),
            oldValues: new { status = nameof(DailySessionStatus.Open) },
            newValues: new
            {
                dailySessionId = session.Id,
                businessDate = session.BusinessDate,
                previousStatus = nameof(DailySessionStatus.Open),
                newStatus = nameof(DailySessionStatus.Closed),
                openingTime = session.OpeningTime,
                closingTime = session.ClosingTime,
                closedAtUtc = utcNow,
                participantsCount
            });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new SessionClosingResult(SessionClosingOutcome.Closed, businessDate, session.Id);
    }

    public async Task<IReadOnlyList<SessionClosingResult>> CloseOverdueOpenSessionsAsync(
        CancellationToken cancellationToken = default)
    {
        var (currentBusinessDate, localTime, _, _) = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);

        var overdueDates = await dbContext.DailySessions
            .AsNoTracking()
            .Where(s => s.Status == DailySessionStatus.Open && (
                s.BusinessDate < currentBusinessDate
                || (s.BusinessDate == currentBusinessDate && localTime >= s.ClosingTime)))
            .OrderBy(s => s.BusinessDate)
            .Select(s => s.BusinessDate)
            .ToListAsync(cancellationToken);

        var results = new List<SessionClosingResult>(overdueDates.Count);
        foreach (var date in overdueDates)
        {
            results.Add(await CloseSessionForDateAsync(date, cancellationToken));
        }

        return results;
    }

    public async Task<SessionRecoveryResult> ReconcileStartupAsync(CancellationToken cancellationToken = default)
    {
        var overdueClosings = await CloseOverdueOpenSessionsAsync(cancellationToken);
        var todayOpening = await OpenTodaySessionAsync(cancellationToken);
        var missedToday = todayOpening.Outcome == SessionOpeningOutcome.AfterClosingWindow;

        return new SessionRecoveryResult(overdueClosings, todayOpening, missedToday);
    }
}
