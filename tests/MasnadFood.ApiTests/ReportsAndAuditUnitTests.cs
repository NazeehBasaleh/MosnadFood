using MasnadFood.Api.Features.AuditLogs;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Features.Reports;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Reports;
using MasnadFood.Core.Enums;

namespace MasnadFood.ApiTests;

public sealed class ReportsAndAuditUnitTests
{
    private static readonly DateOnly BaseDate = new(2026, 12, 10);

    private static ReportSessionRow Session(
        int id,
        DateOnly date,
        DailySessionStatus status,
        decimal? deliveryFee = null,
        decimal basicBudget = 5000m,
        decimal allowedExcess = 2000m) =>
        new(id, date, status, "مطعم الشيباني", basicBudget, allowedExcess, deliveryFee);

    [Fact]
    public void CompletenessStatus_AllEightStatesAndPrecedence_ResolvedDeterministically()
    {
        var missing = ReportFinancialProjection.BuildDailyReport(
            BaseDate,
            session: null,
            eligibleEmployeesCount: 0,
            orders: [],
            approvalsByOrder: new Dictionary<int, IReadOnlyList<ReportApprovalRow>>(),
            paymentsByOrder: new Dictionary<int, IReadOnlyList<OrderPaymentLedgerRow>>());
        Assert.Equal(FinancialCompletenessStatus.MissingSession, missing.FinancialCompletenessStatus);
        Assert.False(missing.SessionExists);

        Assert.Equal(
            FinancialCompletenessStatus.SessionNotClosed,
            ReportFinancialProjection.DetermineSingleSessionCompleteness(
                DailySessionStatus.Open, 0, 1, 500m, 1, null));

        Assert.Equal(
            FinancialCompletenessStatus.PendingApprovals,
            ReportFinancialProjection.DetermineSingleSessionCompleteness(
                DailySessionStatus.Closed, 1, 1, 500m, 1, null));

        Assert.Equal(
            FinancialCompletenessStatus.AwaitingCollectionAndDelivery,
            ReportFinancialProjection.DetermineSingleSessionCompleteness(
                DailySessionStatus.Closed, 1, 0, 500m, 1, null));

        Assert.Equal(
            FinancialCompletenessStatus.AwaitingExcessCollection,
            ReportFinancialProjection.DetermineSingleSessionCompleteness(
                DailySessionStatus.Closed, 1, 0, 500m, 1, 1000m));

        Assert.Equal(
            FinancialCompletenessStatus.AwaitingDeliveryFee,
            ReportFinancialProjection.DetermineSingleSessionCompleteness(
                DailySessionStatus.Exported, 1, 0, 0m, 0, null));

        Assert.Equal(
            FinancialCompletenessStatus.ZeroOrderCompleted,
            ReportFinancialProjection.DetermineSingleSessionCompleteness(
                DailySessionStatus.Completed, 0, 0, 0m, 0, 0m));

        Assert.Equal(
            FinancialCompletenessStatus.Complete,
            ReportFinancialProjection.DetermineSingleSessionCompleteness(
                DailySessionStatus.Completed, 2, 0, 0m, 0, 1200m));
    }

    [Fact]
    public void DailyReport_MixedStatusesAndSelfApprovals_SeparatesConfirmedFromProjectedPending()
    {
        var session = Session(10, BaseDate, DailySessionStatus.Closed, deliveryFee: null);
        var adminId = Guid.NewGuid();
        var empPaidId = Guid.NewGuid();
        var empRejectedId = Guid.NewGuid();
        var empPendingId = Guid.NewGuid();
        var reviewerId = Guid.NewGuid();

        ReportOrderRow[] orders =
        [
            // Confirmed self-approved excess order (Unpaid): 6200 = 5000 company + 1200 excess
            new(1, 101, 10, BaseDate, adminId, "Admin User", OrderStatus.Confirmed, 2, 1, 6200m),
            // Confirmed excess order collected after reversal + recollection (Paid): 6000 = 5000 + 1000
            new(2, 102, 10, BaseDate, empPaidId, "Paid Employee", OrderStatus.Confirmed, 1, 1, 6000m),
            // PendingApproval excess order (must NOT count in confirmed totals, MUST appear in ProjectedPending*)
            new(3, 103, 10, BaseDate, empPendingId, "Pending Employee", OrderStatus.PendingApproval, 1, 1, 5800m),
            // Rejected & Cancelled orders (excluded from financial totals)
            new(4, 104, 10, BaseDate, empRejectedId, "Rejected Employee", OrderStatus.Rejected, 1, 1, 5900m),
            new(5, 105, 10, BaseDate, Guid.NewGuid(), "Cancelled Employee", OrderStatus.Cancelled, 1, 1, 3000m),
            new(6, 106, 10, BaseDate, Guid.NewGuid(), "Draft Employee", OrderStatus.Draft, 1, 1, 4500m)
        ];

        var approvals = new Dictionary<int, IReadOnlyList<ReportApprovalRow>>
        {
            [1] = [new ReportApprovalRow(1, 1, 2, ApprovalDecision.Approved, adminId, 6200m, 1200m)],
            [2] = [new ReportApprovalRow(2, 2, 1, ApprovalDecision.Approved, reviewerId, 6000m, 1000m)],
            [4] = [new ReportApprovalRow(3, 4, 1, ApprovalDecision.Rejected, reviewerId, 5900m, 900m)]
        };

        var payments = new Dictionary<int, IReadOnlyList<OrderPaymentLedgerRow>>
        {
            [2] =
            [
                new(10, 2, 1, 1000m, PaymentTransactionType.Collection, null, new DateTime(2026, 12, 10, 11, 0, 0, DateTimeKind.Utc)),
                new(11, 2, 1, 1000m, PaymentTransactionType.Reversal, 10, new DateTime(2026, 12, 10, 11, 5, 0, DateTimeKind.Utc)),
                new(12, 2, 1, 1000m, PaymentTransactionType.Collection, null, new DateTime(2026, 12, 10, 11, 10, 0, DateTimeKind.Utc))
            ]
        };

        var report = ReportFinancialProjection.BuildDailyReport(
            BaseDate,
            session,
            eligibleEmployeesCount: 8,
            orders,
            approvals,
            payments);

        Assert.True(report.SessionExists);
        Assert.Equal(SystemDefaults.CurrencyCode, report.CurrencyCode);
        Assert.Equal(8, report.EligibleEmployeesCount);
        Assert.Equal(2, report.ConfirmedOrdersCount);
        Assert.Equal(6, report.EmployeesWithoutConfirmedOrderCount);
        Assert.Equal(12200m, report.TotalMealCost);
        Assert.Equal(10000m, report.TotalCompanyFoodShare);
        Assert.Equal(2200m, report.TotalEmployeeExcess);
        Assert.Equal(1000m, report.TotalCollectedExcess);
        Assert.Equal(1200m, report.TotalOutstandingExcess);
        Assert.Null(report.DeliveryFee);
        Assert.Null(report.CompanyTotalCost);
        Assert.Null(report.GrandTotal);
        Assert.Equal(1, report.EmployeesWithOutstandingExcessCount);
        Assert.Equal(1, report.SelfApprovedOrdersCount);
        Assert.Equal(1200m, report.SelfApprovedExcessTotal);
        Assert.Equal(5800m, report.ProjectedPendingMealCost);
        Assert.Equal(800m, report.ProjectedPendingExcess);
        Assert.Equal(FinancialCompletenessStatus.PendingApprovals, report.FinancialCompletenessStatus);
        Assert.Equal(2, report.Orders.Count);

        var adminLine = Assert.Single(report.Orders, o => o.OrderId == 1);
        Assert.True(adminLine.IsSelfApproved);
        Assert.Equal(ExcessPaymentStatus.Unpaid, adminLine.ExcessPaymentStatus);
        Assert.Equal(1200m, adminLine.OutstandingExcessAmount);

        var paidLine = Assert.Single(report.Orders, o => o.OrderId == 2);
        Assert.False(paidLine.IsSelfApproved);
        Assert.Equal(ExcessPaymentStatus.Paid, paidLine.ExcessPaymentStatus);
        Assert.Equal(1000m, paidLine.CollectedExcessAmount);
    }

    [Fact]
    public void PeriodReport_DeduplicatesUnpaidEmployees_CountsDeliveryOncePerSession_AndIgnoresMissingSessionsForUnknownFeeCount()
    {
        var day1 = BaseDate;
        var day2 = BaseDate.AddDays(1); // Missing session
        var day3 = BaseDate.AddDays(2);

        var s1 = Session(1, day1, DailySessionStatus.Completed, deliveryFee: 1000m);
        var s3 = Session(3, day3, DailySessionStatus.Closed, deliveryFee: null);

        var repeatedUnpaidUser = Guid.NewGuid();
        var otherUser = Guid.NewGuid();
        var reviewer = Guid.NewGuid();

        var ordersBySession = new Dictionary<int, IReadOnlyList<ReportOrderRow>>
        {
            [1] =
            [
                // Within budget order on Day 1: 4000 company, 0 excess
                new(10, 1, 1, day1, otherUser, "Within Emp", OrderStatus.Confirmed, 1, 1, 4000m)
            ],
            [3] =
            [
                // Unpaid excess on Day 3
                new(11, 2, 3, day3, repeatedUnpaidUser, "Unpaid Emp", OrderStatus.Confirmed, 1, 1, 6000m)
            ]
        };

        // Add another closed session Day 4 where the SAME employee also owes excess to prove deduplication
        var day4 = BaseDate.AddDays(3);
        var s4 = Session(4, day4, DailySessionStatus.Closed, deliveryFee: 500m);
        ordersBySession[4] =
        [
            new(12, 3, 4, day4, repeatedUnpaidUser, "Unpaid Emp", OrderStatus.Confirmed, 1, 1, 5500m)
        ];

        var approvals = new Dictionary<int, IReadOnlyList<ReportApprovalRow>>
        {
            [11] = [new ReportApprovalRow(1, 11, 1, ApprovalDecision.Approved, reviewer, 6000m, 1000m)],
            [12] = [new ReportApprovalRow(2, 12, 1, ApprovalDecision.Approved, reviewer, 5500m, 500m)]
        };

        var period = ReportFinancialProjection.BuildPeriodReport(
            day1,
            day4,
            [s1, s3, s4],
            new Dictionary<int, int> { [1] = 2, [3] = 2, [4] = 2 },
            ordersBySession,
            approvals,
            new Dictionary<int, IReadOnlyList<OrderPaymentLedgerRow>>());

        Assert.Equal(3, period.SessionsCount);
        Assert.Equal(1, period.MissingSessionsCount);
        Assert.Equal(0, period.ZeroOrderCompletedSessionsCount);
        Assert.Equal(1500m, period.KnownDeliveryFees);
        Assert.Equal(1, period.SessionsWithUnknownDeliveryFeeCount);
        Assert.Null(period.CompanyTotalCost);
        Assert.Null(period.GrandTotal);
        Assert.Equal(1, period.EmployeesWithOutstandingExcessCount); // Same employee on day3 + day4 deduplicated to 1
        Assert.Equal(FinancialCompletenessStatus.AwaitingCollectionAndDelivery, period.FinancialCompletenessStatus);
        Assert.Equal(4, period.DailyBreakdown.Count);
        Assert.False(period.DailyBreakdown[1].SessionExists);
        Assert.Equal(FinancialCompletenessStatus.MissingSession, period.DailyBreakdown[1].FinancialCompletenessStatus);
    }

    [Fact]
    public void EmployeeParticipation_IncludesDeactivatedAndAdminUsers_FiltersByOutstanding_AndPagesDeterministically()
    {
        var day1 = BaseDate;
        var s1 = Session(1, day1, DailySessionStatus.Closed, deliveryFee: null);

        var archivedEmpId = Guid.NewGuid();
        var adminUserId = Guid.NewGuid();
        var nonOrderingId = Guid.NewGuid();

        ReportParticipantRow[] participants =
        [
            new(1, 1, day1, archivedEmpId, "B Archive Emp", IsActive: false),
            new(2, 1, day1, adminUserId, "A Admin Self", IsActive: true),
            new(3, 1, day1, nonOrderingId, "C Non Orderer", IsActive: true)
        ];

        ReportOrderRow[] orders =
        [
            new(1, 1, 1, day1, archivedEmpId, "B Archive Emp", OrderStatus.Confirmed, 1, 1, 6000m),
            new(2, 2, 1, day1, adminUserId, "A Admin Self", OrderStatus.Confirmed, 1, 1, 5500m)
        ];

        var approvals = new Dictionary<int, IReadOnlyList<ReportApprovalRow>>
        {
            [1] = [new ReportApprovalRow(1, 1, 1, ApprovalDecision.Approved, adminUserId, 6000m, 1000m)],
            [2] = [new ReportApprovalRow(2, 2, 1, ApprovalDecision.Approved, adminUserId, 5500m, 500m)]
        };

        var payments = new Dictionary<int, IReadOnlyList<OrderPaymentLedgerRow>>
        {
            [1] = [new(1, 1, 1, 1000m, PaymentTransactionType.Collection, null, DateTime.UtcNow)]
        };

        var allPaged = ReportFinancialProjection.BuildEmployeeParticipation(
            [s1], participants, orders, approvals, payments, hasOutstandingExcessOnly: null, page: 1, pageSize: 2);

        Assert.Equal(3, allPaged.TotalCount);
        Assert.Equal(2, allPaged.Items.Count);
        Assert.Equal("A Admin Self", allPaged.Items[0].FullName);
        Assert.Equal(1, allPaged.Items[0].SelfApprovedOrdersCount);
        Assert.Equal(500m, allPaged.Items[0].TotalOutstandingExcess);
        Assert.False(allPaged.Items[1].IsActive);
        Assert.Equal(1000m, allPaged.Items[1].TotalCollectedExcess);

        var onlyOutstanding = ReportFinancialProjection.BuildEmployeeParticipation(
            [s1], participants, orders, approvals, payments, hasOutstandingExcessOnly: true, page: 1, pageSize: 10);
        var debtUser = Assert.Single(onlyOutstanding.Items);
        Assert.Equal(adminUserId, debtUser.UserId);
    }

    [Fact]
    public void BoundedDateRangeValidation_EnforcesMax366DaysAndOrdering()
    {
        var (from, to) = ReportsService.ValidateBoundedDateRange(new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 1));
        Assert.Equal(366, to.DayNumber - from.DayNumber + 1);

        Assert.Throws<AppValidationException>(() => ReportsService.ValidateBoundedDateRange(null, new DateOnly(2026, 1, 1)));
        Assert.Throws<AppValidationException>(() => ReportsService.ValidateBoundedDateRange(new DateOnly(2026, 2, 1), new DateOnly(2026, 1, 1)));
        Assert.Throws<AppValidationException>(() => ReportsService.ValidateBoundedDateRange(new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 2)));
    }

    [Fact]
    public void LedgerCorruption_ThrowsFinancialLedgerInconsistent()
    {
        var session = Session(1, BaseDate, DailySessionStatus.Closed, deliveryFee: null);
        ReportOrderRow[] orders =
        [
            new(1, 1, 1, BaseDate, Guid.NewGuid(), "Corrupt", OrderStatus.Confirmed, 1, 1, 6000m)
        ];

        var ex = Assert.Throws<ConflictException>(() =>
            ReportFinancialProjection.BuildDailyReport(
                BaseDate,
                session,
                eligibleEmployeesCount: 1,
                orders,
                approvalsByOrder: new Dictionary<int, IReadOnlyList<ReportApprovalRow>>(), // Missing required Approved row
                paymentsByOrder: new Dictionary<int, IReadOnlyList<OrderPaymentLedgerRow>>()));

        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, ex.ErrorCode);
    }

    [Fact]
    public void AuditJsonSanitizer_RedactsSensitivePropertiesWithoutCorruptingHashesOrFinancialMetadata()
    {
        const string inputJson =
            """{"userName":"ali","passwordHash":"AQAAAA...","nested":{"signingKey":"super-secret","temporaryPassword":"123","amount":1500},"exportContentHash":"sha256:abc123","deliveryFee":1000}""";

        var sanitized = AuditJsonSanitizer.Sanitize(inputJson);
        Assert.NotNull(sanitized);
        Assert.DoesNotContain("AQAAAA...", sanitized);
        Assert.DoesNotContain("super-secret", sanitized);
        Assert.DoesNotContain("123", sanitized.Replace("abc123", string.Empty, StringComparison.Ordinal));
        Assert.Contains("[REDACTED]", sanitized);
        Assert.Contains("sha256:abc123", sanitized);
        Assert.Contains("\"deliveryFee\":1000", sanitized);
    }
}
