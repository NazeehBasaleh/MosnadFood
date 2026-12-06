using MasnadFood.Api.Features.Orders;
using MasnadFood.Core.Enums;

namespace MasnadFood.Api.Features.Approvals;

public sealed record OrderApprovalIntegrityRow(
    int Id,
    int OrderRevision,
    ApprovalDecision Decision,
    decimal OrderTotalSnapshot,
    decimal ExcessAmountSnapshot);

public readonly record struct ApprovalIntegrityResult(
    bool IsConsistent,
    bool RequiresApproval,
    bool HasValidApprovedExcess,
    decimal AuthoritativeEmployeeShare,
    string? DiagnosticReason);

/// <summary>
/// Shared structural and financial integrity verifier for order approval records.
/// Reused by <see cref="OrderFinancialProjection"/>, <see cref="DailySessions.DailySessionFinancialProjection"/>,
/// <see cref="Orders.OrderQueryService"/>, and future cash-collection / export / completion services.
/// </summary>
public static class ApprovalIntegrityEvaluator
{
    public static ApprovalIntegrityResult Evaluate(
        OrderStatus orderStatus,
        int orderRevision,
        int itemsCount,
        decimal orderTotal,
        decimal basicBudget,
        decimal allowedBudgetExcess,
        IReadOnlyList<OrderApprovalIntegrityRow> approvals,
        bool hasPayments)
    {
        ArgumentNullException.ThrowIfNull(approvals);

        if (orderRevision < 1)
        {
            return Inconsistent("OrderRevision must be positive.");
        }

        // Reject duplicate decisions on the same revision or approvals for future revisions.
        var seenRevisions = new HashSet<int>();
        foreach (var approval in approvals)
        {
            if (approval.OrderRevision < 1 || approval.OrderRevision > orderRevision)
            {
                return Inconsistent($"Approval '{approval.Id}' references out-of-range revision {approval.OrderRevision}.");
            }

            if (!seenRevisions.Add(approval.OrderRevision))
            {
                return Inconsistent($"Multiple approval decisions exist for revision {approval.OrderRevision}.");
            }

            if (approval.OrderTotalSnapshot <= 0m || approval.ExcessAmountSnapshot <= 0m || approval.ExcessAmountSnapshot >= approval.OrderTotalSnapshot)
            {
                return Inconsistent($"Approval '{approval.Id}' contains invalid financial snapshot values.");
            }
        }

        var calc = BudgetCalculator.CalculateForTotal(orderTotal, basicBudget, allowedBudgetExcess);
        var currentRevisionApprovals = approvals.Where(a => a.OrderRevision == orderRevision).ToArray();

        if (orderStatus != OrderStatus.Confirmed)
        {
            if (hasPayments)
            {
                return Inconsistent("Non-confirmed orders must not contain payment ledger records.");
            }

            if (orderStatus is OrderStatus.Draft or OrderStatus.PendingApproval && currentRevisionApprovals.Length > 0)
            {
                return Inconsistent($"Order in status '{orderStatus}' must not already contain an approval decision for revision {orderRevision}.");
            }

            if (orderStatus == OrderStatus.Rejected)
            {
                if (currentRevisionApprovals.Length != 1 || currentRevisionApprovals[0].Decision != ApprovalDecision.Rejected)
                {
                    return Inconsistent($"Rejected order at revision {orderRevision} lacks a matching Rejected decision.");
                }
            }

            if (orderStatus == OrderStatus.Cancelled && currentRevisionApprovals.Any(a => a.Decision == ApprovalDecision.Approved))
            {
                // Historical approval on cancelled order is permissible only if orderTotal > basicBudget; check consistency if present.
                var cancelledApproval = currentRevisionApprovals[0];
                if (!calc.RequiresApproval || cancelledApproval.OrderTotalSnapshot != calc.OrderTotal || cancelledApproval.ExcessAmountSnapshot != calc.ProjectedEmployeeExcess)
                {
                    return Inconsistent("Cancelled order approval snapshot conflicts with order total.");
                }
            }

            return new ApprovalIntegrityResult(
                IsConsistent: true,
                RequiresApproval: calc.RequiresApproval,
                HasValidApprovedExcess: false,
                AuthoritativeEmployeeShare: 0m,
                DiagnosticReason: null);
        }

        // Confirmed orders must contain at least one item and stay within historical session maximums.
        if (itemsCount <= 0 || calc.OrderTotal <= 0m)
        {
            return Inconsistent("Confirmed order cannot be empty.");
        }

        if (calc.ExceedsMaxLimit)
        {
            return Inconsistent("Confirmed order exceeds historical maximum allowed budget.");
        }

        if (!calc.RequiresApproval)
        {
            // Automatically confirmed within-budget orders must never carry artificial approval records for the current revision.
            if (currentRevisionApprovals.Length > 0)
            {
                return Inconsistent($"Within-budget confirmed order must not carry an approval record for revision {orderRevision}.");
            }

            return new ApprovalIntegrityResult(
                IsConsistent: true,
                RequiresApproval: false,
                HasValidApprovedExcess: false,
                AuthoritativeEmployeeShare: 0m,
                DiagnosticReason: null);
        }

        // Confirmed excess order: MUST have exactly one Approved decision for the current OrderRevision matching snapshots.
        if (currentRevisionApprovals.Length != 1)
        {
            return Inconsistent($"Confirmed excess order lacks a valid approval decision for current revision {orderRevision}.");
        }

        var currentApproval = currentRevisionApprovals[0];
        if (currentApproval.Decision != ApprovalDecision.Approved)
        {
            return Inconsistent($"Confirmed excess order cannot rely on decision '{currentApproval.Decision}'.");
        }

        if (currentApproval.OrderTotalSnapshot != calc.OrderTotal
            || currentApproval.ExcessAmountSnapshot != calc.ProjectedEmployeeExcess)
        {
            return Inconsistent("Confirmed excess order approval snapshots do not match current order total or excess.");
        }

        return new ApprovalIntegrityResult(
            IsConsistent: true,
            RequiresApproval: true,
            HasValidApprovedExcess: true,
            AuthoritativeEmployeeShare: calc.ProjectedEmployeeExcess,
            DiagnosticReason: null);
    }

    private static ApprovalIntegrityResult Inconsistent(string reason) =>
        new(
            IsConsistent: false,
            RequiresApproval: false,
            HasValidApprovedExcess: false,
            AuthoritativeEmployeeShare: 0m,
            DiagnosticReason: reason);
}
