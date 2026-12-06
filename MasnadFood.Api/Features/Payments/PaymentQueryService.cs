using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Payments;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.Payments;

public sealed class PaymentQueryService(
    ApplicationDbContext dbContext,
    IDailySessionFinancialProjection sessionFinancialProjection,
    TimeProvider timeProvider) : IPaymentQueryService
{
    private sealed record ExcessCandidateOrderRow(
        int OrderId,
        int OrderRevision,
        Guid EmployeeUserId,
        string EmployeeFullNameSnapshot,
        byte[] OrderRowVersion,
        int ItemsCount,
        decimal OrderTotal);

    public async Task<DailySessionCollectionsDto> GetDailySessionCollectionsAsync(
        int dailySessionId,
        DailySessionCollectionsQueryDto query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var session = await dbContext.DailySessions
            .AsNoTracking()
            .Where(s => s.Id == dailySessionId)
            .Select(s => new
            {
                s.Id,
                s.BusinessDate,
                s.Status,
                s.BasicBudget,
                s.AllowedBudgetExcess,
                s.ClosingTime,
                s.DeliveryFee
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (session is null)
        {
            throw new ResourceNotFoundException($"Daily session '{dailySessionId}' was not found.");
        }

        var financials = await sessionFinancialProjection.ProjectForSessionsAsync(
            [new SessionFinancialProjectionInput(session.Id, session.Status, session.BasicBudget, session.AllowedBudgetExcess, session.DeliveryFee)],
            cancellationToken);

        var sessionFinance = financials[session.Id];
        if (!sessionFinance.IsLedgerConsistent)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Financial integrity inconsistency detected on daily session '{session.Id}' ({sessionFinance.InconsistentLedgerOrdersCount} affected order(s)).");
        }

        var companyNow = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);
        var orderingWindowEnded = companyNow.BusinessDate > session.BusinessDate
            || (companyNow.BusinessDate == session.BusinessDate && companyNow.LocalTime >= session.ClosingTime);

        var excessOrders = await dbContext.Orders
            .AsNoTracking()
            .Where(o => o.DailyParticipant.DailySessionId == session.Id
                        && o.Status == OrderStatus.Confirmed
                        && (o.Items.Sum(i => (decimal?)(i.Quantity * i.UnitPriceSnapshot)) ?? 0m) > session.BasicBudget)
            .OrderBy(o => o.Id)
            .Select(o => new ExcessCandidateOrderRow(
                o.Id,
                o.OrderRevision,
                o.DailyParticipant.UserId,
                o.DailyParticipant.EmployeeFullNameSnapshot,
                o.RowVersion,
                o.Items.Count(),
                o.Items.Sum(i => (decimal?)(i.Quantity * i.UnitPriceSnapshot)) ?? 0m))
            .ToListAsync(cancellationToken);

        List<DailySessionCollectionItemDto> filteredItems;

        if (excessOrders.Count == 0 || query.PaymentStatus == ExcessPaymentStatus.NotRequired)
        {
            filteredItems = [];
        }
        else
        {
            var excessOrderIds = excessOrders.Select(o => o.OrderId).ToArray();

            var approvalsByOrder = (await dbContext.OrderApprovals
                .AsNoTracking()
                .Where(a => excessOrderIds.Contains(a.OrderId))
                .Select(a => new
                {
                    a.OrderId,
                    Row = new OrderApprovalIntegrityRow(a.Id, a.OrderRevision, a.Decision, a.OrderTotalSnapshot, a.ExcessAmountSnapshot)
                })
                .ToListAsync(cancellationToken))
                .GroupBy(a => a.OrderId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.Row).ToList());

            var paymentsByOrder = (await dbContext.OrderPayments
                .AsNoTracking()
                .Where(p => excessOrderIds.Contains(p.OrderId))
                .Select(p => new OrderPaymentLedgerRow(p.Id, p.OrderId, p.OrderRevision, p.Amount, p.TransactionType, p.ReversedPaymentId, p.OccurredAtUtc))
                .ToListAsync(cancellationToken))
                .GroupBy(p => p.OrderId)
                .ToDictionary(g => g.Key, g => g.ToList());

            filteredItems = new List<DailySessionCollectionItemDto>(excessOrders.Count);
            foreach (var row in excessOrders)
            {
                var approvals = approvalsByOrder.GetValueOrDefault(row.OrderId) ?? [];
                var payments = paymentsByOrder.GetValueOrDefault(row.OrderId) ?? [];

                // Evaluate via shared financial & approval projection without duplicating logic.
                var projected = OrderFinancialProjection.Build(
                    orderId: row.OrderId,
                    orderStatus: OrderStatus.Confirmed,
                    orderRevision: row.OrderRevision,
                    sessionStatus: session.Status,
                    basicBudget: session.BasicBudget,
                    allowedBudgetExcess: session.AllowedBudgetExcess,
                    lines: [new BudgetOrderLine(1, row.OrderTotal)],
                    payments: payments,
                    approvals: approvals,
                    orderingWindowEnded: orderingWindowEnded);

                var status = projected.SummaryExcessPaymentStatus!.Value;
                if (query.PaymentStatus.HasValue && query.PaymentStatus.Value != status)
                {
                    continue;
                }

                filteredItems.Add(new DailySessionCollectionItemDto(
                    OrderId: row.OrderId,
                    OrderRevision: row.OrderRevision,
                    EmployeeUserId: row.EmployeeUserId,
                    EmployeeFullNameSnapshot: row.EmployeeFullNameSnapshot,
                    OrderTotal: row.OrderTotal,
                    CompanyShare: projected.FinancialSummary.CompanyShare,
                    EmployeeShare: projected.FinancialSummary.EmployeeShare,
                    ExcessPaymentStatus: status,
                    CollectedExcessAmount: projected.SummaryCollectedExcessAmount,
                    OutstandingExcessAmount: projected.SummaryOutstandingExcessAmount,
                    CollectedAtUtc: projected.FinancialSummary.CollectedAtUtc,
                    ActiveCollectionPaymentId: projected.ActiveCollectionPaymentId,
                    CanCollect: projected.FinancialSummary.CanCollect,
                    CanReverse: projected.FinancialSummary.CanReverse,
                    OrderRowVersion: Convert.ToBase64String(row.OrderRowVersion)));
            }
        }

        var pageItems = filteredItems
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToArray();

        return new DailySessionCollectionsDto(
            DailySessionId: session.Id,
            BusinessDate: session.BusinessDate,
            SessionStatus: session.Status,
            OrderingWindowEnded: orderingWindowEnded,
            TotalMealCost: sessionFinance.TotalMealCost,
            TotalCompanyFoodShare: sessionFinance.TotalCompanyFoodShare,
            TotalEmployeeExcess: sessionFinance.TotalEmployeeExcess,
            TotalCollectedExcess: sessionFinance.TotalCollectedExcess,
            TotalOutstandingExcess: sessionFinance.TotalOutstandingExcess,
            EmployeesWithOutstandingExcessCount: sessionFinance.UnpaidExcessOrdersCount,
            CurrencyCode: SystemDefaults.CurrencyCode,
            Orders: PagedResponseDto<DailySessionCollectionItemDto>.Create(
                pageItems,
                query.Page,
                query.PageSize,
                filteredItems.Count));
    }

    public async Task<PagedResponseDto<OrderPaymentLedgerItemDto>> GetLedgerHistoryAsync(
        OrderPaymentsQueryDto query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var filtered = dbContext.OrderPayments.AsNoTracking();

        if (query.DailySessionId.HasValue)
        {
            filtered = filtered.Where(p => p.Order.DailyParticipant.DailySessionId == query.DailySessionId.Value);
        }

        if (query.BusinessDate.HasValue)
        {
            filtered = filtered.Where(p => p.Order.DailyParticipant.DailySession.BusinessDate == query.BusinessDate.Value);
        }

        if (query.OrderId.HasValue)
        {
            filtered = filtered.Where(p => p.OrderId == query.OrderId.Value);
        }

        if (query.PerformedByUserId.HasValue)
        {
            filtered = filtered.Where(p => p.PerformedByUserId == query.PerformedByUserId.Value);
        }

        if (query.TransactionType.HasValue)
        {
            filtered = filtered.Where(p => p.TransactionType == query.TransactionType.Value);
        }

        if (query.FromUtc.HasValue)
        {
            var fromUtc = query.FromUtc.Value.UtcDateTime;
            filtered = filtered.Where(p => p.OccurredAtUtc >= fromUtc);
        }

        if (query.ToUtc.HasValue)
        {
            var toUtc = query.ToUtc.Value.UtcDateTime;
            filtered = filtered.Where(p => p.OccurredAtUtc <= toUtc);
        }

        var totalCount = await filtered.CountAsync(cancellationToken);
        if (totalCount == 0)
        {
            return PagedResponseDto<OrderPaymentLedgerItemDto>.Create(
                Array.Empty<OrderPaymentLedgerItemDto>(),
                query.Page,
                query.PageSize,
                totalCount: 0);
        }

        var pageRows = await filtered
            .OrderByDescending(p => p.OccurredAtUtc)
            .ThenByDescending(p => p.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(p => new
            {
                p.Id,
                p.OperationId,
                DailySessionId = p.Order.DailyParticipant.DailySessionId,
                BusinessDate = p.Order.DailyParticipant.DailySession.BusinessDate,
                p.OrderId,
                p.OrderRevision,
                EmployeeUserId = p.Order.DailyParticipant.UserId,
                EmployeeFullNameSnapshot = p.Order.DailyParticipant.EmployeeFullNameSnapshot,
                p.Amount,
                p.TransactionType,
                p.ReversedPaymentId,
                p.PerformedByUserId,
                PerformedByFullName = p.PerformedByUser.FullName,
                p.OccurredAtUtc,
                p.Note
            })
            .ToListAsync(cancellationToken);

        var distinctOrderIds = pageRows.Select(r => r.OrderId).Distinct().ToArray();

        var representedOrders = await dbContext.Orders
            .AsNoTracking()
            .Where(o => distinctOrderIds.Contains(o.Id))
            .Select(o => new
            {
                o.Id,
                o.Status,
                o.OrderRevision,
                SessionStatus = o.DailyParticipant.DailySession.Status,
                o.DailyParticipant.DailySession.BasicBudget,
                o.DailyParticipant.DailySession.AllowedBudgetExcess,
                Lines = o.Items.Select(i => new BudgetOrderLine(i.Quantity, i.UnitPriceSnapshot)).ToList()
            })
            .ToDictionaryAsync(o => o.Id, cancellationToken);

        var representedApprovals = (await dbContext.OrderApprovals
            .AsNoTracking()
            .Where(a => distinctOrderIds.Contains(a.OrderId))
            .Select(a => new
            {
                a.OrderId,
                Row = new OrderApprovalIntegrityRow(
                    a.Id,
                    a.OrderRevision,
                    a.Decision,
                    a.OrderTotalSnapshot,
                    a.ExcessAmountSnapshot)
            })
            .ToListAsync(cancellationToken))
            .GroupBy(x => x.OrderId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<OrderApprovalIntegrityRow>)g.Select(x => x.Row).ToList());

        var representedPayments = (await dbContext.OrderPayments
            .AsNoTracking()
            .Where(p => distinctOrderIds.Contains(p.OrderId))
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

        var reversedCollectionIds = new HashSet<int>();
        foreach (var orderId in distinctOrderIds)
        {
            if (!representedOrders.TryGetValue(orderId, out var ord))
            {
                throw new ConflictException(
                    ApiErrorCodes.FinancialLedgerInconsistent,
                    $"Payment ledger references missing order '{orderId}'.");
            }

            var approvals = representedApprovals.TryGetValue(orderId, out var a) ? a : Array.Empty<OrderApprovalIntegrityRow>();
            var payments = representedPayments.TryGetValue(orderId, out var pList) ? pList : Array.Empty<OrderPaymentLedgerRow>();

            _ = OrderFinancialProjection.Build(
                orderId: ord.Id,
                orderStatus: ord.Status,
                orderRevision: ord.OrderRevision,
                sessionStatus: ord.SessionStatus,
                basicBudget: ord.BasicBudget,
                allowedBudgetExcess: ord.AllowedBudgetExcess,
                lines: ord.Lines,
                payments: payments,
                approvals: approvals,
                orderingWindowEnded: true);

            foreach (var p in payments)
            {
                if (p.TransactionType == PaymentTransactionType.Reversal && p.ReversedPaymentId.HasValue)
                {
                    reversedCollectionIds.Add(p.ReversedPaymentId.Value);
                }
            }
        }

        var items = pageRows
            .Select(p => new OrderPaymentLedgerItemDto(
                Id: p.Id,
                OperationId: p.OperationId,
                DailySessionId: p.DailySessionId,
                BusinessDate: p.BusinessDate,
                OrderId: p.OrderId,
                OrderRevision: p.OrderRevision,
                EmployeeUserId: p.EmployeeUserId,
                EmployeeFullNameSnapshot: p.EmployeeFullNameSnapshot,
                Amount: p.Amount,
                TransactionType: p.TransactionType,
                ReversedPaymentId: p.ReversedPaymentId,
                IsReversed: p.TransactionType == PaymentTransactionType.Collection && reversedCollectionIds.Contains(p.Id),
                PerformedByUserId: p.PerformedByUserId,
                PerformedByFullName: p.PerformedByFullName,
                OccurredAtUtc: ContractValidationHelper.FromUtcDateTime(p.OccurredAtUtc),
                Note: p.Note))
            .ToArray();

        return PagedResponseDto<OrderPaymentLedgerItemDto>.Create(items, query.Page, query.PageSize, totalCount);
    }
}
