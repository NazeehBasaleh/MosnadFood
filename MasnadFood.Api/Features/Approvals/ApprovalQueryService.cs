using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.Approvals;

public sealed class ApprovalQueryService(ApplicationDbContext dbContext) : IApprovalQueryService
{
    private sealed record PendingOrderRow(
        int OrderId,
        int DailySessionId,
        DateOnly BusinessDate,
        DailySessionStatus SessionStatus,
        decimal BasicBudget,
        decimal AllowedBudgetExcess,
        Guid EmployeeUserId,
        string EmployeeFullNameSnapshot,
        int OrderRevision,
        DateTime? SubmittedAtUtc,
        byte[] RowVersion);

    private sealed record PendingOrderItemRow(
        int Id,
        int OrderId,
        int FoodItemId,
        string FoodItemNameSnapshot,
        string UnitSnapshot,
        decimal UnitPriceSnapshot,
        int Quantity);

    public async Task<PagedResponseDto<PendingApprovalOrderDto>> GetPendingAsync(
        Guid actingAdminUserId,
        PendingApprovalsQueryDto query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var filtered = dbContext.Orders
            .AsNoTracking()
            .Where(o => o.Status == OrderStatus.PendingApproval);

        if (query.DailySessionId.HasValue)
        {
            filtered = filtered.Where(o => o.DailyParticipant.DailySessionId == query.DailySessionId.Value);
        }

        if (query.BusinessDate.HasValue)
        {
            filtered = filtered.Where(o => o.DailyParticipant.DailySession.BusinessDate == query.BusinessDate.Value);
        }

        if (query.IsSelfApprovalOnly == true)
        {
            filtered = filtered.Where(o => o.DailyParticipant.UserId == actingAdminUserId);
        }
        else if (query.IsSelfApprovalOnly == false)
        {
            filtered = filtered.Where(o => o.DailyParticipant.UserId != actingAdminUserId);
        }

        var totalCount = await filtered.CountAsync(cancellationToken);
        if (totalCount == 0)
        {
            return PagedResponseDto<PendingApprovalOrderDto>.Create(
                Array.Empty<PendingApprovalOrderDto>(),
                query.Page,
                query.PageSize,
                totalCount: 0);
        }

        var rows = await filtered
            .OrderByDescending(o => o.DailyParticipant.DailySession.BusinessDate)
            .ThenBy(o => o.SubmittedAtUtc)
            .ThenBy(o => o.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(o => new PendingOrderRow(
                o.Id,
                o.DailyParticipant.DailySessionId,
                o.DailyParticipant.DailySession.BusinessDate,
                o.DailyParticipant.DailySession.Status,
                o.DailyParticipant.DailySession.BasicBudget,
                o.DailyParticipant.DailySession.AllowedBudgetExcess,
                o.DailyParticipant.UserId,
                o.DailyParticipant.EmployeeFullNameSnapshot,
                o.OrderRevision,
                o.SubmittedAtUtc,
                o.RowVersion))
            .ToListAsync(cancellationToken);

        var orderIds = rows.Select(r => r.OrderId).ToArray();
        var itemsByOrder = (await dbContext.OrderItems
            .AsNoTracking()
            .Where(i => orderIds.Contains(i.OrderId))
            .OrderBy(i => i.Id)
            .Select(i => new PendingOrderItemRow(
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

        var result = new PendingApprovalOrderDto[rows.Count];
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var rawItems = itemsByOrder.GetValueOrDefault(row.OrderId) ?? [];

            var budgetLines = rawItems
                .Select(x => new BudgetOrderLine(x.Quantity, x.UnitPriceSnapshot))
                .ToArray();

            var calc = BudgetCalculator.Calculate(budgetLines, row.BasicBudget, row.AllowedBudgetExcess);

            var itemDtos = rawItems
                .Select(x => new OrderItemDto(
                    x.Id,
                    x.FoodItemId,
                    x.FoodItemNameSnapshot,
                    x.UnitSnapshot,
                    x.UnitPriceSnapshot,
                    x.Quantity,
                    checked(x.Quantity * x.UnitPriceSnapshot)))
                .ToArray();

            result[i] = new PendingApprovalOrderDto(
                OrderId: row.OrderId,
                DailySessionId: row.DailySessionId,
                BusinessDate: row.BusinessDate,
                SessionStatus: row.SessionStatus,
                EmployeeUserId: row.EmployeeUserId,
                EmployeeFullNameSnapshot: row.EmployeeFullNameSnapshot,
                OrderRevision: row.OrderRevision,
                OrderTotal: calc.OrderTotal,
                BasicBudget: calc.BasicBudget,
                AllowedBudgetExcess: calc.AllowedBudgetExcess,
                CompanyShare: calc.CompanyShare,
                ProjectedEmployeeShare: calc.ProjectedEmployeeExcess,
                IsSelfApproval: row.EmployeeUserId == actingAdminUserId,
                SubmittedAtUtc: ContractValidationHelper.FromNullableUtcDateTime(row.SubmittedAtUtc)
                    ?? ContractValidationHelper.FromUtcDateTime(DateTime.UnixEpoch),
                Items: itemDtos,
                RowVersion: Convert.ToBase64String(row.RowVersion));
        }

        return PagedResponseDto<PendingApprovalOrderDto>.Create(result, query.Page, query.PageSize, totalCount);
    }

    public async Task<PagedResponseDto<OrderApprovalHistoryDto>> GetHistoryAsync(
        ApprovalHistoryQueryDto query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var filtered = dbContext.OrderApprovals.AsNoTracking();

        if (query.DailySessionId.HasValue)
        {
            filtered = filtered.Where(a => a.Order.DailyParticipant.DailySessionId == query.DailySessionId.Value);
        }

        if (query.BusinessDate.HasValue)
        {
            filtered = filtered.Where(a => a.Order.DailyParticipant.DailySession.BusinessDate == query.BusinessDate.Value);
        }

        if (query.Decision.HasValue)
        {
            filtered = filtered.Where(a => a.Decision == query.Decision.Value);
        }

        if (query.ReviewedByUserId.HasValue)
        {
            filtered = filtered.Where(a => a.ReviewedByUserId == query.ReviewedByUserId.Value);
        }

        if (query.IsSelfApprovalOnly == true)
        {
            filtered = filtered.Where(a => a.ReviewedByUserId == a.Order.DailyParticipant.UserId);
        }
        else if (query.IsSelfApprovalOnly == false)
        {
            filtered = filtered.Where(a => a.ReviewedByUserId != a.Order.DailyParticipant.UserId);
        }

        var totalCount = await filtered.CountAsync(cancellationToken);
        if (totalCount == 0)
        {
            return PagedResponseDto<OrderApprovalHistoryDto>.Create(
                Array.Empty<OrderApprovalHistoryDto>(),
                query.Page,
                query.PageSize,
                totalCount: 0);
        }

        var rows = await filtered
            .OrderByDescending(a => a.DecisionAtUtc)
            .ThenByDescending(a => a.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(a => new
            {
                a.Id,
                a.OrderId,
                DailySessionId = a.Order.DailyParticipant.DailySessionId,
                BusinessDate = a.Order.DailyParticipant.DailySession.BusinessDate,
                a.OrderRevision,
                EmployeeUserId = a.Order.DailyParticipant.UserId,
                EmployeeFullNameSnapshot = a.Order.DailyParticipant.EmployeeFullNameSnapshot,
                a.ReviewedByUserId,
                ReviewedByFullName = a.ReviewedByUser.FullName,
                IsSelfApproval = a.ReviewedByUserId == a.Order.DailyParticipant.UserId,
                a.Decision,
                a.DecisionNote,
                a.OrderTotalSnapshot,
                a.ExcessAmountSnapshot,
                a.DecisionAtUtc
            })
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(a => new OrderApprovalHistoryDto(
                Id: a.Id,
                OrderId: a.OrderId,
                DailySessionId: a.DailySessionId,
                BusinessDate: a.BusinessDate,
                OrderRevision: a.OrderRevision,
                EmployeeUserId: a.EmployeeUserId,
                EmployeeFullNameSnapshot: a.EmployeeFullNameSnapshot,
                ReviewedByUserId: a.ReviewedByUserId,
                ReviewedByFullName: a.ReviewedByFullName,
                IsSelfApproval: a.IsSelfApproval,
                Decision: a.Decision,
                DecisionNote: a.DecisionNote,
                OrderTotalSnapshot: a.OrderTotalSnapshot,
                ExcessAmountSnapshot: a.ExcessAmountSnapshot,
                DecisionAtUtc: ContractValidationHelper.FromUtcDateTime(a.DecisionAtUtc)))
            .ToArray();

        return PagedResponseDto<OrderApprovalHistoryDto>.Create(items, query.Page, query.PageSize, totalCount);
    }
}
