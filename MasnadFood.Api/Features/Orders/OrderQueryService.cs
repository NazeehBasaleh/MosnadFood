using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.Orders;

public sealed class OrderQueryService(
    ApplicationDbContext dbContext,
    IOrderingWindowEvaluator orderingWindowEvaluator) : IOrderQueryService
{
    private sealed record OrderHeaderRow(
        int Id,
        int DailySessionId,
        DateOnly BusinessDate,
        DailySessionStatus SessionStatus,
        decimal BasicBudget,
        decimal AllowedBudgetExcess,
        Guid EmployeeUserId,
        string EmployeeFullNameSnapshot,
        OrderStatus Status,
        int OrderRevision,
        DateTime? SubmittedAtUtc,
        DateTime? CancelledAtUtc,
        DateTime CreatedAtUtc,
        DateTime UpdatedAtUtc,
        byte[] RowVersion);

    private sealed record OrderItemProjectionRow(
        int Id,
        int OrderId,
        int FoodItemId,
        string FoodItemNameSnapshot,
        string UnitSnapshot,
        decimal UnitPriceSnapshot,
        int Quantity);

    public async Task<MyTodayOrderDto> GetMyTodayAsync(Guid userId, CancellationToken cancellationToken)
    {
        var eval = await orderingWindowEvaluator.EvaluateForUserAsync(userId, cancellationToken);
        OrderDetailDto? orderDetail = null;

        if (eval.DailyParticipantId.HasValue)
        {
            var participantId = eval.DailyParticipantId.Value;
            var header = await QueryOrdersBase()
                .Where(o => o.DailyParticipantId == participantId)
                .Select(HeaderProjection)
                .FirstOrDefaultAsync(cancellationToken);

            if (header is not null)
            {
                orderDetail = await HydrateDetailAsync(header, cancellationToken);
            }
        }

        var canOrderNow = eval.CurrentSession.CanOrder;
        var status = orderDetail?.Status;
        var hasItems = orderDetail is not null && orderDetail.Items.Count > 0;
        var exceedsMax = orderDetail?.FinancialSummary.ExceedsMaxLimit ?? false;

        var canEditDraft = canOrderNow && (status is null || status == OrderStatus.Draft);
        var canSubmit = canOrderNow && status == OrderStatus.Draft && hasItems && !exceedsMax;
        var canReviseAndSubmit = canOrderNow
            && status is OrderStatus.PendingApproval or OrderStatus.Confirmed or OrderStatus.Rejected or OrderStatus.Cancelled;
        var canCancel = canOrderNow
            && status is OrderStatus.Draft or OrderStatus.PendingApproval or OrderStatus.Confirmed;

        return new MyTodayOrderDto(
            Session: eval.CurrentSession,
            Order: orderDetail,
            CanEditDraft: canEditDraft,
            CanSubmit: canSubmit,
            CanReviseAndSubmit: canReviseAndSubmit,
            CanCancel: canCancel);
    }

    public async Task<PagedResponseDto<OrderSummaryDto>> GetMyHistoryAsync(
        Guid userId,
        MyOrdersQueryDto query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var filtered = QueryOrdersBase()
            .Where(o => o.DailyParticipant.UserId == userId);

        if (query.FromDate.HasValue)
        {
            filtered = filtered.Where(o => o.DailyParticipant.DailySession.BusinessDate >= query.FromDate.Value);
        }

        if (query.ToDate.HasValue)
        {
            filtered = filtered.Where(o => o.DailyParticipant.DailySession.BusinessDate <= query.ToDate.Value);
        }

        if (query.Status.HasValue)
        {
            filtered = filtered.Where(o => o.Status == query.Status.Value);
        }

        var totalCount = await filtered.CountAsync(cancellationToken);
        if (totalCount == 0)
        {
            return PagedResponseDto<OrderSummaryDto>.Create(
                Array.Empty<OrderSummaryDto>(),
                query.Page,
                query.PageSize,
                totalCount: 0);
        }

        var pageHeaders = await filtered
            .OrderByDescending(o => o.DailyParticipant.DailySession.BusinessDate)
            .ThenByDescending(o => o.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(HeaderProjection)
            .ToListAsync(cancellationToken);

        var summaries = await HydrateSummariesAsync(pageHeaders, cancellationToken);
        return PagedResponseDto<OrderSummaryDto>.Create(summaries, query.Page, query.PageSize, totalCount);
    }

    public async Task<OrderDetailDto> GetByIdAsync(
        Guid actorUserId,
        bool isAdmin,
        int orderId,
        CancellationToken cancellationToken)
    {
        var header = await QueryOrdersBase()
            .Where(o => o.Id == orderId)
            .Select(HeaderProjection)
            .SingleOrDefaultAsync(cancellationToken);

        if (header is null)
        {
            throw new ResourceNotFoundException($"Order '{orderId}' was not found.");
        }

        if (!isAdmin && header.EmployeeUserId != actorUserId)
        {
            throw new ForbiddenOperationException(
                ApiErrorCodes.AuthResourceForbidden,
                "You do not have permission to access another employee's order.");
        }

        return await HydrateDetailAsync(header, cancellationToken);
    }

    public async Task<PagedResponseDto<OrderSummaryDto>> GetAdminOrdersAsync(
        AdminOrdersQueryDto query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var filtered = QueryOrdersBase();

        if (query.DailySessionId.HasValue)
        {
            filtered = filtered.Where(o => o.DailyParticipant.DailySessionId == query.DailySessionId.Value);
        }

        if (query.BusinessDate.HasValue)
        {
            filtered = filtered.Where(o => o.DailyParticipant.DailySession.BusinessDate == query.BusinessDate.Value);
        }

        if (query.Status.HasValue)
        {
            filtered = filtered.Where(o => o.Status == query.Status.Value);
        }

        if (query.UserId.HasValue)
        {
            filtered = filtered.Where(o => o.DailyParticipant.UserId == query.UserId.Value);
        }

        if (query.RequiresApprovalOnly == true)
        {
            filtered = filtered.Where(o =>
                (o.Items.Sum(i => (decimal?)(i.Quantity * i.UnitPriceSnapshot)) ?? 0m) > o.DailyParticipant.DailySession.BasicBudget);
        }
        else if (query.RequiresApprovalOnly == false)
        {
            filtered = filtered.Where(o =>
                (o.Items.Sum(i => (decimal?)(i.Quantity * i.UnitPriceSnapshot)) ?? 0m) <= o.DailyParticipant.DailySession.BasicBudget);
        }

        if (query.ExcessPaymentStatus.HasValue)
        {
            if (query.Status.HasValue && query.Status.Value != OrderStatus.Confirmed)
            {
                return PagedResponseDto<OrderSummaryDto>.Create(
                    Array.Empty<OrderSummaryDto>(),
                    query.Page,
                    query.PageSize,
                    totalCount: 0);
            }

            // Evaluate full approval + payment ledger integrity across all matching Confirmed candidates before pagination
            // so totalCount never relies on inconsistent payment rows or unapproved confirmed excesses.
            var allCandidateHeaders = await filtered
                .Where(o => o.Status == OrderStatus.Confirmed)
                .OrderByDescending(o => o.DailyParticipant.DailySession.BusinessDate)
                .ThenByDescending(o => o.Id)
                .Select(HeaderProjection)
                .ToListAsync(cancellationToken);

            if (allCandidateHeaders.Count == 0)
            {
                return PagedResponseDto<OrderSummaryDto>.Create(
                    Array.Empty<OrderSummaryDto>(),
                    query.Page,
                    query.PageSize,
                    totalCount: 0);
            }

            var evaluatedCandidates = await HydrateSummariesAsync(allCandidateHeaders, cancellationToken);
            var matched = evaluatedCandidates
                .Where(s => s.ExcessPaymentStatus == query.ExcessPaymentStatus.Value)
                .ToArray();

            var pagedMatched = matched
                .Skip((query.Page - 1) * query.PageSize)
                .Take(query.PageSize)
                .ToArray();

            return PagedResponseDto<OrderSummaryDto>.Create(pagedMatched, query.Page, query.PageSize, matched.Length);
        }

        var totalCount = await filtered.CountAsync(cancellationToken);
        if (totalCount == 0)
        {
            return PagedResponseDto<OrderSummaryDto>.Create(
                Array.Empty<OrderSummaryDto>(),
                query.Page,
                query.PageSize,
                totalCount: 0);
        }

        var pageHeaders = await filtered
            .OrderByDescending(o => o.DailyParticipant.DailySession.BusinessDate)
            .ThenByDescending(o => o.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(HeaderProjection)
            .ToListAsync(cancellationToken);

        var summaries = await HydrateSummariesAsync(pageHeaders, cancellationToken);
        return PagedResponseDto<OrderSummaryDto>.Create(summaries, query.Page, query.PageSize, totalCount);
    }

    private static readonly Expression<Func<Core.Entities.Order, OrderHeaderRow>> HeaderProjection =
        o => new OrderHeaderRow(
            o.Id,
            o.DailyParticipant.DailySessionId,
            o.DailyParticipant.DailySession.BusinessDate,
            o.DailyParticipant.DailySession.Status,
            o.DailyParticipant.DailySession.BasicBudget,
            o.DailyParticipant.DailySession.AllowedBudgetExcess,
            o.DailyParticipant.UserId,
            o.DailyParticipant.EmployeeFullNameSnapshot,
            o.Status,
            o.OrderRevision,
            o.SubmittedAtUtc,
            o.CancelledAtUtc,
            o.CreatedAtUtc,
            o.UpdatedAtUtc,
            o.RowVersion);

    private IQueryable<Core.Entities.Order> QueryOrdersBase() =>
        dbContext.Orders.AsNoTracking();

    private async Task<OrderDetailDto> HydrateDetailAsync(
        OrderHeaderRow header,
        CancellationToken cancellationToken)
    {
        var items = await dbContext.OrderItems
            .AsNoTracking()
            .Where(i => i.OrderId == header.Id)
            .OrderBy(i => i.Id)
            .Select(i => new OrderItemProjectionRow(
                i.Id,
                i.OrderId,
                i.FoodItemId,
                i.FoodItemNameSnapshot,
                i.UnitSnapshot,
                i.UnitPriceSnapshot,
                i.Quantity))
            .ToListAsync(cancellationToken);

        var approvals = await dbContext.OrderApprovals
            .AsNoTracking()
            .Where(a => a.OrderId == header.Id)
            .OrderBy(a => a.OrderRevision)
            .ThenBy(a => a.Id)
            .Select(a => new OrderApprovalSummaryDto(
                a.Id,
                a.OrderRevision,
                a.Decision,
                a.DecisionNote,
                a.OrderTotalSnapshot,
                a.ExcessAmountSnapshot,
                a.ReviewedByUserId,
                a.ReviewedByUser.FullName,
                ContractValidationHelper.FromUtcDateTime(a.DecisionAtUtc)))
            .ToListAsync(cancellationToken);

        var payments = await dbContext.OrderPayments
            .AsNoTracking()
            .Where(p => p.OrderId == header.Id)
            .Select(p => new OrderPaymentLedgerRow(
                p.Id,
                p.OrderId,
                p.OrderRevision,
                p.Amount,
                p.TransactionType,
                p.ReversedPaymentId,
                p.OccurredAtUtc))
            .ToListAsync(cancellationToken);

        var budgetLines = items
            .Select(i => new BudgetOrderLine(i.Quantity, i.UnitPriceSnapshot))
            .ToArray();

        var approvalIntegrityRows = approvals
            .Select(a => new OrderApprovalIntegrityRow(
                a.Id,
                a.OrderRevision,
                a.Decision,
                a.OrderTotalSnapshot,
                a.ExcessAmountSnapshot))
            .ToArray();

        var projected = OrderFinancialProjection.Build(
            header.Id,
            header.Status,
            header.OrderRevision,
            header.SessionStatus,
            header.BasicBudget,
            header.AllowedBudgetExcess,
            budgetLines,
            payments,
            approvalIntegrityRows);

        var itemDtos = items
            .Select(i => new OrderItemDto(
                i.Id,
                i.FoodItemId,
                i.FoodItemNameSnapshot,
                i.UnitSnapshot,
                i.UnitPriceSnapshot,
                i.Quantity,
                checked(i.Quantity * i.UnitPriceSnapshot)))
            .ToArray();

        return new OrderDetailDto(
            Id: header.Id,
            DailySessionId: header.DailySessionId,
            BusinessDate: header.BusinessDate,
            SessionStatus: header.SessionStatus,
            EmployeeUserId: header.EmployeeUserId,
            EmployeeFullNameSnapshot: header.EmployeeFullNameSnapshot,
            Status: header.Status,
            OrderRevision: header.OrderRevision,
            FinancialSummary: projected.FinancialSummary,
            Items: itemDtos,
            ApprovalHistory: approvals,
            SubmittedAtUtc: ContractValidationHelper.FromNullableUtcDateTime(header.SubmittedAtUtc),
            CancelledAtUtc: ContractValidationHelper.FromNullableUtcDateTime(header.CancelledAtUtc),
            CreatedAtUtc: ContractValidationHelper.FromUtcDateTime(header.CreatedAtUtc),
            UpdatedAtUtc: ContractValidationHelper.FromUtcDateTime(header.UpdatedAtUtc),
            RowVersion: Convert.ToBase64String(header.RowVersion));
    }

    private async Task<OrderSummaryDto[]> HydrateSummariesAsync(
        IReadOnlyList<OrderHeaderRow> headers,
        CancellationToken cancellationToken)
    {
        if (headers.Count == 0)
        {
            return Array.Empty<OrderSummaryDto>();
        }

        var orderIds = headers.Select(h => h.Id).ToArray();

        var itemsByOrder = (await dbContext.OrderItems
            .AsNoTracking()
            .Where(i => orderIds.Contains(i.OrderId))
            .Select(i => new OrderItemProjectionRow(
                i.Id,
                i.OrderId,
                i.FoodItemId,
                i.FoodItemNameSnapshot,
                i.UnitSnapshot,
                i.UnitPriceSnapshot,
                i.Quantity))
            .ToListAsync(cancellationToken))
            .GroupBy(i => i.OrderId)
            .ToDictionary(g => g.Key, g => g.ToList());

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

        var result = new OrderSummaryDto[headers.Count];
        for (var i = 0; i < headers.Count; i++)
        {
            var header = headers[i];
            var orderItems = itemsByOrder.GetValueOrDefault(header.Id) ?? [];
            var orderPayments = paymentsByOrder.GetValueOrDefault(header.Id) ?? [];
            var orderApprovals = approvalsByOrder.GetValueOrDefault(header.Id) ?? [];

            var budgetLines = orderItems
                .Select(x => new BudgetOrderLine(x.Quantity, x.UnitPriceSnapshot))
                .ToArray();

            var projected = OrderFinancialProjection.Build(
                header.Id,
                header.Status,
                header.OrderRevision,
                header.SessionStatus,
                header.BasicBudget,
                header.AllowedBudgetExcess,
                budgetLines,
                orderPayments,
                orderApprovals);

            result[i] = new OrderSummaryDto(
                Id: header.Id,
                DailySessionId: header.DailySessionId,
                BusinessDate: header.BusinessDate,
                EmployeeUserId: header.EmployeeUserId,
                EmployeeFullNameSnapshot: header.EmployeeFullNameSnapshot,
                Status: header.Status,
                OrderRevision: header.OrderRevision,
                ItemsCount: orderItems.Count,
                OrderTotal: projected.FinancialSummary.OrderTotal,
                CompanyShare: projected.FinancialSummary.CompanyShare,
                EmployeeShare: projected.SummaryEmployeeShare,
                ExcessPaymentStatus: projected.SummaryExcessPaymentStatus,
                CollectedExcessAmount: projected.SummaryCollectedExcessAmount,
                OutstandingExcessAmount: projected.SummaryOutstandingExcessAmount,
                SubmittedAtUtc: ContractValidationHelper.FromNullableUtcDateTime(header.SubmittedAtUtc),
                CancelledAtUtc: ContractValidationHelper.FromNullableUtcDateTime(header.CancelledAtUtc),
                UpdatedAtUtc: ContractValidationHelper.FromUtcDateTime(header.UpdatedAtUtc),
                RowVersion: Convert.ToBase64String(header.RowVersion));
        }

        return result;
    }
}
