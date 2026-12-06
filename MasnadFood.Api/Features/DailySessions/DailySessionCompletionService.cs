using System.Data;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Infrastructure.Auditing;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.DailySessions;

public interface IDailySessionCompletionService
{
    Task<DailySessionDetailDto> CompleteSessionAsync(
        Guid actorAdminId,
        int dailySessionId,
        CompleteDailySessionRequestDto request,
        CancellationToken cancellationToken);
}

/// <summary>
/// Implements transactional final completion of daily lunch sessions for both Normal meal settlement
/// (AD-10, FIN-11) and ZeroOrder completion (AD-07) without fabricating restaurant export records.
/// </summary>
public sealed class DailySessionCompletionService(
    ApplicationDbContext dbContext,
    IAdminActorValidator adminActorValidator,
    IDailySessionsService dailySessionsService,
    IAuditWriter auditWriter,
    TimeProvider timeProvider) : IDailySessionCompletionService
{
    public async Task<DailySessionDetailDto> CompleteSessionAsync(
        Guid actorAdminId,
        int dailySessionId,
        CompleteDailySessionRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var expectedRowVersion = Convert.FromBase64String(request.RowVersion);
        ValidateMonetaryDeliveryFee(request.DeliveryFee);

        if (!Enum.IsDefined(request.CompletionMode))
        {
            throw new AppValidationException("Invalid session completion mode.");
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        // Lock hierarchy: UserSecurity (3, Shared) -> DailySession (4, Exclusive).
        await AppLockHelper.AcquireSharedTransactionLockAsync(
            dbContext,
            AppLockResources.UserSecurity(actorAdminId),
            cancellationToken);

        await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

        var sessionBusinessDate = await dbContext.DailySessions
            .AsNoTracking()
            .Where(s => s.Id == dailySessionId)
            .Select(s => (DateOnly?)s.BusinessDate)
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new ResourceNotFoundException($"Daily session '{dailySessionId}' was not found.");

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.DailySession(sessionBusinessDate),
            cancellationToken);

        var session = await dbContext.DailySessions
            .SingleOrDefaultAsync(s => s.Id == dailySessionId, cancellationToken)
            ?? throw new ResourceNotFoundException($"Daily session '{dailySessionId}' was not found.");

        if (!session.RowVersion.SequenceEqual(expectedRowVersion))
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                "The daily session was modified concurrently. Please reload and retry.");
        }

        var companyNow = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);
        var orderingWindowEnded = companyNow.BusinessDate > session.BusinessDate
            || (companyNow.BusinessDate == session.BusinessDate && companyNow.LocalTime >= session.ClosingTime);

        if (session.Status is DailySessionStatus.Scheduled or DailySessionStatus.Open or DailySessionStatus.Completed
            || !orderingWindowEnded)
        {
            throw new ConflictException(
                ApiErrorCodes.InvalidSessionStateTransition,
                $"Daily session '{dailySessionId}' cannot be completed when status is '{session.Status}'.");
        }

        var eval = await SessionTransactionFinancialEvaluator.EvaluateAsync(
            dbContext,
            session.Id,
            session.BasicBudget,
            session.AllowedBudgetExcess,
            cancellationToken);

        if (eval.PendingApprovalOrdersCount > 0)
        {
            throw new ConflictException(
                ApiErrorCodes.InvalidSessionStateTransition,
                $"Cannot complete session '{dailySessionId}' while {eval.PendingApprovalOrdersCount} pending excess approval(s) remain unresolved.");
        }

        var previousStatus = session.Status;

        if (request.CompletionMode == DailySessionCompletionMode.Normal)
        {
            CompleteNormal(actorAdminId, session, eval, request, companyNow.UtcNow, previousStatus);
        }
        else
        {
            CompleteZeroOrder(actorAdminId, session, eval, request, companyNow.UtcNow, previousStatus);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await dailySessionsService.GetByIdAsync(session.Id, cancellationToken);
    }

    private void CompleteNormal(
        Guid actorAdminId,
        DailySession session,
        SingleSessionEvaluationResult eval,
        CompleteDailySessionRequestDto request,
        DateTime utcNow,
        DailySessionStatus previousStatus)
    {
        if (request.ReceiptConfirmed != true || request.RestaurantSettlementConfirmed != true)
        {
            throw new AppValidationException(
                "Both ReceiptConfirmed and RestaurantSettlementConfirmed must be true for normal completion.");
        }

        if (session.Status == DailySessionStatus.Closed)
        {
            if (eval.ConfirmedOrdersCount == 0)
            {
                throw new ConflictException(
                    ApiErrorCodes.InvalidCompletionMode,
                    $"Session '{session.Id}' has zero confirmed orders and must be completed using ZeroOrder mode.");
            }

            throw new ConflictException(
                ApiErrorCodes.InvalidSessionStateTransition,
                $"Session '{session.Id}' must be exported to the restaurant before normal completion.");
        }

        // Session is Exported
        if (!session.ExportedAtUtc.HasValue || !session.ExportedByUserId.HasValue || eval.ConfirmedOrdersCount == 0)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Exported session '{session.Id}' is missing valid export metadata or confirmed orders.");
        }

        if (eval.TotalOutstandingExcess > 0m || eval.UnpaidExcessOrdersCount > 0)
        {
            throw new ConflictException(
                ApiErrorCodes.SessionCompletionBlockedUnpaidExcess,
                $"Cannot complete session '{session.Id}' while {eval.UnpaidExcessOrdersCount} employee(s) have unpaid excess totaling {eval.TotalOutstandingExcess:0.00}.",
                details: new OutstandingExcessErrorDetailDto(
                    eval.TotalOutstandingExcess,
                    eval.UnpaidExcessOrdersCount,
                    eval.UnpaidOrderIds));
        }

        decimal companyTotalCost;
        decimal grandTotal;
        try
        {
            checked
            {
                companyTotalCost = eval.TotalCompanyFoodShare + request.DeliveryFee;
                grandTotal = eval.TotalMealCost + request.DeliveryFee;
            }
        }
        catch (OverflowException)
        {
            throw new AppValidationException("Delivery fee causes monetary total overflow.");
        }

        if (companyTotalCost > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2
            || grandTotal > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2)
        {
            throw new AppValidationException("Final settlement total exceeds supported decimal(18,2) range.");
        }

        session.DeliveryFee = request.DeliveryFee;
        session.Status = DailySessionStatus.Completed;
        session.CompletedAtUtc = utcNow;
        session.CompletedByUserId = actorAdminId;
        session.UpdatedAtUtc = utcNow;

        auditWriter.StageUserEvent(
            actorAdminId,
            "DailySessionCompleted",
            nameof(DailySession),
            session.Id.ToString(),
            newValues: new
            {
                dailySessionId = session.Id,
                businessDate = session.BusinessDate,
                completionMode = nameof(DailySessionCompletionMode.Normal),
                previousStatus = previousStatus.ToString(),
                newStatus = nameof(DailySessionStatus.Completed),
                completedByUserId = actorAdminId,
                completedAtUtc = utcNow,
                receiptConfirmed = true,
                restaurantSettlementConfirmed = true,
                deliveryFee = request.DeliveryFee,
                totalMealCost = eval.TotalMealCost,
                totalCompanyFoodShare = eval.TotalCompanyFoodShare,
                totalEmployeeExcess = eval.TotalEmployeeExcess,
                totalCollectedExcess = eval.TotalCollectedExcess,
                totalOutstandingExcess = eval.TotalOutstandingExcess,
                companyTotalCost,
                grandTotal
            });
    }

    private void CompleteZeroOrder(
        Guid actorAdminId,
        DailySession session,
        SingleSessionEvaluationResult eval,
        CompleteDailySessionRequestDto request,
        DateTime utcNow,
        DailySessionStatus previousStatus)
    {
        if (request.DeliveryFee != 0m || request.ReceiptConfirmed == true || request.RestaurantSettlementConfirmed == true)
        {
            throw new AppValidationException(
                "ZeroOrder completion requires DeliveryFee = 0 and must not assert restaurant receipt or settlement confirmations.");
        }

        if (session.Status != DailySessionStatus.Closed)
        {
            throw new ConflictException(
                ApiErrorCodes.InvalidCompletionMode,
                $"ZeroOrder completion requires a Closed session without export (current status: '{session.Status}').");
        }

        if (session.ExportedAtUtc.HasValue || session.ExportedByUserId.HasValue)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Closed session '{session.Id}' unexpectedly contains restaurant export metadata.");
        }

        if (eval.ConfirmedOrdersCount > 0 || eval.TotalEmployeeExcess != 0m)
        {
            throw new ConflictException(
                ApiErrorCodes.InvalidCompletionMode,
                $"ZeroOrder completion is prohibited when session '{session.Id}' contains confirmed orders.");
        }

        session.DeliveryFee = 0m;
        session.Status = DailySessionStatus.Completed;
        session.CompletedAtUtc = utcNow;
        session.CompletedByUserId = actorAdminId;
        session.UpdatedAtUtc = utcNow;

        auditWriter.StageUserEvent(
            actorAdminId,
            "DailySessionZeroOrderCompleted",
            nameof(DailySession),
            session.Id.ToString(),
            newValues: new
            {
                dailySessionId = session.Id,
                businessDate = session.BusinessDate,
                completionMode = nameof(DailySessionCompletionMode.ZeroOrder),
                previousStatus = previousStatus.ToString(),
                newStatus = nameof(DailySessionStatus.Completed),
                completedByUserId = actorAdminId,
                completedAtUtc = utcNow,
                receiptConfirmed = (bool?)null,
                restaurantSettlementConfirmed = (bool?)null,
                deliveryFee = 0m,
                totalMealCost = 0m,
                totalCompanyFoodShare = 0m,
                totalEmployeeExcess = 0m,
                totalCollectedExcess = 0m,
                totalOutstandingExcess = 0m,
                companyTotalCost = 0m,
                grandTotal = 0m,
                preservedDraftOrdersCount = eval.DraftOrdersCount,
                preservedRejectedOrdersCount = eval.RejectedOrdersCount,
                preservedCancelledOrdersCount = eval.CancelledOrdersCount
            });
    }

    private static void ValidateMonetaryDeliveryFee(decimal deliveryFee)
    {
        if (deliveryFee < 0m
            || deliveryFee > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2
            || decimal.Round(deliveryFee, 2, MidpointRounding.ToZero) != deliveryFee)
        {
            throw new AppValidationException(
                "DeliveryFee must be a valid non-negative decimal(18,2) amount.");
        }
    }
}

