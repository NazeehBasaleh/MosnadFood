using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.DailySessions;

public sealed class DailySessionsService(
    ApplicationDbContext dbContext,
    IOrderingWindowEvaluator orderingWindowEvaluator,
    IDailySessionFinancialProjection financialProjection) : IDailySessionsService
{
    public async Task<CurrentDailySessionDto> GetCurrentAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var eval = await orderingWindowEvaluator.EvaluateForUserAsync(userId, cancellationToken);
        return eval.CurrentSession;
    }

    public async Task<PagedResponseDto<DailySessionSummaryDto>> GetPagedAsync(
        DailySessionsQueryDto query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var sessionsQuery = dbContext.DailySessions.AsNoTracking();

        if (query.FromDate.HasValue)
        {
            sessionsQuery = sessionsQuery.Where(s => s.BusinessDate >= query.FromDate.Value);
        }

        if (query.ToDate.HasValue)
        {
            sessionsQuery = sessionsQuery.Where(s => s.BusinessDate <= query.ToDate.Value);
        }

        if (query.Status.HasValue)
        {
            sessionsQuery = sessionsQuery.Where(s => s.Status == query.Status.Value);
        }

        var totalCount = await sessionsQuery.CountAsync(cancellationToken);

        var pageRows = await sessionsQuery
            .OrderByDescending(s => s.BusinessDate)
            .ThenByDescending(s => s.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(s => new
            {
                s.Id,
                s.BusinessDate,
                s.Status,
                s.RestaurantName,
                s.BasicBudget,
                s.AllowedBudgetExcess,
                s.OpeningTime,
                s.ClosingTime,
                s.DeliveryFee,
                s.RowVersion
            })
            .ToListAsync(cancellationToken);

        if (pageRows.Count == 0)
        {
            return PagedResponseDto<DailySessionSummaryDto>.Create(
                Array.Empty<DailySessionSummaryDto>(),
                query.Page,
                query.PageSize,
                totalCount);
        }

        var financials = await financialProjection.ProjectForSessionsAsync(
            pageRows.Select(r => new SessionFinancialProjectionInput(r.Id, r.Status, r.BasicBudget, r.AllowedBudgetExcess, r.DeliveryFee)).ToArray(),
            cancellationToken);

        var inconsistentSession = financials.Values.FirstOrDefault(f => !f.IsLedgerConsistent);
        if (inconsistentSession is not null)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Payment ledger inconsistency detected on daily session '{inconsistentSession.DailySessionId}' ({inconsistentSession.InconsistentLedgerOrdersCount} affected order(s)); financial summary cannot be safely computed.");
        }

        var items = pageRows.Select(r =>
        {
            var fin = financials[r.Id];
            return new DailySessionSummaryDto(
                r.Id,
                r.BusinessDate,
                r.Status,
                r.RestaurantName,
                r.BasicBudget,
                r.AllowedBudgetExcess,
                r.OpeningTime,
                r.ClosingTime,
                r.DeliveryFee,
                fin.ParticipantsCount,
                fin.ConfirmedOrdersCount,
                fin.PendingApprovalOrdersCount,
                fin.TotalMealCost,
                fin.TotalEmployeeExcess,
                fin.TotalCollectedExcess,
                fin.TotalOutstandingExcess,
                Convert.ToBase64String(r.RowVersion));
        }).ToArray();

        return PagedResponseDto<DailySessionSummaryDto>.Create(items, query.Page, query.PageSize, totalCount);
    }

    public async Task<DailySessionDetailDto> GetByIdAsync(
        int dailySessionId,
        CancellationToken cancellationToken)
    {
        var session = await dbContext.DailySessions
            .AsNoTracking()
            .Where(s => s.Id == dailySessionId)
            .Select(s => new
            {
                s.Id,
                s.BusinessDate,
                s.Status,
                s.RestaurantName,
                s.BasicBudget,
                s.AllowedBudgetExcess,
                s.OpeningTime,
                s.ClosingTime,
                s.DeliveryFee,
                s.OpenedAtUtc,
                s.ClosedAtUtc,
                s.ExportedAtUtc,
                s.ExportedByUserId,
                s.CompletedAtUtc,
                s.CompletedByUserId,
                s.CreatedAtUtc,
                s.UpdatedAtUtc,
                s.RowVersion
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (session is null)
        {
            throw new ResourceNotFoundException($"Daily session '{dailySessionId}' was not found.");
        }

        var financials = await financialProjection.ProjectForSessionsAsync(
            [new SessionFinancialProjectionInput(session.Id, session.Status, session.BasicBudget, session.AllowedBudgetExcess, session.DeliveryFee)],
            cancellationToken);

        var fin = financials[session.Id];
        if (!fin.IsLedgerConsistent)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Payment ledger inconsistency detected on daily session '{session.Id}' ({fin.InconsistentLedgerOrdersCount} affected order(s)); financial summary cannot be safely computed.");
        }

        return new DailySessionDetailDto(
            session.Id,
            session.BusinessDate,
            session.Status,
            session.RestaurantName,
            session.BasicBudget,
            session.AllowedBudgetExcess,
            session.OpeningTime,
            session.ClosingTime,
            session.DeliveryFee,
            fin.ParticipantsCount,
            fin.ConfirmedOrdersCount,
            fin.PendingApprovalOrdersCount,
            fin.DraftOrdersCount,
            fin.RejectedOrdersCount,
            fin.CancelledOrdersCount,
            fin.UnpaidExcessOrdersCount,
            fin.PaidExcessOrdersCount,
            fin.TotalMealCost,
            fin.TotalCompanyFoodShare,
            fin.TotalEmployeeExcess,
            fin.TotalCollectedExcess,
            fin.TotalOutstandingExcess,
            fin.CompanyTotalCost,
            fin.GrandTotal,
            fin.CanExport,
            fin.CanCompleteNormal,
            fin.CanCompleteZeroOrder,
            ContractValidationHelper.FromNullableUtcDateTime(session.OpenedAtUtc),
            ContractValidationHelper.FromNullableUtcDateTime(session.ClosedAtUtc),
            ContractValidationHelper.FromNullableUtcDateTime(session.ExportedAtUtc),
            session.ExportedByUserId,
            ContractValidationHelper.FromNullableUtcDateTime(session.CompletedAtUtc),
            session.CompletedByUserId,
            ContractValidationHelper.FromUtcDateTime(session.CreatedAtUtc),
            ContractValidationHelper.FromUtcDateTime(session.UpdatedAtUtc),
            Convert.ToBase64String(session.RowVersion));
    }
}
