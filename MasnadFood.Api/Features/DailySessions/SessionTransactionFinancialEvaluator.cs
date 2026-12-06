using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.DailySessions;

public sealed record SingleSessionEvaluationResult(
    int ConfirmedOrdersCount,
    int PendingApprovalOrdersCount,
    int DraftOrdersCount,
    int RejectedOrdersCount,
    int CancelledOrdersCount,
    int UnpaidExcessOrdersCount,
    IReadOnlyList<int> UnpaidOrderIds,
    int PaidExcessOrdersCount,
    decimal TotalMealCost,
    decimal TotalCompanyFoodShare,
    decimal TotalEmployeeExcess,
    decimal TotalCollectedExcess,
    decimal TotalOutstandingExcess,
    IReadOnlyList<ConfirmedOrderFingerprintInput> ConfirmedFingerprints,
    RestaurantAggregationResult Aggregation);

/// <summary>
/// Shared single-session evaluator that loads orders, item snapshots, approvals, and payments
/// using no-tracking queries (safe inside or outside active SQL Server transactions), enforces
/// <see cref="ApprovalIntegrityEvaluator"/> and <see cref="OrderPaymentLedgerEvaluator"/> invariants,
/// and computes canonical restaurant aggregation using <see cref="RestaurantOrderAggregator"/>.
/// </summary>
public static class SessionTransactionFinancialEvaluator
{
    public static async Task<SingleSessionEvaluationResult> EvaluateAsync(
        ApplicationDbContext dbContext,
        int dailySessionId,
        decimal basicBudget,
        decimal allowedBudgetExcess,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        var orderRows = await dbContext.Orders
            .AsNoTracking()
            .Where(o => o.DailyParticipant.DailySessionId == dailySessionId)
            .Select(o => new
            {
                o.Id,
                o.OrderRevision,
                o.Status,
                Items = o.Items.Select(i => new
                {
                    i.FoodItemId,
                    i.FoodItemNameSnapshot,
                    i.UnitSnapshot,
                    i.UnitPriceSnapshot,
                    i.Quantity
                }).ToList()
            })
            .ToListAsync(cancellationToken);

        if (orderRows.Count == 0)
        {
            return new SingleSessionEvaluationResult(
                ConfirmedOrdersCount: 0,
                PendingApprovalOrdersCount: 0,
                DraftOrdersCount: 0,
                RejectedOrdersCount: 0,
                CancelledOrdersCount: 0,
                UnpaidExcessOrdersCount: 0,
                UnpaidOrderIds: Array.Empty<int>(),
                PaidExcessOrdersCount: 0,
                TotalMealCost: 0m,
                TotalCompanyFoodShare: 0m,
                TotalEmployeeExcess: 0m,
                TotalCollectedExcess: 0m,
                TotalOutstandingExcess: 0m,
                ConfirmedFingerprints: Array.Empty<ConfirmedOrderFingerprintInput>(),
                Aggregation: new RestaurantAggregationResult([], 0m));
        }

        var orderIds = orderRows.Select(o => o.Id).ToArray();

        var approvalsByOrder = (await dbContext.OrderApprovals
            .AsNoTracking()
            .Where(a => orderIds.Contains(a.OrderId))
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
            .ToDictionary(g => g.Key, g => g.ToList());

        var confirmedCount = 0;
        var pendingApprovalCount = 0;
        var draftCount = 0;
        var rejectedCount = 0;
        var cancelledCount = 0;
        var unpaidExcessCount = 0;
        var paidExcessCount = 0;
        var unpaidOrderIds = new List<int>();

        decimal totalCompanyFoodShare = 0m;
        decimal totalEmployeeExcess = 0m;
        decimal totalCollectedExcess = 0m;

        var confirmedItemInputs = new List<ConfirmedOrderItemAggregationInput>();
        var confirmedFingerprints = new List<ConfirmedOrderFingerprintInput>();

        foreach (var order in orderRows.OrderBy(o => o.Id))
        {
            var approvals = approvalsByOrder.GetValueOrDefault(order.Id) ?? [];
            var payments = paymentsByOrder.GetValueOrDefault(order.Id) ?? [];

            decimal orderTotal = 0m;
            if (order.Items.Count > 0)
            {
                var calc = BudgetCalculator.Calculate(
                    order.Items.Select(i => new BudgetOrderLine(i.Quantity, i.UnitPriceSnapshot)).ToArray(),
                    basicBudget,
                    allowedBudgetExcess);
                orderTotal = calc.OrderTotal;
            }

            var approvalCheck = ApprovalIntegrityEvaluator.Evaluate(
                order.Status,
                order.OrderRevision,
                order.Items.Count,
                orderTotal,
                basicBudget,
                allowedBudgetExcess,
                approvals,
                hasPayments: payments.Count > 0);

            if (!approvalCheck.IsConsistent)
            {
                throw new ConflictException(
                    ApiErrorCodes.FinancialLedgerInconsistent,
                    $"Financial approval integrity inconsistency detected on order '{order.Id}' ({approvalCheck.DiagnosticReason ?? "invalid state"}).");
            }

            switch (order.Status)
            {
                case OrderStatus.Draft:
                    draftCount++;
                    continue;
                case OrderStatus.PendingApproval:
                    pendingApprovalCount++;
                    continue;
                case OrderStatus.Rejected:
                    rejectedCount++;
                    continue;
                case OrderStatus.Cancelled:
                    cancelledCount++;
                    continue;
                case OrderStatus.Confirmed:
                    confirmedCount++;
                    break;
                default:
                    throw new ConflictException(
                        ApiErrorCodes.FinancialLedgerInconsistent,
                        $"Unsupported order status '{order.Status}' on order '{order.Id}'.");
            }

            var (companyShare, _) = BudgetCalculator.CalculateShares(orderTotal, basicBudget);
            var employeeShare = approvalCheck.AuthoritativeEmployeeShare;

            checked
            {
                totalCompanyFoodShare += companyShare;
                totalEmployeeExcess += employeeShare;
            }

            var ledgerCheck = OrderPaymentLedgerEvaluator.Evaluate(
                order.OrderRevision,
                employeeShare,
                payments,
                expectedOrderId: order.Id);

            if (!ledgerCheck.IsConsistent)
            {
                throw new ConflictException(
                    ApiErrorCodes.FinancialLedgerInconsistent,
                    $"Payment ledger inconsistency detected on confirmed order '{order.Id}'.");
            }

            if (employeeShare > 0m)
            {
                if (ledgerCheck.HasValidActiveCollection)
                {
                    paidExcessCount++;
                    checked
                    {
                        totalCollectedExcess += employeeShare;
                    }
                }
                else
                {
                    unpaidExcessCount++;
                    unpaidOrderIds.Add(order.Id);
                }
            }

            int? approvedApprovalId = null;
            if (approvalCheck.HasValidApprovedExcess)
            {
                approvedApprovalId = approvals
                    .Single(a => a.OrderRevision == order.OrderRevision && a.Decision == ApprovalDecision.Approved)
                    .Id;
            }

            confirmedFingerprints.Add(new ConfirmedOrderFingerprintInput(
                order.Id,
                order.OrderRevision,
                approvedApprovalId));

            foreach (var item in order.Items)
            {
                confirmedItemInputs.Add(new ConfirmedOrderItemAggregationInput(
                    order.Id,
                    order.OrderRevision,
                    item.FoodItemId,
                    item.FoodItemNameSnapshot,
                    item.UnitSnapshot,
                    item.UnitPriceSnapshot,
                    item.Quantity));
            }
        }

        var aggregation = RestaurantOrderAggregator.Aggregate(confirmedItemInputs);
        var totalMealCost = checked(totalCompanyFoodShare + totalEmployeeExcess);
        if (aggregation.TotalMealCost != totalMealCost)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                "Aggregated restaurant total diverged from confirmed order meal sum.");
        }

        var totalOutstandingExcess = checked(totalEmployeeExcess - totalCollectedExcess);

        return new SingleSessionEvaluationResult(
            ConfirmedOrdersCount: confirmedCount,
            PendingApprovalOrdersCount: pendingApprovalCount,
            DraftOrdersCount: draftCount,
            RejectedOrdersCount: rejectedCount,
            CancelledOrdersCount: cancelledCount,
            UnpaidExcessOrdersCount: unpaidExcessCount,
            UnpaidOrderIds: unpaidOrderIds,
            PaidExcessOrdersCount: paidExcessCount,
            TotalMealCost: totalMealCost,
            TotalCompanyFoodShare: totalCompanyFoodShare,
            TotalEmployeeExcess: totalEmployeeExcess,
            TotalCollectedExcess: totalCollectedExcess,
            TotalOutstandingExcess: totalOutstandingExcess,
            ConfirmedFingerprints: confirmedFingerprints,
            Aggregation: aggregation);
    }
}

