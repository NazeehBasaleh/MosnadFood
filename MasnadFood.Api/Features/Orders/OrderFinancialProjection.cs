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
    int? ActiveCollectionPaymentId,
    DateTime? ActiveCollectionCreatedAtUtc);

/// <summary>
/// Shared structural integrity verifier for append-only <c>OrderPayments</c> ledgers.
/// Reused by <see cref="DailySessions.DailySessionFinancialProjection"/>, <see cref="OrderFinancialProjection"/>,
/// <see cref="Payments.PaymentQueryService"/>, and <see cref="Payments.OrderPaymentsService"/>.
/// </summary>
public static class OrderPaymentLedgerEvaluator
{
    public static OrderLedgerEvaluation Evaluate(
        int currentOrderRevision,
        decimal expectedEmployeeShare,
        IReadOnlyList<OrderPaymentLedgerRow> payments,
        int? expectedOrderId = null)
    {
        ArgumentNullException.ThrowIfNull(payments);

        if (currentOrderRevision < 1)
        {
            return Inconsistent();
        }

        if (payments.Count == 0)
        {
            return new OrderLedgerEvaluation(
                IsConsistent: true,
                HasValidActiveCollection: false,
                ActiveCollectionPaymentId: null,
                ActiveCollectionCreatedAtUtc: null);
        }

        // An order with zero approved excess must never carry collection or reversal transactions.
        if (expectedEmployeeShare <= 0m)
        {
            return Inconsistent();
        }

        // All ledger entries must belong to the target order and its active revision.
        foreach (var p in payments)
        {
            if (expectedOrderId.HasValue && p.OrderId != expectedOrderId.Value)
            {
                return Inconsistent();
            }

            if (p.OrderRevision != currentOrderRevision || !Enum.IsDefined(p.TransactionType))
            {
                return Inconsistent();
            }

            if (p.Amount <= 0m
                || p.Amount > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2
                || decimal.Round(p.Amount, 2, MidpointRounding.ToZero) != p.Amount)
            {
                return Inconsistent();
            }
        }

        var collections = new Dictionary<int, OrderPaymentLedgerRow>();
        var reversals = new List<OrderPaymentLedgerRow>();

        foreach (var p in payments)
        {
            switch (p.TransactionType)
            {
                case PaymentTransactionType.Collection when p.ReversedPaymentId is null:
                    if (!collections.TryAdd(p.Id, p))
                    {
                        return Inconsistent();
                    }
                    break;
                case PaymentTransactionType.Reversal when p.ReversedPaymentId.HasValue:
                    reversals.Add(p);
                    break;
                default:
                    return Inconsistent();
            }
        }

        var reversedTargetIds = new HashSet<int>();
        foreach (var rev in reversals)
        {
            var targetId = rev.ReversedPaymentId!.Value;
            if (!collections.TryGetValue(targetId, out var original))
            {
                return Inconsistent();
            }

            if (rev.OrderId != original.OrderId
                || rev.OrderRevision != original.OrderRevision
                || rev.Amount != original.Amount
                || rev.OccurredAtUtc < original.OccurredAtUtc)
            {
                return Inconsistent();
            }

            if (!reversedTargetIds.Add(targetId))
            {
                return Inconsistent();
            }
        }

        var activeCollections = collections.Values
            .Where(c => !reversedTargetIds.Contains(c.Id))
            .ToArray();

        if (activeCollections.Length > 1)
        {
            return Inconsistent();
        }

        if (activeCollections.Length == 1)
        {
            var active = activeCollections[0];
            if (active.Amount != expectedEmployeeShare)
            {
                return Inconsistent();
            }

            return new OrderLedgerEvaluation(
                IsConsistent: true,
                HasValidActiveCollection: true,
                ActiveCollectionPaymentId: active.Id,
                ActiveCollectionCreatedAtUtc: active.OccurredAtUtc);
        }

        return new OrderLedgerEvaluation(
            IsConsistent: true,
            HasValidActiveCollection: false,
            ActiveCollectionPaymentId: null,
            ActiveCollectionCreatedAtUtc: null);
    }

    private static OrderLedgerEvaluation Inconsistent() =>
        new(
            IsConsistent: false,
            HasValidActiveCollection: false,
            ActiveCollectionPaymentId: null,
            ActiveCollectionCreatedAtUtc: null);
}

public sealed record ProjectedOrderFinance(
    OrderFinancialSummaryDto FinancialSummary,
    decimal SummaryEmployeeShare,
    ExcessPaymentStatus? SummaryExcessPaymentStatus,
    decimal SummaryCollectedExcessAmount,
    decimal SummaryOutstandingExcessAmount,
    int? ActiveCollectionPaymentId);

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
        IReadOnlyList<OrderApprovalIntegrityRow> approvals,
        bool orderingWindowEnded = true)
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
                SummaryOutstandingExcessAmount: 0m,
                ActiveCollectionPaymentId: null);
        }

        var confirmedEmployeeShare = approvalCheck.AuthoritativeEmployeeShare;
        var ledger = OrderPaymentLedgerEvaluator.Evaluate(orderRevision, confirmedEmployeeShare, payments, expectedOrderId: orderId);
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
        var canCollect = sessionInCollectionPhase && orderingWindowEnded && excessStatus == ExcessPaymentStatus.Unpaid;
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
            SummaryOutstandingExcessAmount: outstandingExcess,
            ActiveCollectionPaymentId: ledger.ActiveCollectionPaymentId);
    }
}
