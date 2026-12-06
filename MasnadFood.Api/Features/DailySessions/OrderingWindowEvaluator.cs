using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.DailySessions;

public sealed record OrderingWindowEvaluation(
    CurrentDailySessionDto CurrentSession,
    int? DailyParticipantId);

public interface IOrderingWindowEvaluator
{
    /// <summary>
    /// Performs a strictly read-only evaluation of today's ordering window, session snapshots,
    /// system configuration readiness, and caller eligibility in <c>Asia/Aden</c>.
    /// </summary>
    Task<OrderingWindowEvaluation> EvaluateForUserAsync(
        Guid userId,
        CancellationToken cancellationToken);
}

public sealed class OrderingWindowEvaluator(
    ApplicationDbContext dbContext,
    TimeProvider timeProvider) : IOrderingWindowEvaluator
{
    public async Task<OrderingWindowEvaluation> EvaluateForUserAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var (businessDate, localTime, _, utcNow) = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);
        var serverUtcNow = new DateTimeOffset(utcNow, TimeSpan.Zero);

        var setting = await dbContext.SystemSettings
            .AsNoTracking()
            .Where(s => s.Id == SystemDefaults.SystemSettingId)
            .Select(s => new SystemSettingEvalRow(
                s.RestaurantName,
                s.DailyBudget,
                s.AllowedBudgetExcess,
                s.OpeningTime,
                s.ClosingTime))
            .SingleOrDefaultAsync(cancellationToken);

        var session = await dbContext.DailySessions
            .AsNoTracking()
            .Where(s => s.BusinessDate == businessDate)
            .Select(s => new DailySessionEvalRow(
                s.Id,
                s.Status,
                s.BasicBudget,
                s.AllowedBudgetExcess,
                s.OpeningTime,
                s.ClosingTime,
                s.RestaurantName))
            .SingleOrDefaultAsync(cancellationToken);

        var user = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.IsActive, u.MustChangePassword })
            .SingleOrDefaultAsync(cancellationToken);

        ParticipantOrderEvalRow? participation = null;
        if (session is not null)
        {
            participation = await dbContext.DailyParticipants
                .AsNoTracking()
                .Where(p => p.DailySessionId == session.Id && p.UserId == userId)
                .Select(p => new ParticipantOrderEvalRow(
                    p.Id,
                    p.Order != null ? p.Order.Id : (int?)null,
                    p.Order != null ? p.Order.Status : (OrderStatus?)null))
                .SingleOrDefaultAsync(cancellationToken);
        }

        return EvaluatePure(
            businessDate,
            localTime,
            serverUtcNow,
            setting,
            session,
            user?.IsActive ?? false,
            user?.MustChangePassword ?? true,
            participation);
    }

    public static OrderingWindowEvaluation EvaluatePure(
        DateOnly businessDate,
        TimeOnly localTime,
        DateTimeOffset serverUtcNow,
        SystemSettingEvalRow? setting,
        DailySessionEvalRow? session,
        bool userIsActive,
        bool userMustChangePassword,
        ParticipantOrderEvalRow? participation)
    {
        var isSystemConfigured = setting is not null
            && !string.IsNullOrWhiteSpace(setting.RestaurantName)
            && setting.DailyBudget > 0m
            && setting.AllowedBudgetExcess is >= 0m
            && setting.OpeningTime.HasValue
            && setting.OpeningTime.Value < setting.ClosingTime;

        var isParticipant = participation is not null;
        var isCurrentUserEligible = userIsActive && !userMustChangePassword && isParticipant;

        if (session is null)
        {
            var noSessionOperationalStatus = ResolveStatusWithoutSession(isSystemConfigured, setting, localTime);

            return new OrderingWindowEvaluation(
                new CurrentDailySessionDto(
                    OperationalStatus: noSessionOperationalStatus,
                    SessionExists: false,
                    DailySessionId: null,
                    BusinessDate: businessDate,
                    ServerUtcNow: serverUtcNow,
                    Status: null,
                    IsOrderingOpenNow: false,
                    IsCurrentUserEligible: isCurrentUserEligible,
                    CanOrder: false,
                    RemainingSecondsToClose: 0,
                    IsSystemConfigured: isSystemConfigured,
                    RestaurantName: setting?.RestaurantName,
                    BasicBudget: setting?.DailyBudget,
                    AllowedBudgetExcess: setting?.AllowedBudgetExcess,
                    OpeningTime: setting?.OpeningTime,
                    ClosingTime: setting?.ClosingTime,
                    TimeZoneId: SystemDefaults.TimeZoneId,
                    CurrencyCode: SystemDefaults.CurrencyCode,
                    MyOrderStatus: null,
                    MyOrderId: null),
                DailyParticipantId: null);
        }

        var isWithinWindow = localTime >= session.OpeningTime && localTime < session.ClosingTime;
        var isOrderingOpenNow = session.Status == DailySessionStatus.Open && isWithinWindow;
        var remainingSeconds = isOrderingOpenNow
            ? Math.Max(0, (int)Math.Floor((session.ClosingTime.ToTimeSpan() - localTime.ToTimeSpan()).TotalSeconds))
            : 0;

        var operationalStatus = ResolveStatusWithSession(
            session.Status,
            localTime,
            session.OpeningTime,
            session.ClosingTime,
            isCurrentUserEligible);

        var canOrder = isOrderingOpenNow && isCurrentUserEligible;

        return new OrderingWindowEvaluation(
            new CurrentDailySessionDto(
                OperationalStatus: operationalStatus,
                SessionExists: true,
                DailySessionId: session.Id,
                BusinessDate: businessDate,
                ServerUtcNow: serverUtcNow,
                Status: session.Status,
                IsOrderingOpenNow: isOrderingOpenNow,
                IsCurrentUserEligible: isCurrentUserEligible,
                CanOrder: canOrder,
                RemainingSecondsToClose: remainingSeconds,
                IsSystemConfigured: isSystemConfigured,
                RestaurantName: session.RestaurantName,
                BasicBudget: session.BasicBudget,
                AllowedBudgetExcess: session.AllowedBudgetExcess,
                OpeningTime: session.OpeningTime,
                ClosingTime: session.ClosingTime,
                TimeZoneId: SystemDefaults.TimeZoneId,
                CurrencyCode: SystemDefaults.CurrencyCode,
                MyOrderStatus: participation?.OrderStatus,
                MyOrderId: participation?.OrderId),
            DailyParticipantId: participation?.DailyParticipantId);
    }

    private static SessionOperationalStatus ResolveStatusWithoutSession(
        bool isSystemConfigured,
        SystemSettingEvalRow? setting,
        TimeOnly localTime)
    {
        if (!isSystemConfigured || setting?.OpeningTime is null)
        {
            return SessionOperationalStatus.SystemNotConfigured;
        }

        if (localTime < setting.OpeningTime.Value)
        {
            return SessionOperationalStatus.NotStarted;
        }

        if (localTime < setting.ClosingTime)
        {
            return SessionOperationalStatus.MissingSessionInsideWindow;
        }

        return SessionOperationalStatus.MissedSession;
    }

    private static SessionOperationalStatus ResolveStatusWithSession(
        DailySessionStatus status,
        TimeOnly localTime,
        TimeOnly openingTime,
        TimeOnly closingTime,
        bool isCurrentUserEligible) =>
        status switch
        {
            DailySessionStatus.Completed => SessionOperationalStatus.Completed,
            DailySessionStatus.Exported => SessionOperationalStatus.Exported,
            DailySessionStatus.Closed => SessionOperationalStatus.Closed,
            DailySessionStatus.Scheduled when localTime >= closingTime => SessionOperationalStatus.MissedSession,
            DailySessionStatus.Scheduled => SessionOperationalStatus.NotStarted,
            DailySessionStatus.Open when localTime < openingTime => SessionOperationalStatus.NotStarted,
            DailySessionStatus.Open when localTime >= closingTime => SessionOperationalStatus.Closed,
            DailySessionStatus.Open => isCurrentUserEligible
                ? SessionOperationalStatus.Open
                : SessionOperationalStatus.EmployeeNotEligible,
            _ => SessionOperationalStatus.Closed
        };

    public sealed record SystemSettingEvalRow(
        string? RestaurantName,
        decimal DailyBudget,
        decimal? AllowedBudgetExcess,
        TimeOnly? OpeningTime,
        TimeOnly ClosingTime);

    public sealed record DailySessionEvalRow(
        int Id,
        DailySessionStatus Status,
        decimal BasicBudget,
        decimal AllowedBudgetExcess,
        TimeOnly OpeningTime,
        TimeOnly ClosingTime,
        string RestaurantName);

    public sealed record ParticipantOrderEvalRow(
        int DailyParticipantId,
        int? OrderId,
        OrderStatus? OrderStatus);
}
