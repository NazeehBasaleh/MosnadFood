using System.Data;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Reports;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.Reports;

/// <summary>
/// Read-only financial reporting service coordinating transaction-scoped shared session locks
/// and single-snapshot queries so Daily, Period, and Employee Participation reports never observe
/// torn state across concurrent order, approval, excess payment, reversal, or completion mutations.
/// </summary>
public sealed class ReportsService(ApplicationDbContext dbContext) : IReportsService
{
    /// <summary>
    /// Bounded date window (1 full leap year) to prevent unbounded multi-year lock/materialization spikes.
    /// </summary>
    public const int MaxReportRangeDays = 366;

    public async Task<DailyFinancialReportDto> GetDailyFinancialReportAsync(
        DateOnly businessDate,
        CancellationToken cancellationToken)
    {
        if (dbContext.Database.IsSqlServer())
        {
            await using var tx = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            await AppLockHelper.AcquireSharedTransactionLockAsync(
                dbContext,
                AppLockResources.DailySession(businessDate),
                cancellationToken);

            var report = await BuildDailyInternalAsync(businessDate, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return report;
        }

        return await BuildDailyInternalAsync(businessDate, cancellationToken);
    }

    public async Task<PeriodFinancialReportDto> GetPeriodFinancialReportAsync(
        PeriodFinancialReportQueryDto query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (fromDate, toDate) = ValidateBoundedDateRange(query.FromDate, query.ToDate);

        if (dbContext.Database.IsSqlServer())
        {
            await using var tx = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            var mutableResourcesToLock = await dbContext.DailySessions
                .AsNoTracking()
                .Where(s => s.BusinessDate >= fromDate
                    && s.BusinessDate <= toDate
                    && s.Status != DailySessionStatus.Completed)
                .OrderBy(s => s.BusinessDate)
                .Select(s => AppLockResources.DailySession(s.BusinessDate))
                .ToListAsync(cancellationToken);

            await AppLockHelper.AcquireSharedTransactionLocksAsync(
                dbContext,
                mutableResourcesToLock,
                cancellationToken);

            var report = await BuildPeriodInternalAsync(fromDate, toDate, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return report;
        }

        return await BuildPeriodInternalAsync(fromDate, toDate, cancellationToken);
    }

    public async Task<PagedResponseDto<EmployeeParticipationReportItemDto>> GetEmployeeParticipationReportAsync(
        EmployeeParticipationQueryDto query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (fromDate, toDate) = ValidateBoundedDateRange(query.FromDate, query.ToDate);
        ValidatePaging(query.Page, query.PageSize);

        if (dbContext.Database.IsSqlServer())
        {
            await using var tx = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            var mutableResourcesToLock = await dbContext.DailySessions
                .AsNoTracking()
                .Where(s => s.BusinessDate >= fromDate
                    && s.BusinessDate <= toDate
                    && s.Status != DailySessionStatus.Completed)
                .OrderBy(s => s.BusinessDate)
                .Select(s => AppLockResources.DailySession(s.BusinessDate))
                .ToListAsync(cancellationToken);

            await AppLockHelper.AcquireSharedTransactionLocksAsync(
                dbContext,
                mutableResourcesToLock,
                cancellationToken);

            var report = await BuildParticipationInternalAsync(fromDate, toDate, query, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return report;
        }

        return await BuildParticipationInternalAsync(fromDate, toDate, query, cancellationToken);
    }

    private async Task<DailyFinancialReportDto> BuildDailyInternalAsync(
        DateOnly businessDate,
        CancellationToken cancellationToken)
    {
        var session = await dbContext.DailySessions
            .AsNoTracking()
            .Where(s => s.BusinessDate == businessDate)
            .Select(s => new ReportSessionRow(
                s.Id,
                s.BusinessDate,
                s.Status,
                s.RestaurantName,
                s.BasicBudget,
                s.AllowedBudgetExcess,
                s.DeliveryFee))
            .FirstOrDefaultAsync(cancellationToken);

        if (session is null)
        {
            return ReportFinancialProjection.BuildDailyReport(
                businessDate,
                session: null,
                eligibleEmployeesCount: 0,
                orders: [],
                approvalsByOrder: new Dictionary<int, IReadOnlyList<ReportApprovalRow>>(),
                paymentsByOrder: new Dictionary<int, IReadOnlyList<OrderPaymentLedgerRow>>());
        }

        var eligibleCount = await dbContext.DailyParticipants
            .AsNoTracking()
            .CountAsync(p => p.DailySessionId == session.Id, cancellationToken);

        var orders = await LoadOrdersForSessionsAsync([session.Id], cancellationToken);
        var orderIds = orders.Select(o => o.OrderId).ToArray();
        var (approvalsByOrder, paymentsByOrder) = await LoadApprovalsAndPaymentsAsync(orderIds, cancellationToken);

        return ReportFinancialProjection.BuildDailyReport(
            businessDate,
            session,
            eligibleCount,
            orders,
            approvalsByOrder,
            paymentsByOrder);
    }

    private async Task<PeriodFinancialReportDto> BuildPeriodInternalAsync(
        DateOnly fromDate,
        DateOnly toDate,
        CancellationToken cancellationToken)
    {
        var sessions = await dbContext.DailySessions
            .AsNoTracking()
            .Where(s => s.BusinessDate >= fromDate && s.BusinessDate <= toDate)
            .OrderBy(s => s.BusinessDate)
            .Select(s => new ReportSessionRow(
                s.Id,
                s.BusinessDate,
                s.Status,
                s.RestaurantName,
                s.BasicBudget,
                s.AllowedBudgetExcess,
                s.DeliveryFee))
            .ToListAsync(cancellationToken);

        if (sessions.Count == 0)
        {
            return ReportFinancialProjection.BuildPeriodReport(
                fromDate,
                toDate,
                sessions,
                new Dictionary<int, int>(),
                new Dictionary<int, IReadOnlyList<ReportOrderRow>>(),
                new Dictionary<int, IReadOnlyList<ReportApprovalRow>>(),
                new Dictionary<int, IReadOnlyList<OrderPaymentLedgerRow>>());
        }

        var sessionIds = sessions.Select(s => s.Id).ToArray();

        var eligibleCountBySession = await dbContext.DailyParticipants
            .AsNoTracking()
            .Where(p => sessionIds.Contains(p.DailySessionId))
            .GroupBy(p => p.DailySessionId)
            .Select(g => new { DailySessionId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.DailySessionId, x => x.Count, cancellationToken);

        var orders = await LoadOrdersForSessionsAsync(sessionIds, cancellationToken);
        var orderIds = orders.Select(o => o.OrderId).ToArray();
        var (approvalsByOrder, paymentsByOrder) = await LoadApprovalsAndPaymentsAsync(orderIds, cancellationToken);

        var ordersBySession = orders
            .GroupBy(o => o.DailySessionId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<ReportOrderRow>)g.ToList());

        return ReportFinancialProjection.BuildPeriodReport(
            fromDate,
            toDate,
            sessions,
            eligibleCountBySession,
            ordersBySession,
            approvalsByOrder,
            paymentsByOrder);
    }

    private async Task<PagedResponseDto<EmployeeParticipationReportItemDto>> BuildParticipationInternalAsync(
        DateOnly fromDate,
        DateOnly toDate,
        EmployeeParticipationQueryDto query,
        CancellationToken cancellationToken)
    {
        var sessions = await dbContext.DailySessions
            .AsNoTracking()
            .Where(s => s.BusinessDate >= fromDate && s.BusinessDate <= toDate)
            .OrderBy(s => s.BusinessDate)
            .Select(s => new ReportSessionRow(
                s.Id,
                s.BusinessDate,
                s.Status,
                s.RestaurantName,
                s.BasicBudget,
                s.AllowedBudgetExcess,
                s.DeliveryFee))
            .ToListAsync(cancellationToken);

        if (sessions.Count == 0)
        {
            return PagedResponseDto<EmployeeParticipationReportItemDto>.Create([], query.Page, query.PageSize, 0);
        }

        var sessionIds = sessions.Select(s => s.Id).ToArray();

        var participantsQuery = dbContext.DailyParticipants
            .AsNoTracking()
            .Where(p => sessionIds.Contains(p.DailySessionId));

        if (query.UserId.HasValue)
        {
            participantsQuery = participantsQuery.Where(p => p.UserId == query.UserId.Value);
        }

        var participants = await participantsQuery
            .Select(p => new ReportParticipantRow(
                p.Id,
                p.DailySessionId,
                p.DailySession.BusinessDate,
                p.UserId,
                p.User.FullName,
                p.User.IsActive))
            .ToListAsync(cancellationToken);

        if (participants.Count == 0)
        {
            return PagedResponseDto<EmployeeParticipationReportItemDto>.Create([], query.Page, query.PageSize, 0);
        }

        var orders = await LoadOrdersForSessionsAsync(sessionIds, cancellationToken);
        var orderIds = orders.Select(o => o.OrderId).ToArray();
        var (approvalsByOrder, paymentsByOrder) = await LoadApprovalsAndPaymentsAsync(orderIds, cancellationToken);

        return ReportFinancialProjection.BuildEmployeeParticipation(
            sessions,
            participants,
            orders,
            approvalsByOrder,
            paymentsByOrder,
            query.HasOutstandingExcessOnly,
            query.Page,
            query.PageSize);
    }

    private async Task<List<ReportOrderRow>> LoadOrdersForSessionsAsync(
        IReadOnlyCollection<int> sessionIds,
        CancellationToken cancellationToken) =>
        await dbContext.Orders
            .AsNoTracking()
            .Where(o => sessionIds.Contains(o.DailyParticipant.DailySessionId))
            .Select(o => new ReportOrderRow(
                o.Id,
                o.DailyParticipantId,
                o.DailyParticipant.DailySessionId,
                o.DailyParticipant.DailySession.BusinessDate,
                o.DailyParticipant.UserId,
                o.DailyParticipant.User.FullName,
                o.Status,
                o.OrderRevision,
                o.Items.Count(),
                o.Items.Sum(i => (decimal?)(i.Quantity * i.UnitPriceSnapshot)) ?? 0m,
                o.SubmittedAtUtc))
            .ToListAsync(cancellationToken);

    private async Task<(
        Dictionary<int, IReadOnlyList<ReportApprovalRow>> ApprovalsByOrder,
        Dictionary<int, IReadOnlyList<OrderPaymentLedgerRow>> PaymentsByOrder)> LoadApprovalsAndPaymentsAsync(
        IReadOnlyCollection<int> orderIds,
        CancellationToken cancellationToken)
    {
        if (orderIds.Count == 0)
        {
            return (
                new Dictionary<int, IReadOnlyList<ReportApprovalRow>>(),
                new Dictionary<int, IReadOnlyList<OrderPaymentLedgerRow>>());
        }

        var approvalsByOrder = (await dbContext.OrderApprovals
            .AsNoTracking()
            .Where(a => orderIds.Contains(a.OrderId))
            .Select(a => new ReportApprovalRow(
                a.Id,
                a.OrderId,
                a.OrderRevision,
                a.Decision,
                a.ReviewedByUserId,
                a.OrderTotalSnapshot,
                a.ExcessAmountSnapshot))
            .ToListAsync(cancellationToken))
            .GroupBy(a => a.OrderId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<ReportApprovalRow>)g.ToList());

        var paymentsByOrder = (await dbContext.OrderPayments
            .AsNoTracking()
            .Where(p => orderIds.Contains(p.OrderId))
            .Select(p => new OrderPaymentLedgerRow(
                p.Id,
                p.OrderId,
                p.OrderRevision,
                p.Amount,
                p.TransactionType,
                p.ReversedPaymentId,
                p.OccurredAtUtc))
            .ToListAsync(cancellationToken))
            .GroupBy(p => p.OrderId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<OrderPaymentLedgerRow>)g.ToList());

        return (approvalsByOrder, paymentsByOrder);
    }

    public static (DateOnly FromDate, DateOnly ToDate) ValidateBoundedDateRange(DateOnly? fromDate, DateOnly? toDate)
    {
        if (!fromDate.HasValue || !toDate.HasValue)
        {
            throw new AppValidationException("FromDate and ToDate are required.");
        }

        if (fromDate.Value > toDate.Value)
        {
            throw new AppValidationException("FromDate must be less than or equal to ToDate.");
        }

        var spanDays = toDate.Value.DayNumber - fromDate.Value.DayNumber + 1;
        if (spanDays > MaxReportRangeDays)
        {
            throw new AppValidationException(
                $"Report date range ({spanDays} days) cannot exceed {MaxReportRangeDays} days per request.");
        }

        return (fromDate.Value, toDate.Value);
    }

    private static void ValidatePaging(int page, int pageSize)
    {
        if (page < 1)
        {
            throw new AppValidationException("Page must be greater than or equal to 1.");
        }

        if (pageSize < 1 || pageSize > PaginationDefaults.MaxPageSize)
        {
            throw new AppValidationException($"PageSize must be between 1 and {PaginationDefaults.MaxPageSize}.");
        }
    }
}
