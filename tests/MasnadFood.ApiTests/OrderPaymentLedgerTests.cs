using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Features.Payments;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;

namespace MasnadFood.ApiTests;

public sealed class OrderPaymentLedgerTests
{
    private static readonly DateTime BaseUtc = new(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Scenario01_NoExcessOrder_HasNotRequiredPaymentStatus_AndZeroCollectReverseCapabilities()
    {
        var proj = OrderFinancialProjection.Build(
            orderId: 100,
            orderStatus: OrderStatus.Confirmed,
            orderRevision: 1,
            sessionStatus: DailySessionStatus.Closed,
            basicBudget: 5000m,
            allowedBudgetExcess: 500m,
            lines: [new BudgetOrderLine(1, 5000m)],
            payments: [],
            approvals: [],
            orderingWindowEnded: true);

        Assert.Equal(5000m, proj.FinancialSummary.OrderTotal);
        Assert.Equal(5000m, proj.FinancialSummary.CompanyShare);
        Assert.Equal(0m, proj.FinancialSummary.EmployeeShare);
        Assert.Equal(ExcessPaymentStatus.NotRequired, proj.FinancialSummary.ExcessPaymentStatus);
        Assert.Equal(0m, proj.FinancialSummary.CollectedExcessAmount);
        Assert.Equal(0m, proj.FinancialSummary.OutstandingExcessAmount);
        Assert.Null(proj.ActiveCollectionPaymentId);
        Assert.False(proj.FinancialSummary.CanCollect);
        Assert.False(proj.FinancialSummary.CanReverse);
    }

    [Fact]
    public void Scenario02_ValidUnpaidApprovedExcess_AllowsCollectionAfterWindowClosed()
    {
        IReadOnlyList<OrderApprovalIntegrityRow> approvals =
            [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Approved, 5400m, 400m)];

        var proj = OrderFinancialProjection.Build(
            orderId: 101,
            orderStatus: OrderStatus.Confirmed,
            orderRevision: 1,
            sessionStatus: DailySessionStatus.Closed,
            basicBudget: 5000m,
            allowedBudgetExcess: 500m,
            lines: [new BudgetOrderLine(1, 5400m)],
            payments: [],
            approvals: approvals,
            orderingWindowEnded: true);

        Assert.Equal(ExcessPaymentStatus.Unpaid, proj.FinancialSummary.ExcessPaymentStatus);
        Assert.Equal(400m, proj.FinancialSummary.EmployeeShare);
        Assert.Equal(0m, proj.FinancialSummary.CollectedExcessAmount);
        Assert.Equal(400m, proj.FinancialSummary.OutstandingExcessAmount);
        Assert.Null(proj.ActiveCollectionPaymentId);
        Assert.True(proj.FinancialSummary.CanCollect);
        Assert.False(proj.FinancialSummary.CanReverse);
    }

    [Fact]
    public void Scenario03_ValidFullCollection_MarksPaid_AndExposesActivePaymentId()
    {
        IReadOnlyList<OrderApprovalIntegrityRow> approvals =
            [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Approved, 5400m, 400m)];
        var payments = new[]
        {
            new OrderPaymentLedgerRow(501, 102, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc)
        };

        var proj = OrderFinancialProjection.Build(
            orderId: 102,
            orderStatus: OrderStatus.Confirmed,
            orderRevision: 1,
            sessionStatus: DailySessionStatus.Exported,
            basicBudget: 5000m,
            allowedBudgetExcess: 500m,
            lines: [new BudgetOrderLine(1, 5400m)],
            payments: payments,
            approvals: approvals,
            orderingWindowEnded: true);

        Assert.Equal(ExcessPaymentStatus.Paid, proj.FinancialSummary.ExcessPaymentStatus);
        Assert.Equal(400m, proj.FinancialSummary.CollectedExcessAmount);
        Assert.Equal(0m, proj.FinancialSummary.OutstandingExcessAmount);
        Assert.Equal(501, proj.ActiveCollectionPaymentId);
        Assert.Equal(new DateTimeOffset(BaseUtc), proj.FinancialSummary.CollectedAtUtc);
        Assert.False(proj.FinancialSummary.CanCollect);
        Assert.True(proj.FinancialSummary.CanReverse);
    }

    [Fact]
    public void Scenario04_ValidReversal_RestoresUnpaidState_AndAllowsRecollection()
    {
        IReadOnlyList<OrderApprovalIntegrityRow> approvals =
            [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Approved, 5400m, 400m)];
        var payments = new[]
        {
            new OrderPaymentLedgerRow(501, 103, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc),
            new OrderPaymentLedgerRow(502, 103, 1, 400m, PaymentTransactionType.Reversal, 501, BaseUtc.AddMinutes(5))
        };

        var proj = OrderFinancialProjection.Build(
            orderId: 103,
            orderStatus: OrderStatus.Confirmed,
            orderRevision: 1,
            sessionStatus: DailySessionStatus.Closed,
            basicBudget: 5000m,
            allowedBudgetExcess: 500m,
            lines: [new BudgetOrderLine(1, 5400m)],
            payments: payments,
            approvals: approvals,
            orderingWindowEnded: true);

        Assert.Equal(ExcessPaymentStatus.Unpaid, proj.FinancialSummary.ExcessPaymentStatus);
        Assert.Equal(0m, proj.FinancialSummary.CollectedExcessAmount);
        Assert.Equal(400m, proj.FinancialSummary.OutstandingExcessAmount);
        Assert.Null(proj.ActiveCollectionPaymentId);
        Assert.Null(proj.FinancialSummary.CollectedAtUtc);
        Assert.True(proj.FinancialSummary.CanCollect);
        Assert.False(proj.FinancialSummary.CanReverse);
    }

    [Fact]
    public void Scenario05_06_ValidRecollectionAndMultipleHistoricalPairs_SelectsLatestActiveCollection()
    {
        IReadOnlyList<OrderApprovalIntegrityRow> approvals =
            [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Approved, 5400m, 400m)];
        var payments = new[]
        {
            new OrderPaymentLedgerRow(1, 104, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc),
            new OrderPaymentLedgerRow(2, 104, 1, 400m, PaymentTransactionType.Reversal, 1, BaseUtc.AddMinutes(1)),
            new OrderPaymentLedgerRow(3, 104, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc.AddMinutes(2)),
            new OrderPaymentLedgerRow(4, 104, 1, 400m, PaymentTransactionType.Reversal, 3, BaseUtc.AddMinutes(3)),
            new OrderPaymentLedgerRow(5, 104, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc.AddMinutes(4))
        };

        var proj = OrderFinancialProjection.Build(
            orderId: 104,
            orderStatus: OrderStatus.Confirmed,
            orderRevision: 1,
            sessionStatus: DailySessionStatus.Closed,
            basicBudget: 5000m,
            allowedBudgetExcess: 500m,
            lines: [new BudgetOrderLine(1, 5400m)],
            payments: payments,
            approvals: approvals,
            orderingWindowEnded: true);

        Assert.Equal(ExcessPaymentStatus.Paid, proj.FinancialSummary.ExcessPaymentStatus);
        Assert.Equal(5, proj.ActiveCollectionPaymentId);
        Assert.Equal(new DateTimeOffset(BaseUtc.AddMinutes(4)), proj.FinancialSummary.CollectedAtUtc);
        Assert.False(proj.FinancialSummary.CanCollect);
        Assert.True(proj.FinancialSummary.CanReverse);
    }

    [Fact]
    public void Scenario07_MultipleActiveCollections_FailsClosed()
    {
        var eval = OrderPaymentLedgerEvaluator.Evaluate(
            currentOrderRevision: 1,
            expectedEmployeeShare: 400m,
            payments:
            [
                new OrderPaymentLedgerRow(1, 105, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc),
                new OrderPaymentLedgerRow(2, 105, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc.AddMinutes(1))
            ],
            expectedOrderId: 105);

        Assert.False(eval.IsConsistent);
        Assert.Null(eval.ActiveCollectionPaymentId);
    }

    [Theory]
    [InlineData(399.99)]
    [InlineData(400.01)]
    public void Scenario08_CollectionAmountMismatch_FailsClosed(decimal badAmount)
    {
        var eval = OrderPaymentLedgerEvaluator.Evaluate(
            currentOrderRevision: 1,
            expectedEmployeeShare: 400m,
            payments: [new OrderPaymentLedgerRow(1, 106, 1, badAmount, PaymentTransactionType.Collection, null, BaseUtc)],
            expectedOrderId: 106);

        Assert.False(eval.IsConsistent);
    }

    [Fact]
    public void Scenario09_ReversalAmountMismatch_FailsClosed()
    {
        var eval = OrderPaymentLedgerEvaluator.Evaluate(
            currentOrderRevision: 1,
            expectedEmployeeShare: 400m,
            payments:
            [
                new OrderPaymentLedgerRow(1, 107, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc),
                new OrderPaymentLedgerRow(2, 107, 1, 350m, PaymentTransactionType.Reversal, 1, BaseUtc.AddMinutes(1))
            ],
            expectedOrderId: 107);

        Assert.False(eval.IsConsistent);
    }

    [Fact]
    public void Scenario10_ReversalReferencingInvalidTarget_OrCrossOrder_OrReversalOfReversal_FailsClosed()
    {
        var orphanReversal = OrderPaymentLedgerEvaluator.Evaluate(
            1,
            400m,
            [new OrderPaymentLedgerRow(2, 108, 1, 400m, PaymentTransactionType.Reversal, 999, BaseUtc)],
            expectedOrderId: 108);
        Assert.False(orphanReversal.IsConsistent);

        var crossOrder = OrderPaymentLedgerEvaluator.Evaluate(
            1,
            400m,
            [
                new OrderPaymentLedgerRow(1, 108, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc),
                new OrderPaymentLedgerRow(2, 999, 1, 400m, PaymentTransactionType.Reversal, 1, BaseUtc.AddMinutes(1))
            ],
            expectedOrderId: 108);
        Assert.False(crossOrder.IsConsistent);

        var reversalOfReversal = OrderPaymentLedgerEvaluator.Evaluate(
            1,
            400m,
            [
                new OrderPaymentLedgerRow(1, 108, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc),
                new OrderPaymentLedgerRow(2, 108, 1, 400m, PaymentTransactionType.Reversal, 1, BaseUtc.AddMinutes(1)),
                new OrderPaymentLedgerRow(3, 108, 1, 400m, PaymentTransactionType.Reversal, 2, BaseUtc.AddMinutes(2))
            ],
            expectedOrderId: 108);
        Assert.False(reversalOfReversal.IsConsistent);
    }

    [Fact]
    public void Scenario11_TemporalCorruption_ReversalBeforeCollection_FailsClosed()
    {
        var eval = OrderPaymentLedgerEvaluator.Evaluate(
            1,
            400m,
            [
                new OrderPaymentLedgerRow(1, 109, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc),
                new OrderPaymentLedgerRow(2, 109, 1, 400m, PaymentTransactionType.Reversal, 1, BaseUtc.AddSeconds(-1))
            ],
            expectedOrderId: 109);

        Assert.False(eval.IsConsistent);
    }

    [Fact]
    public void Scenario12_MissingOrMismatchedApprovalOnConfirmedExcess_ThrowsLedgerInconsistent()
    {
        var exMissing = Assert.Throws<ConflictException>(() =>
            OrderFinancialProjection.Build(
                110,
                OrderStatus.Confirmed,
                1,
                DailySessionStatus.Closed,
                5000m,
                500m,
                [new BudgetOrderLine(1, 5400m)],
                payments: [],
                approvals: [],
                orderingWindowEnded: true));
        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, exMissing.ErrorCode);

        var exMismatch = Assert.Throws<ConflictException>(() =>
            OrderFinancialProjection.Build(
                110,
                OrderStatus.Confirmed,
                1,
                DailySessionStatus.Closed,
                5000m,
                500m,
                [new BudgetOrderLine(1, 5400m)],
                payments: [],
                approvals: [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Approved, 5300m, 300m)],
                orderingWindowEnded: true));
        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, exMismatch.ErrorCode);
    }

    [Fact]
    public void Scenario13_DuplicateReversalTargetingSameCollection_FailsClosed()
    {
        var eval = OrderPaymentLedgerEvaluator.Evaluate(
            1,
            400m,
            [
                new OrderPaymentLedgerRow(1, 111, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc),
                new OrderPaymentLedgerRow(2, 111, 1, 400m, PaymentTransactionType.Reversal, 1, BaseUtc.AddMinutes(1)),
                new OrderPaymentLedgerRow(3, 111, 1, 400m, PaymentTransactionType.Reversal, 1, BaseUtc.AddMinutes(2))
            ],
            expectedOrderId: 111);

        Assert.False(eval.IsConsistent);
    }

    [Fact]
    public void Scenario14_InvalidTransactionTypeEnum_FailsClosed()
    {
        var eval = OrderPaymentLedgerEvaluator.Evaluate(
            1,
            400m,
            [new OrderPaymentLedgerRow(1, 112, 1, 400m, (PaymentTransactionType)99, null, BaseUtc)],
            expectedOrderId: 112);

        Assert.False(eval.IsConsistent);
    }

    [Fact]
    public void Scenario15_NonConfirmedOrderWithPayments_ThrowsLedgerInconsistent()
    {
        var ex = Assert.Throws<ConflictException>(() =>
            OrderFinancialProjection.Build(
                113,
                OrderStatus.Cancelled,
                1,
                DailySessionStatus.Closed,
                5000m,
                500m,
                [new BudgetOrderLine(1, 5400m)],
                payments: [new OrderPaymentLedgerRow(1, 113, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc)],
                approvals: [],
                orderingWindowEnded: true));

        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, ex.ErrorCode);
    }

    [Fact]
    public void Scenario16_OlderRevisionPaymentOnRevisedConfirmedOrder_ThrowsLedgerInconsistent()
    {
        IReadOnlyList<OrderApprovalIntegrityRow> approvals =
            [new OrderApprovalIntegrityRow(2, 2, ApprovalDecision.Approved, 5400m, 400m)];

        var ex = Assert.Throws<ConflictException>(() =>
            OrderFinancialProjection.Build(
                114,
                OrderStatus.Confirmed,
                2,
                DailySessionStatus.Closed,
                5000m,
                500m,
                [new BudgetOrderLine(1, 5400m)],
                payments: [new OrderPaymentLedgerRow(1, 114, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc)],
                approvals: approvals,
                orderingWindowEnded: true));

        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, ex.ErrorCode);
    }

    [Fact]
    public void Scenario17_OrderingWindowNotEnded_SetsCanCollectFalse()
    {
        IReadOnlyList<OrderApprovalIntegrityRow> approvals =
            [new OrderApprovalIntegrityRow(1, 1, ApprovalDecision.Approved, 5400m, 400m)];

        var proj = OrderFinancialProjection.Build(
            115,
            OrderStatus.Confirmed,
            1,
            DailySessionStatus.Closed,
            5000m,
            500m,
            [new BudgetOrderLine(1, 5400m)],
            payments: [],
            approvals: approvals,
            orderingWindowEnded: false);

        Assert.Equal(ExcessPaymentStatus.Unpaid, proj.FinancialSummary.ExcessPaymentStatus);
        Assert.False(proj.FinancialSummary.CanCollect);
        Assert.False(proj.FinancialSummary.CanReverse);
    }

    [Fact]
    public void Scenario18_DecimalPrecisionAndRangeValidation_RejectsMoreThanTwoDecimals()
    {
        var badScale = OrderPaymentLedgerEvaluator.Evaluate(
            1,
            400m,
            [new OrderPaymentLedgerRow(1, 116, 1, 400.001m, PaymentTransactionType.Collection, null, BaseUtc)],
            expectedOrderId: 116);
        Assert.False(badScale.IsConsistent);

        var zeroAmount = OrderPaymentLedgerEvaluator.Evaluate(
            1,
            400m,
            [new OrderPaymentLedgerRow(1, 116, 1, 0m, PaymentTransactionType.Collection, null, BaseUtc)],
            expectedOrderId: 116);
        Assert.False(zeroAmount.IsConsistent);
    }

    [Fact]
    public void Scenario19_NetZeroBalancedRowsOnZeroExcessOrder_StillFailClosed()
    {
        var eval = OrderPaymentLedgerEvaluator.Evaluate(
            1,
            expectedEmployeeShare: 0m,
            payments:
            [
                new OrderPaymentLedgerRow(1, 117, 1, 400m, PaymentTransactionType.Collection, null, BaseUtc),
                new OrderPaymentLedgerRow(2, 117, 1, 400m, PaymentTransactionType.Reversal, 1, BaseUtc.AddMinutes(1))
            ],
            expectedOrderId: 117);

        Assert.False(eval.IsConsistent);
    }

    [Fact]
    public void Scenario20_OperationIdCommandIdentityAndNoteReasonNormalization()
    {
        Assert.Null(OrderPaymentCommandMatcher.NormalizeOptionalNote("   "));
        Assert.Equal("Cash at desk", OrderPaymentCommandMatcher.NormalizeOptionalNote("  Cash at desk  "));
        Assert.Equal("Wrong order", OrderPaymentCommandMatcher.NormalizeRequiredReason("  Wrong order  "));

        var reasonEx = Assert.Throws<AppValidationException>(() => OrderPaymentCommandMatcher.NormalizeRequiredReason("   "));
        Assert.Equal(ApiErrorCodes.ReversalReasonRequired, reasonEx.ErrorCode);

        var adminId = Guid.NewGuid();
        var collection = OrderPayment.CreateCollection(Guid.NewGuid(), orderId: 25, orderRevision: 2, amount: 300m, performedByUserId: adminId, occurredAtUtc: BaseUtc, note: "  Paid cash  ");

        Assert.True(OrderPaymentCommandMatcher.MatchesCollection(collection, adminId, 25, 2, "Paid cash"));
        Assert.False(OrderPaymentCommandMatcher.MatchesCollection(collection, Guid.NewGuid(), 25, 2, "Paid cash"));
        Assert.False(OrderPaymentCommandMatcher.MatchesCollection(collection, adminId, 26, 2, "Paid cash"));
        Assert.False(OrderPaymentCommandMatcher.MatchesCollection(collection, adminId, 25, 3, "Paid cash"));
        Assert.False(OrderPaymentCommandMatcher.MatchesCollection(collection, adminId, 25, 2, "Other note"));

        var reversal = OrderPayment.CreateReversal(Guid.NewGuid(), orderId: 25, orderRevision: 2, reversedPaymentId: 77, amount: 300m, performedByUserId: adminId, occurredAtUtc: BaseUtc.AddMinutes(1), reason: "  Mistake  ");

        Assert.True(OrderPaymentCommandMatcher.MatchesReversal(reversal, adminId, 77, "Mistake"));
        Assert.False(OrderPaymentCommandMatcher.MatchesReversal(reversal, Guid.NewGuid(), 77, "Mistake"));
        Assert.False(OrderPaymentCommandMatcher.MatchesReversal(reversal, adminId, 78, "Mistake"));
        Assert.False(OrderPaymentCommandMatcher.MatchesReversal(reversal, adminId, 77, "Different reason"));
    }
}
