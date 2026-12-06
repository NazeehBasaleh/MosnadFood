using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Reports;
using MasnadFood.Core.Enums;

namespace MasnadFood.Api.Features.Reports;

public sealed record ReportSessionRow(
    int Id,
    DateOnly BusinessDate,
    DailySessionStatus Status,
    string RestaurantName,
    decimal BasicBudget,
    decimal AllowedBudgetExcess,
    decimal? DeliveryFee);

public sealed record ReportParticipantRow(
    int Id,
    int DailySessionId,
    DateOnly BusinessDate,
    Guid UserId,
    string FullName,
    bool IsActive);

public sealed record ReportOrderRow(
    int OrderId,
    int DailyParticipantId,
    int DailySessionId,
    DateOnly BusinessDate,
    Guid EmployeeUserId,
    string EmployeeFullNameSnapshot,
    OrderStatus Status,
    int OrderRevision,
    int ItemsCount,
    decimal OrderTotal,
    DateTime? SubmittedAtUtc = null);

public sealed record ReportApprovalRow(
    int Id,
    int OrderId,
    int OrderRevision,
    ApprovalDecision Decision,
    Guid ReviewedByUserId,
    decimal OrderTotalSnapshot,
    decimal ExcessAmountSnapshot)
{
    public OrderApprovalIntegrityRow ToIntegrityRow() =>
        new(Id, OrderRevision, Decision, OrderTotalSnapshot, ExcessAmountSnapshot);
}

/// <summary>
/// Pure financial reporting projection engine that reconciles confirmed orders,
/// pending projections, self-approvals, append-only excess payments, session delivery fees,
/// and employee historical participation using canonical domain evaluators.
/// </summary>
public static class ReportFinancialProjection
{
    private sealed record EvaluatedSessionResult(
        ReportSessionRow Session,
        int EligibleEmployeesCount,
        int ConfirmedOrdersCount,
        int EmployeesWithoutConfirmedOrderCount,
        decimal TotalMealCost,
        decimal TotalCompanyFoodShare,
        decimal TotalEmployeeExcess,
        decimal TotalCollectedExcess,
        decimal TotalOutstandingExcess,
        decimal? DeliveryFee,
        decimal? CompanyTotalCost,
        decimal? GrandTotal,
        HashSet<Guid> UnpaidEmployeeIds,
        int SelfApprovedOrdersCount,
        decimal SelfApprovedExcessTotal,
        FinancialCompletenessStatus CompletenessStatus,
        decimal ProjectedPendingMealCost,
        decimal ProjectedPendingExcess,
        IReadOnlyList<DailyFinancialOrderLineDto> ConfirmedOrderLines);

    public static DailyFinancialReportDto BuildDailyReport(
        DateOnly businessDate,
        ReportSessionRow? session,
        int eligibleEmployeesCount,
        IReadOnlyList<ReportOrderRow> orders,
        IReadOnlyDictionary<int, IReadOnlyList<ReportApprovalRow>> approvalsByOrder,
        IReadOnlyDictionary<int, IReadOnlyList<OrderPaymentLedgerRow>> paymentsByOrder)
    {
        ArgumentNullException.ThrowIfNull(orders);
        ArgumentNullException.ThrowIfNull(approvalsByOrder);
        ArgumentNullException.ThrowIfNull(paymentsByOrder);

        if (session is null)
        {
            return new DailyFinancialReportDto(
                BusinessDate: businessDate,
                SessionExists: false,
                DailySessionId: null,
                SessionStatus: null,
                RestaurantName: null,
                EligibleEmployeesCount: 0,
                ConfirmedOrdersCount: 0,
                EmployeesWithoutConfirmedOrderCount: 0,
                TotalMealCost: 0m,
                TotalCompanyFoodShare: 0m,
                TotalEmployeeExcess: 0m,
                TotalCollectedExcess: 0m,
                TotalOutstandingExcess: 0m,
                DeliveryFee: null,
                CompanyTotalCost: null,
                GrandTotal: null,
                EmployeesWithOutstandingExcessCount: 0,
                SelfApprovedOrdersCount: 0,
                SelfApprovedExcessTotal: 0m,
                FinancialCompletenessStatus: FinancialCompletenessStatus.MissingSession,
                ProjectedPendingMealCost: 0m,
                ProjectedPendingExcess: 0m,
                CurrencyCode: SystemDefaults.CurrencyCode,
                Orders: []);
        }

        var evaluated = EvaluateSession(
            session,
            eligibleEmployeesCount,
            orders,
            approvalsByOrder,
            paymentsByOrder);

        return new DailyFinancialReportDto(
            BusinessDate: businessDate,
            SessionExists: true,
            DailySessionId: session.Id,
            SessionStatus: session.Status,
            RestaurantName: session.RestaurantName,
            EligibleEmployeesCount: evaluated.EligibleEmployeesCount,
            ConfirmedOrdersCount: evaluated.ConfirmedOrdersCount,
            EmployeesWithoutConfirmedOrderCount: evaluated.EmployeesWithoutConfirmedOrderCount,
            TotalMealCost: evaluated.TotalMealCost,
            TotalCompanyFoodShare: evaluated.TotalCompanyFoodShare,
            TotalEmployeeExcess: evaluated.TotalEmployeeExcess,
            TotalCollectedExcess: evaluated.TotalCollectedExcess,
            TotalOutstandingExcess: evaluated.TotalOutstandingExcess,
            DeliveryFee: evaluated.DeliveryFee,
            CompanyTotalCost: evaluated.CompanyTotalCost,
            GrandTotal: evaluated.GrandTotal,
            EmployeesWithOutstandingExcessCount: evaluated.UnpaidEmployeeIds.Count,
            SelfApprovedOrdersCount: evaluated.SelfApprovedOrdersCount,
            SelfApprovedExcessTotal: evaluated.SelfApprovedExcessTotal,
            FinancialCompletenessStatus: evaluated.CompletenessStatus,
            ProjectedPendingMealCost: evaluated.ProjectedPendingMealCost,
            ProjectedPendingExcess: evaluated.ProjectedPendingExcess,
            CurrencyCode: SystemDefaults.CurrencyCode,
            Orders: evaluated.ConfirmedOrderLines);
    }

    public static PeriodFinancialReportDto BuildPeriodReport(
        DateOnly fromDate,
        DateOnly toDate,
        IReadOnlyList<ReportSessionRow> sessions,
        IReadOnlyDictionary<int, int> eligibleCountBySession,
        IReadOnlyDictionary<int, IReadOnlyList<ReportOrderRow>> ordersBySession,
        IReadOnlyDictionary<int, IReadOnlyList<ReportApprovalRow>> approvalsByOrder,
        IReadOnlyDictionary<int, IReadOnlyList<OrderPaymentLedgerRow>> paymentsByOrder)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(eligibleCountBySession);
        ArgumentNullException.ThrowIfNull(ordersBySession);
        ArgumentNullException.ThrowIfNull(approvalsByOrder);
        ArgumentNullException.ThrowIfNull(paymentsByOrder);

        var sessionByDate = sessions.ToDictionary(s => s.BusinessDate);
        var evaluatedByDate = new Dictionary<DateOnly, EvaluatedSessionResult>(sessions.Count);

        foreach (var session in sessions)
        {
            var eligibleCount = eligibleCountBySession.GetValueOrDefault(session.Id, 0);
            var sessionOrders = ordersBySession.GetValueOrDefault(session.Id) ?? [];
            evaluatedByDate[session.BusinessDate] = EvaluateSession(
                session,
                eligibleCount,
                sessionOrders,
                approvalsByOrder,
                paymentsByOrder);
        }

        var totalCalendarDays = toDate.DayNumber - fromDate.DayNumber + 1;
        var dailyBreakdown = new List<PeriodDailyBreakdownDto>(totalCalendarDays);

        var sessionsCount = 0;
        var zeroOrderCompletedSessionsCount = 0;
        var missingSessionsCount = 0;
        var confirmedOrdersCount = 0;
        var totalMealCost = 0m;
        var totalCompanyFoodShare = 0m;
        var totalEmployeeExcess = 0m;
        var totalCollectedExcess = 0m;
        var totalOutstandingExcess = 0m;
        var knownDeliveryFees = 0m;
        var sessionsWithUnknownDeliveryFeeCount = 0;
        var selfApprovedOrdersCount = 0;
        var selfApprovedExcessTotal = 0m;
        var distinctUnpaidEmployeeIds = new HashSet<Guid>();

        var hasOpenSession = false;
        var hasPendingApprovals = false;

        for (var date = fromDate; date <= toDate; date = date.AddDays(1))
        {
            if (!sessionByDate.TryGetValue(date, out var session))
            {
                missingSessionsCount++;
                dailyBreakdown.Add(new PeriodDailyBreakdownDto(
                    BusinessDate: date,
                    SessionExists: false,
                    SessionStatus: null,
                    ConfirmedOrdersCount: 0,
                    TotalMealCost: 0m,
                    TotalCompanyFoodShare: 0m,
                    TotalEmployeeExcess: 0m,
                    TotalCollectedExcess: 0m,
                    TotalOutstandingExcess: 0m,
                    DeliveryFee: null,
                    CompanyTotalCost: null,
                    GrandTotal: null,
                    EmployeesWithOutstandingExcessCount: 0,
                    FinancialCompletenessStatus: FinancialCompletenessStatus.MissingSession));
                continue;
            }

            sessionsCount++;
            var eval = evaluatedByDate[date];

            if (session.Status is DailySessionStatus.Scheduled or DailySessionStatus.Open)
            {
                hasOpenSession = true;
            }

            if (eval.CompletenessStatus == FinancialCompletenessStatus.PendingApprovals)
            {
                hasPendingApprovals = true;
            }

            if (eval.CompletenessStatus == FinancialCompletenessStatus.ZeroOrderCompleted)
            {
                zeroOrderCompletedSessionsCount++;
            }

            confirmedOrdersCount += eval.ConfirmedOrdersCount;
            totalMealCost += eval.TotalMealCost;
            totalCompanyFoodShare += eval.TotalCompanyFoodShare;
            totalEmployeeExcess += eval.TotalEmployeeExcess;
            totalCollectedExcess += eval.TotalCollectedExcess;
            totalOutstandingExcess += eval.TotalOutstandingExcess;
            selfApprovedOrdersCount += eval.SelfApprovedOrdersCount;
            selfApprovedExcessTotal += eval.SelfApprovedExcessTotal;

            foreach (var unpaidUserId in eval.UnpaidEmployeeIds)
            {
                distinctUnpaidEmployeeIds.Add(unpaidUserId);
            }

            if (eval.DeliveryFee.HasValue)
            {
                knownDeliveryFees += eval.DeliveryFee.Value;
            }
            else
            {
                sessionsWithUnknownDeliveryFeeCount++;
            }

            dailyBreakdown.Add(new PeriodDailyBreakdownDto(
                BusinessDate: date,
                SessionExists: true,
                SessionStatus: session.Status,
                ConfirmedOrdersCount: eval.ConfirmedOrdersCount,
                TotalMealCost: eval.TotalMealCost,
                TotalCompanyFoodShare: eval.TotalCompanyFoodShare,
                TotalEmployeeExcess: eval.TotalEmployeeExcess,
                TotalCollectedExcess: eval.TotalCollectedExcess,
                TotalOutstandingExcess: eval.TotalOutstandingExcess,
                DeliveryFee: eval.DeliveryFee,
                CompanyTotalCost: eval.CompanyTotalCost,
                GrandTotal: eval.GrandTotal,
                EmployeesWithOutstandingExcessCount: eval.UnpaidEmployeeIds.Count,
                FinancialCompletenessStatus: eval.CompletenessStatus));
        }

        var canComputeFullCosts = sessionsCount > 0 && sessionsWithUnknownDeliveryFeeCount == 0;
        decimal? companyTotalCost = canComputeFullCosts ? totalCompanyFoodShare + knownDeliveryFees : null;
        decimal? grandTotal = canComputeFullCosts ? totalMealCost + knownDeliveryFees : null;

        var periodCompleteness = DeterminePeriodCompleteness(
            sessionsCount,
            zeroOrderCompletedSessionsCount,
            hasOpenSession,
            hasPendingApprovals,
            totalOutstandingExcess,
            distinctUnpaidEmployeeIds.Count,
            sessionsWithUnknownDeliveryFeeCount);

        return new PeriodFinancialReportDto(
            FromDate: fromDate,
            ToDate: toDate,
            SessionsCount: sessionsCount,
            ZeroOrderCompletedSessionsCount: zeroOrderCompletedSessionsCount,
            MissingSessionsCount: missingSessionsCount,
            ConfirmedOrdersCount: confirmedOrdersCount,
            TotalMealCost: totalMealCost,
            TotalCompanyFoodShare: totalCompanyFoodShare,
            TotalEmployeeExcess: totalEmployeeExcess,
            TotalCollectedExcess: totalCollectedExcess,
            TotalOutstandingExcess: totalOutstandingExcess,
            KnownDeliveryFees: knownDeliveryFees,
            SessionsWithUnknownDeliveryFeeCount: sessionsWithUnknownDeliveryFeeCount,
            CompanyTotalCost: companyTotalCost,
            GrandTotal: grandTotal,
            EmployeesWithOutstandingExcessCount: distinctUnpaidEmployeeIds.Count,
            SelfApprovedOrdersCount: selfApprovedOrdersCount,
            SelfApprovedExcessTotal: selfApprovedExcessTotal,
            FinancialCompletenessStatus: periodCompleteness,
            CurrencyCode: SystemDefaults.CurrencyCode,
            DailyBreakdown: dailyBreakdown);
    }

    public static PagedResponseDto<EmployeeParticipationReportItemDto> BuildEmployeeParticipation(
        IReadOnlyList<ReportSessionRow> sessions,
        IReadOnlyList<ReportParticipantRow> participants,
        IReadOnlyList<ReportOrderRow> orders,
        IReadOnlyDictionary<int, IReadOnlyList<ReportApprovalRow>> approvalsByOrder,
        IReadOnlyDictionary<int, IReadOnlyList<OrderPaymentLedgerRow>> paymentsByOrder,
        bool? hasOutstandingExcessOnly,
        int page,
        int pageSize)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(participants);
        ArgumentNullException.ThrowIfNull(orders);
        ArgumentNullException.ThrowIfNull(approvalsByOrder);
        ArgumentNullException.ThrowIfNull(paymentsByOrder);

        var sessionsById = sessions.ToDictionary(s => s.Id);
        var orderByParticipantId = orders.ToDictionary(o => o.DailyParticipantId);

        // Validate ledger and approval integrity per session consistently across all sessions in the scope
        foreach (var session in sessions)
        {
            var sessionOrders = orders.Where(o => o.DailySessionId == session.Id).ToList();
            _ = EvaluateSession(
                session,
                participants.Count(p => p.DailySessionId == session.Id),
                sessionOrders,
                approvalsByOrder,
                paymentsByOrder);
        }

        var accumulators = new Dictionary<Guid, EmployeeParticipationAccumulator>();

        foreach (var participant in participants)
        {
            if (!accumulators.TryGetValue(participant.UserId, out var acc))
            {
                acc = new EmployeeParticipationAccumulator(participant.UserId, participant.FullName, participant.IsActive);
                accumulators[participant.UserId] = acc;
            }

            acc.ParticipatedSessionsCount++;

            if (!orderByParticipantId.TryGetValue(participant.Id, out var order))
            {
                continue;
            }

            switch (order.Status)
            {
                case OrderStatus.Rejected:
                    acc.RejectedOrdersCount++;
                    break;
                case OrderStatus.Cancelled:
                    if (order.SubmittedAtUtc.HasValue)
                    {
                        acc.CancelledOrdersCount++;
                    }
                    break;
                case OrderStatus.Confirmed:
                    acc.ConfirmedOrdersCount++;
                    var session = sessionsById[order.DailySessionId];
                    var orderApprovals = approvalsByOrder.GetValueOrDefault(order.OrderId) ?? [];
                    var orderPayments = paymentsByOrder.GetValueOrDefault(order.OrderId) ?? [];

                    var (companyShare, employeeShare) = BudgetCalculator.CalculateShares(order.OrderTotal, session.BasicBudget);
                    acc.TotalMealCost += order.OrderTotal;
                    acc.TotalCompanyFoodShare += companyShare;
                    acc.TotalEmployeeExcess += employeeShare;

                    if (employeeShare > 0m)
                    {
                        var approvedRecord = orderApprovals.FirstOrDefault(a =>
                            a.OrderRevision == order.OrderRevision && a.Decision == ApprovalDecision.Approved);

                        if (approvedRecord is not null && approvedRecord.ReviewedByUserId == participant.UserId)
                        {
                            acc.SelfApprovedOrdersCount++;
                        }

                        var ledgerCheck = OrderPaymentLedgerEvaluator.Evaluate(
                            order.OrderRevision,
                            employeeShare,
                            orderPayments,
                            expectedOrderId: order.OrderId);

                        if (ledgerCheck.HasValidActiveCollection)
                        {
                            acc.TotalCollectedExcess += employeeShare;
                        }
                        else
                        {
                            acc.TotalOutstandingExcess += employeeShare;
                        }
                    }

                    break;
            }
        }

        IEnumerable<EmployeeParticipationReportItemDto> items = accumulators.Values
            .Select(acc => new EmployeeParticipationReportItemDto(
                UserId: acc.UserId,
                FullName: acc.FullName,
                IsActive: acc.IsActive,
                ParticipatedSessionsCount: acc.ParticipatedSessionsCount,
                ConfirmedOrdersCount: acc.ConfirmedOrdersCount,
                RejectedOrdersCount: acc.RejectedOrdersCount,
                CancelledOrdersCount: acc.CancelledOrdersCount,
                SelfApprovedOrdersCount: acc.SelfApprovedOrdersCount,
                TotalMealCost: acc.TotalMealCost,
                TotalCompanyFoodShare: acc.TotalCompanyFoodShare,
                TotalEmployeeExcess: acc.TotalEmployeeExcess,
                TotalCollectedExcess: acc.TotalCollectedExcess,
                TotalOutstandingExcess: acc.TotalOutstandingExcess));

        if (hasOutstandingExcessOnly == true)
        {
            items = items.Where(i => i.TotalOutstandingExcess > 0m);
        }
        else if (hasOutstandingExcessOnly == false)
        {
            items = items.Where(i => i.TotalOutstandingExcess == 0m);
        }

        var ordered = items
            .OrderBy(i => i.FullName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.UserId)
            .ToList();

        var totalCount = ordered.Count;
        var pagedItems = ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToArray();

        return PagedResponseDto<EmployeeParticipationReportItemDto>.Create(pagedItems, page, pageSize, totalCount);
    }

    private static EvaluatedSessionResult EvaluateSession(
        ReportSessionRow session,
        int eligibleEmployeesCount,
        IReadOnlyList<ReportOrderRow> sessionOrders,
        IReadOnlyDictionary<int, IReadOnlyList<ReportApprovalRow>> approvalsByOrder,
        IReadOnlyDictionary<int, IReadOnlyList<OrderPaymentLedgerRow>> paymentsByOrder)
    {
        var confirmedCount = 0;
        var pendingCount = 0;
        var totalMealCost = 0m;
        var totalCompanyFoodShare = 0m;
        var totalEmployeeExcess = 0m;
        var totalCollectedExcess = 0m;
        var selfApprovedOrdersCount = 0;
        var selfApprovedExcessTotal = 0m;
        var projectedPendingMealCost = 0m;
        var projectedPendingExcess = 0m;
        var unpaidEmployeeIds = new HashSet<Guid>();
        var confirmedOrderLines = new List<DailyFinancialOrderLineDto>();

        foreach (var order in sessionOrders.OrderBy(o => o.OrderId))
        {
            var orderApprovals = approvalsByOrder.GetValueOrDefault(order.OrderId) ?? [];
            var orderPayments = paymentsByOrder.GetValueOrDefault(order.OrderId) ?? [];

            var integrityRows = orderApprovals.Select(a => a.ToIntegrityRow()).ToArray();
            var approvalCheck = ApprovalIntegrityEvaluator.Evaluate(
                order.Status,
                order.OrderRevision,
                order.ItemsCount,
                order.OrderTotal,
                session.BasicBudget,
                session.AllowedBudgetExcess,
                integrityRows,
                hasPayments: orderPayments.Count > 0);

            if (!approvalCheck.IsConsistent)
            {
                throw new ConflictException(
                    ApiErrorCodes.FinancialLedgerInconsistent,
                    $"Financial approval integrity inconsistency detected on session '{session.Id}', order '{order.OrderId}': {approvalCheck.DiagnosticReason}");
            }

            switch (order.Status)
            {
                case OrderStatus.Draft:
                case OrderStatus.Rejected:
                case OrderStatus.Cancelled:
                    continue;
                case OrderStatus.PendingApproval:
                    pendingCount++;
                    projectedPendingMealCost += order.OrderTotal;
                    projectedPendingExcess += BudgetCalculator.CalculateShares(order.OrderTotal, session.BasicBudget).ProjectedEmployeeExcess;
                    continue;
                case OrderStatus.Confirmed:
                    break;
                default:
                    throw new ConflictException(
                        ApiErrorCodes.FinancialLedgerInconsistent,
                        $"Unsupported order status '{order.Status}' detected on order '{order.OrderId}'.");
            }

            var (companyShare, _) = BudgetCalculator.CalculateShares(order.OrderTotal, session.BasicBudget);
            var employeeShare = approvalCheck.AuthoritativeEmployeeShare;

            var ledgerCheck = OrderPaymentLedgerEvaluator.Evaluate(
                order.OrderRevision,
                employeeShare,
                orderPayments,
                expectedOrderId: order.OrderId);

            if (!ledgerCheck.IsConsistent)
            {
                throw new ConflictException(
                    ApiErrorCodes.FinancialLedgerInconsistent,
                    $"Payment ledger integrity inconsistency detected on session '{session.Id}', order '{order.OrderId}'.");
            }

            var isSelfApproved = false;
            if (employeeShare > 0m)
            {
                var approvedRecord = orderApprovals.FirstOrDefault(a =>
                    a.OrderRevision == order.OrderRevision && a.Decision == ApprovalDecision.Approved);

                isSelfApproved = approvedRecord is not null && approvedRecord.ReviewedByUserId == order.EmployeeUserId;
                if (isSelfApproved)
                {
                    selfApprovedOrdersCount++;
                    selfApprovedExcessTotal += employeeShare;
                }
            }

            ExcessPaymentStatus excessStatus;
            decimal collectedAmount;
            decimal outstandingAmount;

            if (employeeShare == 0m)
            {
                excessStatus = ExcessPaymentStatus.NotRequired;
                collectedAmount = 0m;
                outstandingAmount = 0m;
            }
            else if (ledgerCheck.HasValidActiveCollection)
            {
                excessStatus = ExcessPaymentStatus.Paid;
                collectedAmount = employeeShare;
                outstandingAmount = 0m;
            }
            else
            {
                excessStatus = ExcessPaymentStatus.Unpaid;
                collectedAmount = 0m;
                outstandingAmount = employeeShare;
                unpaidEmployeeIds.Add(order.EmployeeUserId);
            }

            confirmedCount++;
            totalMealCost += order.OrderTotal;
            totalCompanyFoodShare += companyShare;
            totalEmployeeExcess += employeeShare;
            totalCollectedExcess += collectedAmount;

            confirmedOrderLines.Add(new DailyFinancialOrderLineDto(
                OrderId: order.OrderId,
                EmployeeUserId: order.EmployeeUserId,
                EmployeeFullNameSnapshot: order.EmployeeFullNameSnapshot,
                OrderRevision: order.OrderRevision,
                IsSelfApproved: isSelfApproved,
                OrderTotal: order.OrderTotal,
                CompanyShare: companyShare,
                EmployeeShare: employeeShare,
                ExcessPaymentStatus: excessStatus,
                CollectedExcessAmount: collectedAmount,
                OutstandingExcessAmount: outstandingAmount));
        }

        var totalOutstandingExcess = totalEmployeeExcess - totalCollectedExcess;

        if (session.Status == DailySessionStatus.Completed)
        {
            if (pendingCount > 0
                || unpaidEmployeeIds.Count > 0
                || totalOutstandingExcess != 0m
                || !session.DeliveryFee.HasValue)
            {
                throw new ConflictException(
                    ApiErrorCodes.FinancialLedgerInconsistent,
                    $"Completed daily session '{session.Id}' violates completed financial invariants.");
            }
        }

        var employeesWithoutConfirmedOrderCount = Math.Max(0, eligibleEmployeesCount - confirmedCount);

        decimal? companyTotalCost = session.DeliveryFee.HasValue
            ? totalCompanyFoodShare + session.DeliveryFee.Value
            : null;
        decimal? grandTotal = session.DeliveryFee.HasValue
            ? totalMealCost + session.DeliveryFee.Value
            : null;

        var completeness = DetermineSingleSessionCompleteness(
            session.Status,
            confirmedCount,
            pendingCount,
            totalOutstandingExcess,
            unpaidEmployeeIds.Count,
            session.DeliveryFee);

        return new EvaluatedSessionResult(
            Session: session,
            EligibleEmployeesCount: eligibleEmployeesCount,
            ConfirmedOrdersCount: confirmedCount,
            EmployeesWithoutConfirmedOrderCount: employeesWithoutConfirmedOrderCount,
            TotalMealCost: totalMealCost,
            TotalCompanyFoodShare: totalCompanyFoodShare,
            TotalEmployeeExcess: totalEmployeeExcess,
            TotalCollectedExcess: totalCollectedExcess,
            TotalOutstandingExcess: totalOutstandingExcess,
            DeliveryFee: session.DeliveryFee,
            CompanyTotalCost: companyTotalCost,
            GrandTotal: grandTotal,
            UnpaidEmployeeIds: unpaidEmployeeIds,
            SelfApprovedOrdersCount: selfApprovedOrdersCount,
            SelfApprovedExcessTotal: selfApprovedExcessTotal,
            CompletenessStatus: completeness,
            ProjectedPendingMealCost: projectedPendingMealCost,
            ProjectedPendingExcess: projectedPendingExcess,
            ConfirmedOrderLines: confirmedOrderLines);
    }

    public static FinancialCompletenessStatus DetermineSingleSessionCompleteness(
        DailySessionStatus status,
        int confirmedOrdersCount,
        int pendingApprovalOrdersCount,
        decimal totalOutstandingExcess,
        int unpaidEmployeesCount,
        decimal? deliveryFee)
    {
        if (status is DailySessionStatus.Scheduled or DailySessionStatus.Open)
        {
            return FinancialCompletenessStatus.SessionNotClosed;
        }

        if (status == DailySessionStatus.Completed)
        {
            return confirmedOrdersCount == 0
                ? FinancialCompletenessStatus.ZeroOrderCompleted
                : FinancialCompletenessStatus.Complete;
        }

        if (pendingApprovalOrdersCount > 0)
        {
            return FinancialCompletenessStatus.PendingApprovals;
        }

        var hasUnpaidExcess = totalOutstandingExcess > 0m || unpaidEmployeesCount > 0;
        var missingDeliveryFee = !deliveryFee.HasValue;

        if (hasUnpaidExcess && missingDeliveryFee)
        {
            return FinancialCompletenessStatus.AwaitingCollectionAndDelivery;
        }

        if (hasUnpaidExcess)
        {
            return FinancialCompletenessStatus.AwaitingExcessCollection;
        }

        if (missingDeliveryFee)
        {
            return FinancialCompletenessStatus.AwaitingDeliveryFee;
        }

        return FinancialCompletenessStatus.Complete;
    }

    public static FinancialCompletenessStatus DeterminePeriodCompleteness(
        int sessionsCount,
        int zeroOrderCompletedSessionsCount,
        bool hasOpenSession,
        bool hasPendingApprovals,
        decimal totalOutstandingExcess,
        int unpaidEmployeesCount,
        int sessionsWithUnknownDeliveryFeeCount)
    {
        if (sessionsCount == 0)
        {
            return FinancialCompletenessStatus.MissingSession;
        }

        if (hasOpenSession)
        {
            return FinancialCompletenessStatus.SessionNotClosed;
        }

        if (hasPendingApprovals)
        {
            return FinancialCompletenessStatus.PendingApprovals;
        }

        var hasUnpaidExcess = totalOutstandingExcess > 0m || unpaidEmployeesCount > 0;
        var missingDeliveryFee = sessionsWithUnknownDeliveryFeeCount > 0;

        if (hasUnpaidExcess && missingDeliveryFee)
        {
            return FinancialCompletenessStatus.AwaitingCollectionAndDelivery;
        }

        if (hasUnpaidExcess)
        {
            return FinancialCompletenessStatus.AwaitingExcessCollection;
        }

        if (missingDeliveryFee)
        {
            return FinancialCompletenessStatus.AwaitingDeliveryFee;
        }

        return zeroOrderCompletedSessionsCount == sessionsCount
            ? FinancialCompletenessStatus.ZeroOrderCompleted
            : FinancialCompletenessStatus.Complete;
    }

    private sealed class EmployeeParticipationAccumulator(Guid userId, string fullName, bool isActive)
    {
        public Guid UserId { get; } = userId;
        public string FullName { get; } = fullName;
        public bool IsActive { get; } = isActive;
        public int ParticipatedSessionsCount { get; set; }
        public int ConfirmedOrdersCount { get; set; }
        public int RejectedOrdersCount { get; set; }
        public int CancelledOrdersCount { get; set; }
        public int SelfApprovedOrdersCount { get; set; }
        public decimal TotalMealCost { get; set; }
        public decimal TotalCompanyFoodShare { get; set; }
        public decimal TotalEmployeeExcess { get; set; }
        public decimal TotalCollectedExcess { get; set; }
        public decimal TotalOutstandingExcess { get; set; }
    }
}
