using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.DailySessions;

public sealed record SessionFinancialSummary(
    int DailySessionId,
    int ParticipantsCount,
    int ConfirmedOrdersCount,
    int PendingApprovalOrdersCount,
    int DraftOrdersCount,
    int RejectedOrdersCount,
    int CancelledOrdersCount,
    int UnpaidExcessOrdersCount,
    int PaidExcessOrdersCount,
    int InconsistentLedgerOrdersCount,
    decimal TotalMealCost,
    decimal TotalCompanyFoodShare,
    decimal TotalEmployeeExcess,
    decimal TotalCollectedExcess,
    decimal TotalOutstandingExcess,
    decimal? CompanyTotalCost,
    decimal? GrandTotal,
    bool IsLedgerConsistent,
    string? LedgerDiagnosticCode,
    bool CanExport,
    bool CanCompleteNormal,
    bool CanCompleteZeroOrder);

public sealed record SessionFinancialProjectionInput(
    int Id,
    DailySessionStatus Status,
    decimal BasicBudget,
    decimal AllowedBudgetExcess,
    decimal? DeliveryFee);

public interface IDailySessionFinancialProjection
{
    Task<IReadOnlyDictionary<int, SessionFinancialSummary>> ProjectForSessionsAsync(
        IReadOnlyList<SessionFinancialProjectionInput> sessions,
        CancellationToken cancellationToken);
}

/// <summary>
/// Computes read-side financial summaries and structural payment-ledger checks
/// strictly from confirmed orders, historical item price snapshots, and session budget snapshots.
/// </summary>
public sealed class DailySessionFinancialProjection(ApplicationDbContext dbContext)
    : IDailySessionFinancialProjection
{
    private sealed record OrderProjectionRow(
        int DailySessionId,
        int OrderId,
        int OrderRevision,
        OrderStatus Status,
        int ItemsCount,
        decimal OrderTotal);

    public async Task<IReadOnlyDictionary<int, SessionFinancialSummary>> ProjectForSessionsAsync(
        IReadOnlyList<SessionFinancialProjectionInput> sessions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (sessions.Count == 0)
        {
            return new Dictionary<int, SessionFinancialSummary>();
        }

        var sessionIds = sessions.Select(s => s.Id).Distinct().ToArray();

        var participantCounts = await dbContext.DailyParticipants
            .AsNoTracking()
            .Where(p => sessionIds.Contains(p.DailySessionId))
            .GroupBy(p => p.DailySessionId)
            .Select(g => new { DailySessionId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.DailySessionId, x => x.Count, cancellationToken);

        var orderRows = await dbContext.Orders
            .AsNoTracking()
            .Where(o => sessionIds.Contains(o.DailyParticipant.DailySessionId))
            .Select(o => new OrderProjectionRow(
                o.DailyParticipant.DailySessionId,
                o.Id,
                o.OrderRevision,
                o.Status,
                o.Items.Count(),
                o.Items.Sum(i => (decimal?)(i.Quantity * i.UnitPriceSnapshot)) ?? 0m))
            .ToListAsync(cancellationToken);

        var allOrderIds = orderRows.Select(o => o.OrderId).Distinct().ToArray();

        var approvalsByOrder = allOrderIds.Length == 0
            ? new Dictionary<int, List<OrderApprovalIntegrityRow>>()
            : (await dbContext.OrderApprovals
                .AsNoTracking()
                .Where(a => allOrderIds.Contains(a.OrderId))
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
                .GroupBy(a => a.OrderId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.Row).ToList());

        var paymentsByOrder = allOrderIds.Length == 0
            ? new Dictionary<int, List<OrderPaymentLedgerRow>>()
            : (await dbContext.OrderPayments
                .AsNoTracking()
                .Where(p => allOrderIds.Contains(p.OrderId))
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
                .ToDictionary(g => g.Key, g => g.ToList());

        var ordersBySession = orderRows
            .GroupBy(o => o.DailySessionId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var result = new Dictionary<int, SessionFinancialSummary>(sessions.Count);

        foreach (var session in sessions)
        {
            var participantsCount = participantCounts.GetValueOrDefault(session.Id, 0);
            var sessionOrders = ordersBySession.GetValueOrDefault(session.Id) ?? [];

            var confirmedCount = 0;
            var pendingApprovalCount = 0;
            var draftCount = 0;
            var rejectedCount = 0;
            var cancelledCount = 0;

            var unpaidExcessCount = 0;
            var paidExcessCount = 0;
            var inconsistentLedgerCount = 0;

            decimal totalCompanyFoodShare = 0m;
            decimal totalEmployeeExcess = 0m;
            decimal totalCollectedExcess = 0m;

            foreach (var order in sessionOrders)
            {
                var orderApprovals = approvalsByOrder.GetValueOrDefault(order.OrderId) ?? [];
                var orderPayments = paymentsByOrder.GetValueOrDefault(order.OrderId) ?? [];
                var approvalCheck = ApprovalIntegrityEvaluator.Evaluate(
                    order.Status,
                    order.OrderRevision,
                    order.ItemsCount,
                    order.OrderTotal,
                    session.BasicBudget,
                    session.AllowedBudgetExcess,
                    orderApprovals,
                    hasPayments: orderPayments.Count > 0);

                switch (order.Status)
                {
                    case OrderStatus.Draft:
                        draftCount++;
                        if (!approvalCheck.IsConsistent) inconsistentLedgerCount++;
                        continue;
                    case OrderStatus.PendingApproval:
                        pendingApprovalCount++;
                        if (!approvalCheck.IsConsistent) inconsistentLedgerCount++;
                        continue;
                    case OrderStatus.Rejected:
                        rejectedCount++;
                        if (!approvalCheck.IsConsistent) inconsistentLedgerCount++;
                        continue;
                    case OrderStatus.Cancelled:
                        cancelledCount++;
                        if (!approvalCheck.IsConsistent) inconsistentLedgerCount++;
                        continue;
                    case OrderStatus.Confirmed:
                        confirmedCount++;
                        break;
                    default:
                        inconsistentLedgerCount++;
                        continue;
                }

                if (!approvalCheck.IsConsistent)
                {
                    // Never classify Confirmed orders with missing/mismatched excess approval as valid collectible obligations.
                    inconsistentLedgerCount++;
                    continue;
                }

                var (companyShare, _) = BudgetCalculator.CalculateShares(order.OrderTotal, session.BasicBudget);
                var employeeShare = approvalCheck.AuthoritativeEmployeeShare;

                totalCompanyFoodShare += companyShare;
                totalEmployeeExcess += employeeShare;

                var ledgerCheck = OrderPaymentLedgerEvaluator.Evaluate(order.OrderRevision, employeeShare, orderPayments, expectedOrderId: order.OrderId);

                if (!ledgerCheck.IsConsistent)
                {
                    // Do not classify inconsistent ledger rows as Paid or Unpaid.
                    inconsistentLedgerCount++;
                    continue;
                }

                if (employeeShare > 0m)
                {
                    if (ledgerCheck.HasValidActiveCollection)
                    {
                        paidExcessCount++;
                        totalCollectedExcess += employeeShare;
                    }
                    else
                    {
                        unpaidExcessCount++;
                    }
                }
            }

            var totalMealCost = totalCompanyFoodShare + totalEmployeeExcess;
            var isLedgerConsistent = inconsistentLedgerCount == 0;

            // Never surface partial collected excess figures when any confirmed order has an inconsistent ledger.
            if (!isLedgerConsistent)
            {
                totalCollectedExcess = 0m;
            }

            var totalOutstandingExcess = isLedgerConsistent
                ? totalEmployeeExcess - totalCollectedExcess
                : totalEmployeeExcess;

            decimal? companyTotalCost = session.DeliveryFee.HasValue
                ? totalCompanyFoodShare + session.DeliveryFee.Value
                : null;
            decimal? grandTotal = session.DeliveryFee.HasValue
                ? totalMealCost + session.DeliveryFee.Value
                : null;

            var canExport = session.Status == DailySessionStatus.Closed
                && pendingApprovalCount == 0
                && confirmedCount > 0
                && isLedgerConsistent;

            var canCompleteNormal = session.Status == DailySessionStatus.Exported
                && pendingApprovalCount == 0
                && unpaidExcessCount == 0
                && isLedgerConsistent
                && totalOutstandingExcess == 0m;

            var canCompleteZeroOrder = session.Status == DailySessionStatus.Closed
                && confirmedCount == 0
                && pendingApprovalCount == 0
                && totalEmployeeExcess == 0m
                && isLedgerConsistent;

            result[session.Id] = new SessionFinancialSummary(
                DailySessionId: session.Id,
                ParticipantsCount: participantsCount,
                ConfirmedOrdersCount: confirmedCount,
                PendingApprovalOrdersCount: pendingApprovalCount,
                DraftOrdersCount: draftCount,
                RejectedOrdersCount: rejectedCount,
                CancelledOrdersCount: cancelledCount,
                UnpaidExcessOrdersCount: unpaidExcessCount,
                PaidExcessOrdersCount: paidExcessCount,
                InconsistentLedgerOrdersCount: inconsistentLedgerCount,
                TotalMealCost: totalMealCost,
                TotalCompanyFoodShare: totalCompanyFoodShare,
                TotalEmployeeExcess: totalEmployeeExcess,
                TotalCollectedExcess: totalCollectedExcess,
                TotalOutstandingExcess: totalOutstandingExcess,
                CompanyTotalCost: companyTotalCost,
                GrandTotal: grandTotal,
                IsLedgerConsistent: isLedgerConsistent,
                LedgerDiagnosticCode: isLedgerConsistent ? null : ApiErrorCodes.FinancialLedgerInconsistent,
                CanExport: canExport,
                CanCompleteNormal: canCompleteNormal,
                CanCompleteZeroOrder: canCompleteZeroOrder);
        }

        return result;
    }
}
