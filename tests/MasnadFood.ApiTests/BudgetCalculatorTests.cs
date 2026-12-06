using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.ApiTests;

public sealed class BudgetCalculatorTests
{
    [Fact]
    public void Calculate_WithinAndEqualBasicBudget_DoesNotRequireApproval()
    {
        var under = BudgetCalculator.Calculate(
            [new BudgetOrderLine(2, 1500m), new BudgetOrderLine(1, 1000m)],
            basicBudget: 5000m,
            allowedBudgetExcess: 500m);

        Assert.Equal(4000m, under.OrderTotal);
        Assert.Equal(4000m, under.CompanyShare);
        Assert.Equal(0m, under.ProjectedEmployeeExcess);
        Assert.False(under.RequiresApproval);
        Assert.False(under.ExceedsMaxLimit);
        Assert.Equal(5500m, under.MaximumAllowedTotal);

        var exact = BudgetCalculator.Calculate(
            [new BudgetOrderLine(2, 2500m)],
            basicBudget: 5000m,
            allowedBudgetExcess: 500m);

        Assert.Equal(5000m, exact.OrderTotal);
        Assert.Equal(5000m, exact.CompanyShare);
        Assert.Equal(0m, exact.ProjectedEmployeeExcess);
        Assert.False(exact.RequiresApproval);
        Assert.False(exact.ExceedsMaxLimit);
    }

    [Fact]
    public void Calculate_BetweenBasicBudgetAndMaxAllowed_RequiresApprovalWithoutExceedingMaxLimit()
    {
        var insideExcess = BudgetCalculator.Calculate(
            [new BudgetOrderLine(1, 5400.25m)],
            basicBudget: 5000m,
            allowedBudgetExcess: 500m);

        Assert.Equal(5400.25m, insideExcess.OrderTotal);
        Assert.Equal(5000m, insideExcess.CompanyShare);
        Assert.Equal(400.25m, insideExcess.ProjectedEmployeeExcess);
        Assert.True(insideExcess.RequiresApproval);
        Assert.False(insideExcess.ExceedsMaxLimit);

        var atMax = BudgetCalculator.Calculate(
            [new BudgetOrderLine(1, 5500m)],
            basicBudget: 5000m,
            allowedBudgetExcess: 500m);

        Assert.Equal(5500m, atMax.OrderTotal);
        Assert.Equal(5000m, atMax.CompanyShare);
        Assert.Equal(500m, atMax.ProjectedEmployeeExcess);
        Assert.True(atMax.RequiresApproval);
        Assert.False(atMax.ExceedsMaxLimit);
    }

    [Fact]
    public void Calculate_ZeroAllowedExcessBoundaries_WorkStrictly()
    {
        var atBudget = BudgetCalculator.Calculate(
            [new BudgetOrderLine(1, 5000m)],
            basicBudget: 5000m,
            allowedBudgetExcess: 0m);

        Assert.False(atBudget.RequiresApproval);
        Assert.False(atBudget.ExceedsMaxLimit);
        Assert.Equal(5000m, atBudget.MaximumAllowedTotal);

        var oneCentOver = BudgetCalculator.Calculate(
            [new BudgetOrderLine(1, 5000.01m)],
            basicBudget: 5000m,
            allowedBudgetExcess: 0m);

        Assert.True(oneCentOver.RequiresApproval);
        Assert.True(oneCentOver.ExceedsMaxLimit);
        Assert.Equal(0.01m, oneCentOver.ExcessOverMaxLimit);

        var ex = Assert.Throws<BusinessRuleException>(() =>
            BudgetCalculator.EnsureWithinMaxLimit(oneCentOver, "YER"));

        Assert.Equal(ApiErrorCodes.OrderExceedsMaxLimit, ex.ErrorCode);
        Assert.Equal(422, ex.StatusCode);
        var details = Assert.IsType<BudgetLimitExceededErrorDetailDto>(ex.Details);
        Assert.Equal(5000.01m, details.OrderTotal);
        Assert.Equal(5000m, details.MaximumAllowedTotal);
        Assert.Equal(0.01m, details.ExcessOverLimit);
        Assert.Equal("YER", details.CurrencyCode);
    }

    [Fact]
    public void Calculate_LargeQuantityAndOverflowRange_RejectWithoutSilentWraparound()
    {
        // High quantity within decimal(18,2) limit works deterministically.
        var largeValid = BudgetCalculator.Calculate(
            [new BudgetOrderLine(200_000, 10m)],
            basicBudget: 1_000_000m,
            allowedBudgetExcess: 2_000_000m);
        Assert.Equal(2_000_000m, largeValid.OrderTotal);

        // Exceeding decimal(18,2) max throws explicit validation error without overflow/wraparound.
        Assert.Throws<AppValidationException>(() =>
            BudgetCalculator.Calculate(
                [new BudgetOrderLine(2, MonetaryAmountAttribute.MaxSupportedDecimal18Scale2)],
                basicBudget: 5000m,
                allowedBudgetExcess: 500m));

        Assert.Throws<AppValidationException>(() =>
            BudgetCalculator.CalculateForTotal(
                orderTotal: 100m,
                basicBudget: MonetaryAmountAttribute.MaxSupportedDecimal18Scale2,
                allowedBudgetExcess: 1m));

        // Invalid quantity / more than 2 decimal places rejected explicitly.
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BudgetCalculator.Calculate([new BudgetOrderLine(0, 100m)], 5000m, 500m));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BudgetCalculator.Calculate([new BudgetOrderLine(1, 10.123m)], 5000m, 500m));
    }

    [Fact]
    public void OrderFinancialProjection_DistinguishesProjectedVsConfirmedEmployeeShare_AndValidatesLedger()
    {
        var lines = new[] { new BudgetOrderLine(1, 5400m) };

        // Non-confirmed orders show ProjectedEmployeeExcess = 400, EmployeeShare = 0, ExcessPaymentStatus = null
        foreach (var status in new[] { OrderStatus.Draft, OrderStatus.PendingApproval, OrderStatus.Rejected, OrderStatus.Cancelled })
        {
            IReadOnlyList<OrderApprovalIntegrityRow> approvalsForStatus = status == OrderStatus.Rejected
                ? [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Rejected, 5400m, 400m)]
                : [];

            var proj = OrderFinancialProjection.Build(
                orderId: 10,
                orderStatus: status,
                orderRevision: 1,
                sessionStatus: DailySessionStatus.Open,
                basicBudget: 5000m,
                allowedBudgetExcess: 500m,
                lines: lines,
                payments: [],
                approvals: approvalsForStatus);

            Assert.Equal(400m, proj.FinancialSummary.ProjectedEmployeeExcess);
            Assert.Equal(0m, proj.FinancialSummary.EmployeeShare);
            Assert.Null(proj.FinancialSummary.ExcessPaymentStatus);
            Assert.Equal(0m, proj.FinancialSummary.CollectedExcessAmount);
            Assert.Equal(0m, proj.FinancialSummary.OutstandingExcessAmount);
            Assert.False(proj.FinancialSummary.CanCollect);
            Assert.False(proj.FinancialSummary.CanReverse);
        }

        IReadOnlyList<OrderApprovalIntegrityRow> validRev1Approval =
            [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Approved, 5400m, 400m)];

        // Confirmed excess during Closed session before collection -> Unpaid, CanCollect = true
        var unpaidClosed = OrderFinancialProjection.Build(
            orderId: 10,
            orderStatus: OrderStatus.Confirmed,
            orderRevision: 1,
            sessionStatus: DailySessionStatus.Closed,
            basicBudget: 5000m,
            allowedBudgetExcess: 500m,
            lines: lines,
            payments: [],
            approvals: validRev1Approval);

        Assert.Equal(ExcessPaymentStatus.Unpaid, unpaidClosed.FinancialSummary.ExcessPaymentStatus);
        Assert.Equal(400m, unpaidClosed.FinancialSummary.EmployeeShare);
        Assert.Equal(400m, unpaidClosed.FinancialSummary.OutstandingExcessAmount);
        Assert.True(unpaidClosed.FinancialSummary.CanCollect);
        Assert.False(unpaidClosed.FinancialSummary.CanReverse);

        // Confirmed excess with inconsistent payment revision -> throws 409 FINANCIAL_LEDGER_INCONSISTENT
        var badPayments = new[]
        {
            new OrderPaymentLedgerRow(1, 10, OrderRevision: 1, 400m, PaymentTransactionType.Collection, null, DateTime.UtcNow)
        };
        IReadOnlyList<OrderApprovalIntegrityRow> validRev2Approval =
            [new OrderApprovalIntegrityRow(2, 2, ApprovalDecision.Approved, 5400m, 400m)];
        var ex = Assert.Throws<ConflictException>(() =>
            OrderFinancialProjection.Build(
                orderId: 10,
                orderStatus: OrderStatus.Confirmed,
                orderRevision: 2,
                sessionStatus: DailySessionStatus.Closed,
                basicBudget: 5000m,
                allowedBudgetExcess: 500m,
                lines: lines,
                payments: badPayments,
                approvals: validRev2Approval));

        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, ex.ErrorCode);
    }
}
