using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Infrastructure.Auditing;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.Approvals;

public sealed class ApprovalsService(
    ApplicationDbContext dbContext,
    IAdminActorValidator adminActorValidator,
    IAuditWriter auditWriter,
    TimeProvider timeProvider) : IApprovalsService
{
    public Task<OrderDetailDto> ApproveAsync(
        Guid actorAdminId,
        int orderId,
        OrderApprovalDecisionRequestDto request,
        CancellationToken cancellationToken) =>
        ExecuteDecisionAsync(actorAdminId, orderId, ApprovalDecision.Approved, request, cancellationToken);

    public Task<OrderDetailDto> RejectAsync(
        Guid actorAdminId,
        int orderId,
        OrderApprovalDecisionRequestDto request,
        CancellationToken cancellationToken) =>
        ExecuteDecisionAsync(actorAdminId, orderId, ApprovalDecision.Rejected, request, cancellationToken);

    private async Task<OrderDetailDto> ExecuteDecisionAsync(
        Guid actorAdminId,
        int orderId,
        ApprovalDecision decision,
        OrderApprovalDecisionRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var rowVersionBytes = Convert.FromBase64String(request.RowVersion);
        var normalizedNote = string.IsNullOrWhiteSpace(request.DecisionNote)
            ? null
            : request.DecisionNote.Trim();

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        // Canonical lock hierarchy: UserSecurity (3, Shared) -> DailySession (4, Exclusive).
        // Do NOT acquire MenuCatalog (5) because approvals use historical submitted snapshots strictly.
        await AppLockHelper.AcquireSharedTransactionLockAsync(
            dbContext,
            AppLockResources.UserSecurity(actorAdminId),
            cancellationToken);

        await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

        var businessDate = await dbContext.Orders
            .AsNoTracking()
            .Where(o => o.Id == orderId)
            .Select(o => (DateOnly?)o.DailyParticipant.DailySession.BusinessDate)
            .SingleOrDefaultAsync(cancellationToken);

        if (!businessDate.HasValue)
        {
            throw new ResourceNotFoundException($"Order '{orderId}' was not found.");
        }

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.DailySession(businessDate.Value),
            cancellationToken);

        var (_, _, _, utcNow) = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);

        var order = await dbContext.Orders
            .Include(o => o.DailyParticipant)
                .ThenInclude(p => p.DailySession)
            .Include(o => o.Items.OrderBy(i => i.Id))
            .Include(o => o.Approvals.OrderBy(a => a.OrderRevision).ThenBy(a => a.Id))
                .ThenInclude(a => a.ReviewedByUser)
            .Include(o => o.Payments)
            .SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken)
            ?? throw new ResourceNotFoundException($"Order '{orderId}' was not found.");

        var participant = order.DailyParticipant;
        var session = participant.DailySession;

        if (session.Status is not (DailySessionStatus.Open or DailySessionStatus.Closed))
        {
            throw new ConflictException(
                ApiErrorCodes.InvalidSessionStateTransition,
                $"Approval or rejection decisions are not permitted when the daily session is '{session.Status}'.");
        }

        if (request.OrderRevision != order.OrderRevision)
        {
            throw new ConflictException(
                ApiErrorCodes.OrderRevisionConflict,
                $"Order revision conflict: expected revision {request.OrderRevision}, current revision is {order.OrderRevision}.",
                details: new OrderRevisionConflictErrorDetailDto(request.OrderRevision, order.OrderRevision));
        }

        if (!order.RowVersion.SequenceEqual(rowVersionBytes))
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                "The order was modified by another operation. Please reload and retry.");
        }

        if (order.Status != OrderStatus.PendingApproval)
        {
            throw new ConflictException(
                ApiErrorCodes.InvalidOrderStateTransition,
                $"Only PendingApproval orders can be reviewed (current status: '{order.Status}').");
        }

        if (order.Payments.Count > 0)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Pending order '{order.Id}' contains incompatible payment ledger records.");
        }

        if (order.Approvals.Any(a => a.OrderRevision == order.OrderRevision))
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                $"An approval decision already exists for order '{order.Id}' revision {order.OrderRevision}.");
        }

        if (order.Items.Count == 0)
        {
            throw new BusinessRuleException(
                ApiErrorCodes.OrderEmptyItems,
                "Cannot review an order with no historical food items.",
                StatusCodes.Status422UnprocessableEntity);
        }

        var historicalLines = order.Items
            .Select(i => new BudgetOrderLine(i.Quantity, i.UnitPriceSnapshot))
            .ToArray();

        var calc = BudgetCalculator.Calculate(
            historicalLines,
            session.BasicBudget,
            session.AllowedBudgetExcess);

        if (!calc.RequiresApproval)
        {
            throw new ConflictException(
                ApiErrorCodes.InvalidOrderStateTransition,
                "Orders within the session basic budget do not require manual approval or rejection.");
        }

        BudgetCalculator.EnsureWithinMaxLimit(calc, SystemDefaults.CurrencyCode);

        var reviewerFullName = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == actorAdminId)
            .Select(u => u.FullName)
            .SingleAsync(cancellationToken);

        var approval = new OrderApproval(
            orderId: order.Id,
            orderRevision: order.OrderRevision,
            reviewedByUserId: actorAdminId,
            decision: decision,
            orderTotalSnapshot: calc.OrderTotal,
            excessAmountSnapshot: calc.ProjectedEmployeeExcess,
            decisionAtUtc: utcNow,
            decisionNote: normalizedNote);

        var previousStatus = order.Status;
        var targetStatus = decision == ApprovalDecision.Approved
            ? OrderStatus.Confirmed
            : OrderStatus.Rejected;

        dbContext.Entry(order).Property(o => o.RowVersion).OriginalValue = rowVersionBytes;
        order.Status = targetStatus;
        order.UpdatedAtUtc = utcNow;
        dbContext.Entry(order).Property(o => o.UpdatedAtUtc).IsModified = true;

        dbContext.OrderApprovals.Add(approval);

        var isSelfApproval = actorAdminId == participant.UserId;
        var auditAction = decision == ApprovalDecision.Approved ? "OrderApproved" : "OrderRejected";

        auditWriter.StageUserEvent(
            actorAdminId,
            auditAction,
            nameof(Order),
            order.Id.ToString(),
            oldValues: new
            {
                status = previousStatus.ToString(),
                orderRevision = order.OrderRevision
            },
            newValues: new
            {
                orderId = order.Id,
                dailySessionId = session.Id,
                employeeUserId = participant.UserId,
                reviewedByUserId = actorAdminId,
                orderRevision = order.OrderRevision,
                previousStatus = previousStatus.ToString(),
                newStatus = targetStatus.ToString(),
                decision = decision.ToString(),
                decisionNote = normalizedNote,
                orderTotalSnapshot = calc.OrderTotal,
                excessAmountSnapshot = calc.ProjectedEmployeeExcess,
                isSelfApproval,
                decisionAtUtc = utcNow
            });

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                "The order was modified concurrently. Please reload and retry.");
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                $"A decision has already been recorded for order '{order.Id}' revision {order.OrderRevision}.");
        }

        await transaction.CommitAsync(cancellationToken);

        return MapDetailDto(order, session, participant, approval, reviewerFullName);
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex)
    {
        var cur = ex.InnerException;
        while (cur is not null)
        {
            if (cur is SqlException sqlEx && sqlEx.Number is 2601 or 2627)
            {
                return true;
            }

            cur = cur.InnerException;
        }

        return false;
    }

    private OrderDetailDto MapDetailDto(
        Order order,
        DailySession session,
        DailyParticipant participant,
        OrderApproval newApproval,
        string reviewerFullName)
    {
        var orderedItems = order.Items
            .OrderBy(i => i.Id)
            .Select(i => new OrderItemDto(
                i.Id,
                i.FoodItemId,
                i.FoodItemNameSnapshot,
                i.UnitSnapshot,
                i.UnitPriceSnapshot,
                i.Quantity,
                checked(i.Quantity * i.UnitPriceSnapshot)))
            .ToArray();

        var orderedApprovals = order.Approvals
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
                a.Id == newApproval.Id
                    ? reviewerFullName
                    : (a.ReviewedByUser?.FullName ?? string.Empty),
                ContractValidationHelper.FromUtcDateTime(a.DecisionAtUtc)))
            .ToArray();

        var approvalIntegrityRows = order.Approvals
            .Select(a => new OrderApprovalIntegrityRow(
                a.Id,
                a.OrderRevision,
                a.Decision,
                a.OrderTotalSnapshot,
                a.ExcessAmountSnapshot))
            .ToArray();

        var paymentRows = order.Payments
            .Select(p => new OrderPaymentLedgerRow(
                p.Id,
                p.OrderId,
                p.OrderRevision,
                p.Amount,
                p.TransactionType,
                p.ReversedPaymentId,
                p.OccurredAtUtc))
            .ToArray();

        var companyNow = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);
        var orderingWindowEnded = companyNow.BusinessDate > session.BusinessDate
            || (companyNow.BusinessDate == session.BusinessDate && companyNow.LocalTime >= session.ClosingTime);

        var projected = OrderFinancialProjection.Build(
            order.Id,
            order.Status,
            order.OrderRevision,
            session.Status,
            session.BasicBudget,
            session.AllowedBudgetExcess,
            orderedItems.Select(i => new BudgetOrderLine(i.Quantity, i.UnitPriceSnapshot)).ToArray(),
            paymentRows,
            approvalIntegrityRows,
            orderingWindowEnded);

        return new OrderDetailDto(
            Id: order.Id,
            DailySessionId: session.Id,
            BusinessDate: session.BusinessDate,
            SessionStatus: session.Status,
            EmployeeUserId: participant.UserId,
            EmployeeFullNameSnapshot: participant.EmployeeFullNameSnapshot,
            Status: order.Status,
            OrderRevision: order.OrderRevision,
            FinancialSummary: projected.FinancialSummary,
            Items: orderedItems,
            ApprovalHistory: orderedApprovals,
            SubmittedAtUtc: ContractValidationHelper.FromNullableUtcDateTime(order.SubmittedAtUtc),
            CancelledAtUtc: ContractValidationHelper.FromNullableUtcDateTime(order.CancelledAtUtc),
            CreatedAtUtc: ContractValidationHelper.FromUtcDateTime(order.CreatedAtUtc),
            UpdatedAtUtc: ContractValidationHelper.FromUtcDateTime(order.UpdatedAtUtc),
            RowVersion: Convert.ToBase64String(order.RowVersion));
    }
}
