using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Enums;

namespace MasnadFood.ApiTests;

public sealed class ApprovalIntegrityTests
{
    [Fact]
    public void Evaluate_ValidConfirmedExcessOrder_ReturnsValidApprovedExcessAndAuthoritativeShare()
    {
        var result = ApprovalIntegrityEvaluator.Evaluate(
            orderStatus: OrderStatus.Confirmed,
            orderRevision: 2,
            itemsCount: 1,
            orderTotal: 5400m,
            basicBudget: 5000m,
            allowedBudgetExcess: 500m,
            approvals:
            [
                new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Rejected, 5450m, 450m),
                new OrderApprovalIntegrityRow(2, 2, ApprovalDecision.Approved, 5400m, 400m)
            ],
            hasPayments: false);

        Assert.True(result.IsConsistent);
        Assert.True(result.RequiresApproval);
        Assert.True(result.HasValidApprovedExcess);
        Assert.Equal(400m, result.AuthoritativeEmployeeShare);
    }

    [Fact]
    public void Evaluate_MissingPreviousOrRejectedApprovalOnConfirmedExcess_FailsClosed()
    {
        // 1. Missing current-revision approval completely
        var missing = ApprovalIntegrityEvaluator.Evaluate(
            OrderStatus.Confirmed, 1, 1, 5400m, 5000m, 500m,
            approvals: [],
            hasPayments: false);
        Assert.False(missing.IsConsistent);

        // 2. Approval belonging only to previous revision (rev 1 when order is rev 2)
        var previousRevOnly = ApprovalIntegrityEvaluator.Evaluate(
            OrderStatus.Confirmed, 2, 1, 5400m, 5000m, 500m,
            approvals: [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Approved, 5400m, 400m)],
            hasPayments: false);
        Assert.False(previousRevOnly.IsConsistent);

        // 3. Rejected decision attached to Confirmed excess order
        var rejectedOnConfirmed = ApprovalIntegrityEvaluator.Evaluate(
            OrderStatus.Confirmed, 1, 1, 5400m, 5000m, 500m,
            approvals: [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Rejected, 5400m, 400m)],
            hasPayments: false);
        Assert.False(rejectedOnConfirmed.IsConsistent);
    }

    [Fact]
    public void Evaluate_MismatchedSnapshotsOrAboveMaximumExcess_FailsClosed()
    {
        // Mismatched OrderTotalSnapshot
        var badTotalSnapshot = ApprovalIntegrityEvaluator.Evaluate(
            OrderStatus.Confirmed, 1, 1, 5400m, 5000m, 500m,
            approvals: [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Approved, 5350m, 400m)],
            hasPayments: false);
        Assert.False(badTotalSnapshot.IsConsistent);

        // Mismatched ExcessAmountSnapshot
        var badExcessSnapshot = ApprovalIntegrityEvaluator.Evaluate(
            OrderStatus.Confirmed, 1, 1, 5400m, 5000m, 500m,
            approvals: [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Approved, 5400m, 350m)],
            hasPayments: false);
        Assert.False(badExcessSnapshot.IsConsistent);

        // Excess beyond historical maximum allowed total (5600 > 5000 + 500)
        var aboveMax = ApprovalIntegrityEvaluator.Evaluate(
            OrderStatus.Confirmed, 1, 1, 5600m, 5000m, 500m,
            approvals: [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Approved, 5600m, 600m)],
            hasPayments: false);
        Assert.False(aboveMax.IsConsistent);
    }

    [Fact]
    public void Evaluate_WithinBudgetConfirmedOrder_DoesNotRequireApprovalAndRejectsArtificialApprovals()
    {
        var validAuto = ApprovalIntegrityEvaluator.Evaluate(
            OrderStatus.Confirmed, 1, 1, 4500m, 5000m, 500m,
            approvals: [],
            hasPayments: false);

        Assert.True(validAuto.IsConsistent);
        Assert.False(validAuto.RequiresApproval);
        Assert.False(validAuto.HasValidApprovedExcess);
        Assert.Equal(0m, validAuto.AuthoritativeEmployeeShare);

        // Artificial approval on within-budget current revision is inconsistent
        var artificial = ApprovalIntegrityEvaluator.Evaluate(
            OrderStatus.Confirmed, 1, 1, 4500m, 5000m, 500m,
            approvals: [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Approved, 5200m, 200m)],
            hasPayments: false);
        Assert.False(artificial.IsConsistent);
    }

    [Fact]
    public void Evaluate_NonConfirmedAndInvalidLedgerCombinations_HandledAccurately()
    {
        // PendingApproval with historical rev 1 rejection revising at rev 2 is valid with zero confirmed obligation
        var pendingRev2 = ApprovalIntegrityEvaluator.Evaluate(
            OrderStatus.PendingApproval, 2, 1, 5300m, 5000m, 500m,
            approvals: [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Rejected, 5400m, 400m)],
            hasPayments: false);
        Assert.True(pendingRev2.IsConsistent);
        Assert.True(pendingRev2.RequiresApproval);
        Assert.Equal(0m, pendingRev2.AuthoritativeEmployeeShare);

        // Non-confirmed with payments -> fail closed
        var nonConfirmedWithPayment = ApprovalIntegrityEvaluator.Evaluate(
            OrderStatus.Rejected, 1, 1, 5300m, 5000m, 500m,
            approvals: [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Rejected, 5300m, 300m)],
            hasPayments: true);
        Assert.False(nonConfirmedWithPayment.IsConsistent);

        // PendingApproval already holding current-revision decision -> fail closed
        var pendingWithCurrentDecision = ApprovalIntegrityEvaluator.Evaluate(
            OrderStatus.PendingApproval, 1, 1, 5300m, 5000m, 500m,
            approvals: [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Approved, 5300m, 300m)],
            hasPayments: false);
        Assert.False(pendingWithCurrentDecision.IsConsistent);

        // Projection throws 409 FINANCIAL_LEDGER_INCONSISTENT on unapproved confirmed excess
        var ex = Assert.Throws<ConflictException>(() =>
            OrderFinancialProjection.Build(
                orderId: 55,
                orderStatus: OrderStatus.Confirmed,
                orderRevision: 1,
                sessionStatus: DailySessionStatus.Closed,
                basicBudget: 5000m,
                allowedBudgetExcess: 500m,
                lines: [new BudgetOrderLine(1, 5400m)],
                payments: [],
                approvals: []));
        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, ex.ErrorCode);
    }
}
