using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.Api.Features.Orders;

public sealed record OrderPaymentLedgerRow(
    int Id,
    int OrderId,
    int OrderRevision,
    decimal Amount,
    PaymentTransactionType TransactionType,
    int? ReversedPaymentId,
    DateTime OccurredAtUtc);

public readonly record struct OrderLedgerEvaluation(
    bool IsConsistent,
    bool HasValidActiveCollection,
    DateTime? ActiveCollectionCreatedAtUtc);

/// <summary>
/// Shared structural integrity verifier for append-only <c>OrderPayments</c> ledgers.
/// Reused by both <see cref="DailySessions.DailySessionFinancialProjection"/> and <see cref="OrderFinancialProjection"/>.
/// </summary>
public static class OrderPaymentLedgerEvaluator
{
    public static OrderLedgerEvaluation Evaluate(
        int currentOrderRevision,
        decimal expectedEmployeeShare,
        IReadOnlyList<OrderPaymentLedgerRow> payments)
    {
        if (payments.Count == 0)
        {
            return new OrderLedgerEvaluation(IsConsistent: true, HasValidActiveCollection: false, ActiveCollectionCreatedAtUtc: null);
        }

        // An order with zero approved excess must never carry collection or reversal transactions.
        if (expectedEmployeeShare <= 0m)
        {
            return new OrderLedgerEvaluation(IsConsistent: false, HasValidActiveCollection: false, ActiveCollectionCreatedAtUtc: null);
        }

        // All ledger entries for the current obligation must match the order's active revision.
        if (payments.Any(p => p.OrderRevision != currentOrderRevision))
        {
            return new OrderLedgerEvaluation(IsConsistent: false, HasValidActiveCollection: false, ActiveCollectionCreatedAtUtc: null);
        }

        var collections = new Dictionary<int, OrderPaymentLedgerRow>();
        var reversals = new List<OrderPaymentLedgerRow>();

        foreach (var p in payments)
        {
            if (p.Amount <= 0m)
            {
                return new OrderLedgerEvaluation(IsConsistent: false, HasValidActiveCollection: false, ActiveCollectionCreatedAtUtc: null);
            }

            switch (p.TransactionType)
            {
                case PaymentTransactionType.Collection when p.ReversedPaymentId is null:
                    collections[p.Id] = p;
                    break;
                case PaymentTransactionType.Reversal when p.ReversedPaymentId.HasValue:
                    reversals.Add(p);
                    break;
                default:
                    return new OrderLedgerEvaluation(IsConsistent: false, HasValidActiveCollection: false, ActiveCollectionCreatedAtUtc: null);
            }
        }

        var reversedTargetIds = new HashSet<int>();
        foreach (var rev in reversals)
        {
            var targetId = rev.ReversedPaymentId!.Value;
            if (!collections.TryGetValue(targetId, out var original))
            {
                return new OrderLedgerEvaluation(IsConsistent: false, HasValidActiveCollection: false, ActiveCollectionCreatedAtUtc: null);
            }

            if (rev.Amount != original.Amount || rev.OrderRevision != original.OrderRevision)
            {
                return new OrderLedgerEvaluation(IsConsistent: false, HasValidActiveCollection: false, ActiveCollectionCreatedAtUtc: null);
            }

            if (!reversedTargetIds.Add(targetId))
            {
                return new OrderLedgerEvaluation(IsConsistent: false, HasValidActiveCollection: false, ActiveCollectionCreatedAtUtc: null);
            }
        }

        var activeCollections = collections.Values
            .Where(c => !reversedTargetIds.Contains(c.Id))
            .ToArray();

        if (activeCollections.Length > 1)
        {
            return new OrderLedgerEvaluation(IsConsistent: false, HasValidActiveCollection: false, ActiveCollectionCreatedAtUtc: null);
        }

        if (activeCollections.Length == 1)
        {
            var active = activeCollections[0];
            if (active.Amount != expectedEmployeeShare)
            {
                return new OrderLedgerEvaluation(IsConsistent: false, HasValidActiveCollection: false, ActiveCollectionCreatedAtUtc: null);
            }

            return new OrderLedgerEvaluation(
                IsConsistent: true,
                HasValidActiveCollection: true,
                ActiveCollectionCreatedAtUtc: active.OccurredAtUtc);
        }

        return new OrderLedgerEvaluation(IsConsistent: true, HasValidActiveCollection: false, ActiveCollectionCreatedAtUtc: null);
    }
}

public sealed record ProjectedOrderFinance(
    OrderFinancialSummaryDto FinancialSummary,
    decimal SummaryEmployeeShare,
    ExcessPaymentStatus? SummaryExcessPaymentStatus,
    decimal SummaryCollectedExcessAmount,
    decimal SummaryOutstandingExcessAmount);

/// <summary>
/// Builds canonical <see cref="OrderFinancialSummaryDto"/> and summary financial fields
/// without exposing internal payment operation IDs or staff payment notes.
/// </summary>
public static class OrderFinancialProjection
{
    public static ProjectedOrderFinance Build(
        int orderId,
        OrderStatus orderStatus,
        int orderRevision,
        DailySessionStatus sessionStatus,
        decimal basicBudget,
        decimal allowedBudgetExcess,
        IReadOnlyList<BudgetOrderLine> lines,
        IReadOnlyList<OrderPaymentLedgerRow> payments,
        IReadOnlyList<OrderApprovalIntegrityRow> approvals)
    {
        var calc = BudgetCalculator.Calculate(lines, basicBudget, allowedBudgetExcess);
        var approvalCheck = ApprovalIntegrityEvaluator.Evaluate(
            orderStatus,
            orderRevision,
            lines.Count,
            calc.OrderTotal,
            basicBudget,
            allowedBudgetExcess,
            approvals,
            hasPayments: payments.Count > 0);

        if (!approvalCheck.IsConsistent)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Approval/financial integrity inconsistency detected on order '{orderId}' (revision {orderRevision}): {approvalCheck.DiagnosticReason}");
        }

        if (orderStatus != OrderStatus.Confirmed)
        {
            var nonConfirmedSummary = new OrderFinancialSummaryDto(
                OrderTotal: calc.OrderTotal,
                BasicBudget: calc.BasicBudget,
                AllowedBudgetExcess: calc.AllowedBudgetExcess,
                MaximumAllowedTotal: calc.MaximumAllowedTotal,
                CompanyShare: calc.CompanyShare,
                ProjectedEmployeeExcess: calc.ProjectedEmployeeExcess,
                EmployeeShare: 0m,
                RequiresApproval: calc.RequiresApproval,
                ExceedsMaxLimit: calc.ExceedsMaxLimit,
                ExcessPaymentStatus: null,
                CollectedExcessAmount: 0m,
                OutstandingExcessAmount: 0m,
                CollectedAtUtc: null,
                CanCollect: false,
                CanReverse: false,
                CurrencyCode: SystemDefaults.CurrencyCode);

            return new ProjectedOrderFinance(
                FinancialSummary: nonConfirmedSummary,
                SummaryEmployeeShare: 0m,
                SummaryExcessPaymentStatus: null,
                SummaryCollectedExcessAmount: 0m,
                SummaryOutstandingExcessAmount: 0m);
        }

        var confirmedEmployeeShare = approvalCheck.AuthoritativeEmployeeShare;
        var ledger = OrderPaymentLedgerEvaluator.Evaluate(orderRevision, confirmedEmployeeShare, payments);
        if (!ledger.IsConsistent)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Payment ledger inconsistency detected on confirmed order '{orderId}' (revision {orderRevision}).");
        }

        ExcessPaymentStatus excessStatus;
        decimal collectedExcess;
        decimal outstandingExcess;
        DateTimeOffset? collectedAtUtc;

        if (confirmedEmployeeShare == 0m)
        {
            excessStatus = ExcessPaymentStatus.NotRequired;
            collectedExcess = 0m;
            outstandingExcess = 0m;
            collectedAtUtc = null;
        }
        else if (ledger.HasValidActiveCollection)
        {
            excessStatus = ExcessPaymentStatus.Paid;
            collectedExcess = confirmedEmployeeShare;
            outstandingExcess = 0m;
            collectedAtUtc = ContractValidationHelper.FromNullableUtcDateTime(ledger.ActiveCollectionCreatedAtUtc);
        }
        else
        {
            excessStatus = ExcessPaymentStatus.Unpaid;
            collectedExcess = 0m;
            outstandingExcess = confirmedEmployeeShare;
            collectedAtUtc = null;
        }

        var sessionInCollectionPhase = sessionStatus is DailySessionStatus.Closed or DailySessionStatus.Exported;
        var canCollect = sessionInCollectionPhase && excessStatus == ExcessPaymentStatus.Unpaid;
        var canReverse = sessionInCollectionPhase && excessStatus == ExcessPaymentStatus.Paid;

        var summary = new OrderFinancialSummaryDto(
            OrderTotal: calc.OrderTotal,
            BasicBudget: calc.BasicBudget,
            AllowedBudgetExcess: calc.AllowedBudgetExcess,
            MaximumAllowedTotal: calc.MaximumAllowedTotal,
            CompanyShare: calc.CompanyShare,
            ProjectedEmployeeExcess: calc.ProjectedEmployeeExcess,
            EmployeeShare: confirmedEmployeeShare,
            RequiresApproval: calc.RequiresApproval,
            ExceedsMaxLimit: calc.ExceedsMaxLimit,
            ExcessPaymentStatus: excessStatus,
            CollectedExcessAmount: collectedExcess,
            OutstandingExcessAmount: outstandingExcess,
            CollectedAtUtc: collectedAtUtc,
            CanCollect: canCollect,
            CanReverse: canReverse,
            CurrencyCode: SystemDefaults.CurrencyCode);

        return new ProjectedOrderFinance(
            FinancialSummary: summary,
            SummaryEmployeeShare: confirmedEmployeeShare,
            SummaryExcessPaymentStatus: excessStatus,
            SummaryCollectedExcessAmount: collectedExcess,
            SummaryOutstandingExcessAmount: outstandingExcess);
    }
}
