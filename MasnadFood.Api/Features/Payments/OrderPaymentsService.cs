using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Infrastructure.Auditing;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Payments;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.Payments;

public sealed class OrderPaymentsService(
    ApplicationDbContext dbContext,
    IAdminActorValidator adminActorValidator,
    IAuditWriter auditWriter,
    TimeProvider timeProvider) : IOrderPaymentsService
{
    public async Task<OrderPaymentOperationResultDto> CollectOrderExcessAsync(
        Guid actorAdminId,
        int orderId,
        CollectOrderExcessRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var rowVersionBytes = Convert.FromBase64String(request.OrderRowVersion);
        var normalizedNote = OrderPaymentCommandMatcher.NormalizeOptionalNote(request.Note);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        // Lock hierarchy: UserSecurity (3, Shared) -> OperationId (3.5, Exclusive) -> DailySession (4, Exclusive).
        await AppLockHelper.AcquireSharedTransactionLockAsync(
            dbContext,
            AppLockResources.UserSecurity(actorAdminId),
            cancellationToken);

        await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.OperationId(request.OperationId),
            cancellationToken);

        var existingByOp = await FindByOperationIdNoTrackingAsync(request.OperationId, cancellationToken);
        if (existingByOp is not null)
        {
            return await HandleExistingCollectionOperationAsync(
                existingByOp,
                actorAdminId,
                orderId,
                request.ExpectedOrderRevision,
                normalizedNote,
                cancellationToken);
        }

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

        var companyNow = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);

        var order = await LoadTrackedOrderForPaymentAsync(orderId, cancellationToken)
            ?? throw new ResourceNotFoundException($"Order '{orderId}' was not found.");

        var participant = order.DailyParticipant;
        var session = participant.DailySession;

        if (session.Status is DailySessionStatus.Scheduled or DailySessionStatus.Completed)
        {
            throw new ConflictException(
                ApiErrorCodes.InvalidSessionStateTransition,
                $"Cash collection is not permitted when daily session '{session.Id}' is '{session.Status}'.");
        }

        var orderingWindowEnded = companyNow.BusinessDate > session.BusinessDate
            || (companyNow.BusinessDate == session.BusinessDate && companyNow.LocalTime >= session.ClosingTime);

        if (session.Status == DailySessionStatus.Open || !orderingWindowEnded)
        {
            throw new ConflictException(
                ApiErrorCodes.CollectionWindowNotEnded,
                "Cash collection can only be recorded after the ordering window closes and the daily session is Closed or Exported.");
        }

        if (order.OrderRevision != request.ExpectedOrderRevision)
        {
            throw new ConflictException(
                ApiErrorCodes.OrderRevisionConflict,
                $"Order revision conflict: expected revision {request.ExpectedOrderRevision}, current revision is {order.OrderRevision}.",
                details: new OrderRevisionConflictErrorDetailDto(request.ExpectedOrderRevision, order.OrderRevision));
        }

        if (!order.RowVersion.SequenceEqual(rowVersionBytes))
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                "The order was modified by another operation. Please reload and retry.");
        }

        if (order.Status != OrderStatus.Confirmed)
        {
            throw new ConflictException(
                ApiErrorCodes.OrderNotConfirmedForCollection,
                $"Only Confirmed orders are eligible for cash collection (current status: '{order.Status}').");
        }

        if (order.Items.Count == 0)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Confirmed order '{order.Id}' contains no order items.");
        }

        var lines = order.Items.Select(i => new BudgetOrderLine(i.Quantity, i.UnitPriceSnapshot)).ToArray();
        var calc = BudgetCalculator.Calculate(lines, session.BasicBudget, session.AllowedBudgetExcess);

        if (!calc.RequiresApproval)
        {
            throw new ConflictException(
                ApiErrorCodes.OrderHasNoExcess,
                "This order does not exceed the daily basic budget and has no collectible employee excess.");
        }

        if (calc.ExceedsMaxLimit)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Order '{order.Id}' total exceeds the session's historical maximum allowed limit.");
        }

        var approvalRows = order.Approvals
            .Select(a => new OrderApprovalIntegrityRow(a.Id, a.OrderRevision, a.Decision, a.OrderTotalSnapshot, a.ExcessAmountSnapshot))
            .ToArray();
        var paymentRows = MapLedgerRows(order.Payments);

        var approvalCheck = ApprovalIntegrityEvaluator.Evaluate(
            order.Status,
            order.OrderRevision,
            order.Items.Count,
            calc.OrderTotal,
            session.BasicBudget,
            session.AllowedBudgetExcess,
            approvalRows,
            hasPayments: order.Payments.Count > 0);

        if (!approvalCheck.IsConsistent || !approvalCheck.HasValidApprovedExcess)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Order '{order.Id}' lacks a valid matching Approved decision for revision {order.OrderRevision}.");
        }

        var ledgerCheck = OrderPaymentLedgerEvaluator.Evaluate(
            order.OrderRevision,
            approvalCheck.AuthoritativeEmployeeShare,
            paymentRows,
            expectedOrderId: order.Id);

        if (!ledgerCheck.IsConsistent)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Payment ledger inconsistency detected on order '{order.Id}'.");
        }

        if (ledgerCheck.HasValidActiveCollection)
        {
            throw new ConflictException(
                ApiErrorCodes.ExcessAlreadyCollected,
                $"Employee excess for order '{order.Id}' revision {order.OrderRevision} has already been collected.");
        }

        var collectionAmount = approvalCheck.AuthoritativeEmployeeShare;
        var payment = OrderPayment.CreateCollection(
            operationId: request.OperationId,
            orderId: order.Id,
            orderRevision: order.OrderRevision,
            amount: collectionAmount,
            performedByUserId: actorAdminId,
            occurredAtUtc: companyNow.UtcNow,
            note: normalizedNote);

        dbContext.OrderPayments.Add(payment);

        // Advance parent Order.RowVersion via genuine SQL update on Orders in the same transaction.
        dbContext.Entry(order).Property(o => o.RowVersion).OriginalValue = rowVersionBytes;
        order.UpdatedAtUtc = companyNow.UtcNow;
        dbContext.Entry(order).Property(o => o.UpdatedAtUtc).IsModified = true;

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
        catch (DbUpdateException ex) when (IsOperationIdUniqueViolation(ex))
        {
            await transaction.RollbackAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();

            var collided = await FindByOperationIdNoTrackingAsync(request.OperationId, cancellationToken);
            if (collided is null)
            {
                throw;
            }

            return await HandleExistingCollectionOperationAsync(
                collided,
                actorAdminId,
                orderId,
                request.ExpectedOrderRevision,
                normalizedNote,
                cancellationToken);
        }

        auditWriter.StageUserEvent(
            actorAdminId,
            "OrderExcessCollected",
            nameof(OrderPayment),
            payment.Id.ToString(),
            newValues: new
            {
                orderPaymentId = payment.Id,
                operationId = payment.OperationId,
                orderId = order.Id,
                orderRevision = order.OrderRevision,
                dailySessionId = session.Id,
                employeeUserId = participant.UserId,
                performedByUserId = actorAdminId,
                amount = payment.Amount,
                transactionType = nameof(PaymentTransactionType.Collection),
                reversedPaymentId = (int?)null,
                previousPaymentStatus = nameof(ExcessPaymentStatus.Unpaid),
                newPaymentStatus = nameof(ExcessPaymentStatus.Paid),
                occurredAtUtc = payment.OccurredAtUtc,
                note = payment.Note
            });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await BuildOperationResultAsync(payment, isIdempotentRetry: false, cancellationToken);
    }

    public async Task<OrderPaymentOperationResultDto> ReverseOrderPaymentAsync(
        Guid actorAdminId,
        int paymentId,
        ReverseOrderPaymentRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var normalizedReason = OrderPaymentCommandMatcher.NormalizeRequiredReason(request.Reason);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        // Lock hierarchy: UserSecurity (3, Shared) -> OperationId (3.5, Exclusive) -> DailySession (4, Exclusive).
        await AppLockHelper.AcquireSharedTransactionLockAsync(
            dbContext,
            AppLockResources.UserSecurity(actorAdminId),
            cancellationToken);

        await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.OperationId(request.OperationId),
            cancellationToken);

        var existingByOp = await FindByOperationIdNoTrackingAsync(request.OperationId, cancellationToken);
        if (existingByOp is not null)
        {
            return await HandleExistingReversalOperationAsync(
                existingByOp,
                actorAdminId,
                paymentId,
                normalizedReason,
                cancellationToken);
        }

        var targetInfo = await dbContext.OrderPayments
            .AsNoTracking()
            .Where(p => p.Id == paymentId)
            .Select(p => new
            {
                p.Id,
                p.OrderId,
                BusinessDate = p.Order.DailyParticipant.DailySession.BusinessDate
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (targetInfo is null)
        {
            throw new ResourceNotFoundException(
                $"Payment transaction '{paymentId}' was not found.",
                ApiErrorCodes.PaymentNotFound);
        }

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.DailySession(targetInfo.BusinessDate),
            cancellationToken);

        var companyNow = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);

        var targetPayment = await dbContext.OrderPayments
            .AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == paymentId, cancellationToken)
            ?? throw new ResourceNotFoundException(
                $"Payment transaction '{paymentId}' was not found.",
                ApiErrorCodes.PaymentNotFound);

        var order = await LoadTrackedOrderForPaymentAsync(targetPayment.OrderId, cancellationToken)
            ?? throw new ResourceNotFoundException($"Order '{targetPayment.OrderId}' was not found.");

        var participant = order.DailyParticipant;
        var session = participant.DailySession;

        if (targetPayment.TransactionType != PaymentTransactionType.Collection)
        {
            throw new ConflictException(
                ApiErrorCodes.PaymentNotCollectionTransaction,
                $"Payment transaction '{targetPayment.Id}' is not a collection transaction and cannot be reversed.");
        }

        if (session.Status == DailySessionStatus.Completed)
        {
            throw new ConflictException(
                ApiErrorCodes.ReversalBlockedAfterCompletion,
                "Payment reversals are prohibited after the daily session has been marked Completed.");
        }

        if (session.Status is not (DailySessionStatus.Closed or DailySessionStatus.Exported))
        {
            throw new ConflictException(
                ApiErrorCodes.InvalidSessionStateTransition,
                $"Payment reversal is not permitted when the daily session is '{session.Status}'.");
        }

        if (order.Status != OrderStatus.Confirmed)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Cannot reverse payment on non-confirmed order '{order.Id}'.");
        }

        var alreadyReversed = order.Payments.Any(p =>
            p.TransactionType == PaymentTransactionType.Reversal
            && p.ReversedPaymentId == targetPayment.Id);

        if (alreadyReversed)
        {
            throw new ConflictException(
                ApiErrorCodes.PaymentAlreadyReversed,
                $"Collection transaction '{targetPayment.Id}' has already been reversed.");
        }

        var lines = order.Items.Select(i => new BudgetOrderLine(i.Quantity, i.UnitPriceSnapshot)).ToArray();
        var calc = BudgetCalculator.Calculate(lines, session.BasicBudget, session.AllowedBudgetExcess);
        var approvalRows = order.Approvals
            .Select(a => new OrderApprovalIntegrityRow(a.Id, a.OrderRevision, a.Decision, a.OrderTotalSnapshot, a.ExcessAmountSnapshot))
            .ToArray();
        var paymentRows = MapLedgerRows(order.Payments);

        var approvalCheck = ApprovalIntegrityEvaluator.Evaluate(
            order.Status,
            order.OrderRevision,
            order.Items.Count,
            calc.OrderTotal,
            session.BasicBudget,
            session.AllowedBudgetExcess,
            approvalRows,
            hasPayments: order.Payments.Count > 0);

        if (!approvalCheck.IsConsistent || !approvalCheck.HasValidApprovedExcess)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Order '{order.Id}' approval integrity is inconsistent.");
        }

        var ledgerCheck = OrderPaymentLedgerEvaluator.Evaluate(
            order.OrderRevision,
            approvalCheck.AuthoritativeEmployeeShare,
            paymentRows,
            expectedOrderId: order.Id);

        if (!ledgerCheck.IsConsistent
            || !ledgerCheck.HasValidActiveCollection
            || ledgerCheck.ActiveCollectionPaymentId != targetPayment.Id
            || targetPayment.OrderRevision != order.OrderRevision)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                $"Payment ledger inconsistency prevents reversing transaction '{targetPayment.Id}'.");
        }

        if (companyNow.UtcNow < targetPayment.OccurredAtUtc)
        {
            throw new ConflictException(
                ApiErrorCodes.FinancialLedgerInconsistent,
                "Reversal timestamp cannot precede the original collection timestamp.");
        }

        var reversal = OrderPayment.CreateReversal(
            operationId: request.OperationId,
            orderId: order.Id,
            orderRevision: targetPayment.OrderRevision,
            amount: targetPayment.Amount,
            reversedPaymentId: targetPayment.Id,
            performedByUserId: actorAdminId,
            occurredAtUtc: companyNow.UtcNow,
            reason: normalizedReason);

        dbContext.OrderPayments.Add(reversal);

        // Advance parent Order.RowVersion via genuine SQL update on Orders in the same transaction.
        order.UpdatedAtUtc = companyNow.UtcNow;
        dbContext.Entry(order).Property(o => o.UpdatedAtUtc).IsModified = true;

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsOperationIdUniqueViolation(ex))
        {
            await transaction.RollbackAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();

            var collided = await FindByOperationIdNoTrackingAsync(request.OperationId, cancellationToken);
            if (collided is null)
            {
                throw;
            }

            return await HandleExistingReversalOperationAsync(
                collided,
                actorAdminId,
                paymentId,
                normalizedReason,
                cancellationToken);
        }

        auditWriter.StageUserEvent(
            actorAdminId,
            "OrderExcessCollectionReversed",
            nameof(OrderPayment),
            reversal.Id.ToString(),
            newValues: new
            {
                orderPaymentId = reversal.Id,
                operationId = reversal.OperationId,
                orderId = order.Id,
                orderRevision = reversal.OrderRevision,
                dailySessionId = session.Id,
                employeeUserId = participant.UserId,
                performedByUserId = actorAdminId,
                amount = reversal.Amount,
                transactionType = nameof(PaymentTransactionType.Reversal),
                reversedPaymentId = reversal.ReversedPaymentId,
                previousPaymentStatus = nameof(ExcessPaymentStatus.Paid),
                newPaymentStatus = nameof(ExcessPaymentStatus.Unpaid),
                occurredAtUtc = reversal.OccurredAtUtc,
                reason = reversal.Note
            });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await BuildOperationResultAsync(reversal, isIdempotentRetry: false, cancellationToken);
    }

    private async Task<OrderPayment?> FindByOperationIdNoTrackingAsync(
        Guid operationId,
        CancellationToken cancellationToken) =>
        await dbContext.OrderPayments
            .AsNoTracking()
            .Include(p => p.PerformedByUser)
            .SingleOrDefaultAsync(p => p.OperationId == operationId, cancellationToken);

    private async Task<Order?> LoadTrackedOrderForPaymentAsync(int orderId, CancellationToken cancellationToken) =>
        await dbContext.Orders
            .Include(o => o.DailyParticipant)
                .ThenInclude(p => p.DailySession)
            .Include(o => o.Items.OrderBy(i => i.Id))
            .Include(o => o.Approvals)
            .Include(o => o.Payments)
            .SingleOrDefaultAsync(o => o.Id == orderId, cancellationToken);

    private async Task<OrderPaymentOperationResultDto> HandleExistingCollectionOperationAsync(
        OrderPayment existing,
        Guid actorAdminId,
        int requestedOrderId,
        int expectedOrderRevision,
        string? normalizedNote,
        CancellationToken cancellationToken)
    {
        if (!OrderPaymentCommandMatcher.MatchesCollection(
                existing,
                actorAdminId,
                requestedOrderId,
                expectedOrderRevision,
                normalizedNote))
        {
            throw new ConflictException(
                ApiErrorCodes.OperationIdConflict,
                "The provided OperationId has already been used for a different payment operation.");
        }

        return await BuildOperationResultAsync(existing, isIdempotentRetry: true, cancellationToken);
    }

    private async Task<OrderPaymentOperationResultDto> HandleExistingReversalOperationAsync(
        OrderPayment existing,
        Guid actorAdminId,
        int requestedTargetPaymentId,
        string normalizedReason,
        CancellationToken cancellationToken)
    {
        if (!OrderPaymentCommandMatcher.MatchesReversal(
                existing,
                actorAdminId,
                requestedTargetPaymentId,
                normalizedReason))
        {
            throw new ConflictException(
                ApiErrorCodes.OperationIdConflict,
                "The provided OperationId has already been used for a different payment operation.");
        }

        return await BuildOperationResultAsync(existing, isIdempotentRetry: true, cancellationToken);
    }

    private async Task<OrderPaymentOperationResultDto> BuildOperationResultAsync(
        OrderPayment recordedTransaction,
        bool isIdempotentRetry,
        CancellationToken cancellationToken)
    {
        var orderSnapshot = await dbContext.Orders
            .AsNoTracking()
            .Where(o => o.Id == recordedTransaction.OrderId)
            .Select(o => new
            {
                o.Id,
                o.Status,
                o.OrderRevision,
                SessionStatus = o.DailyParticipant.DailySession.Status,
                o.DailyParticipant.DailySession.BusinessDate,
                o.DailyParticipant.DailySession.ClosingTime,
                o.DailyParticipant.DailySession.BasicBudget,
                o.DailyParticipant.DailySession.AllowedBudgetExcess
            })
            .SingleAsync(cancellationToken);

        var items = await dbContext.OrderItems
            .AsNoTracking()
            .Where(i => i.OrderId == recordedTransaction.OrderId)
            .Select(i => new BudgetOrderLine(i.Quantity, i.UnitPriceSnapshot))
            .ToListAsync(cancellationToken);

        var approvals = await dbContext.OrderApprovals
            .AsNoTracking()
            .Where(a => a.OrderId == recordedTransaction.OrderId)
            .Select(a => new OrderApprovalIntegrityRow(a.Id, a.OrderRevision, a.Decision, a.OrderTotalSnapshot, a.ExcessAmountSnapshot))
            .ToListAsync(cancellationToken);

        var allPayments = await dbContext.OrderPayments
            .AsNoTracking()
            .Where(p => p.OrderId == recordedTransaction.OrderId)
            .Select(p => new OrderPaymentLedgerRow(p.Id, p.OrderId, p.OrderRevision, p.Amount, p.TransactionType, p.ReversedPaymentId, p.OccurredAtUtc))
            .ToListAsync(cancellationToken);

        var companyNow = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);
        var orderingWindowEnded = companyNow.BusinessDate > orderSnapshot.BusinessDate
            || (companyNow.BusinessDate == orderSnapshot.BusinessDate && companyNow.LocalTime >= orderSnapshot.ClosingTime);

        var projected = OrderFinancialProjection.Build(
            orderSnapshot.Id,
            orderSnapshot.Status,
            orderSnapshot.OrderRevision,
            orderSnapshot.SessionStatus,
            orderSnapshot.BasicBudget,
            orderSnapshot.AllowedBudgetExcess,
            items,
            allPayments,
            approvals,
            orderingWindowEnded);

        var performerName = recordedTransaction.PerformedByUser?.FullName
            ?? await dbContext.Users
                .AsNoTracking()
                .Where(u => u.Id == recordedTransaction.PerformedByUserId)
                .Select(u => u.FullName)
                .SingleAsync(cancellationToken);

        var isTxReversed = recordedTransaction.TransactionType == PaymentTransactionType.Collection
            && allPayments.Any(p => p.TransactionType == PaymentTransactionType.Reversal && p.ReversedPaymentId == recordedTransaction.Id);

        var txCanReverse = recordedTransaction.TransactionType == PaymentTransactionType.Collection
            && !isTxReversed
            && orderSnapshot.Status == OrderStatus.Confirmed
            && orderSnapshot.SessionStatus is DailySessionStatus.Closed or DailySessionStatus.Exported
            && projected.ActiveCollectionPaymentId == recordedTransaction.Id;

        var txSummary = new OrderPaymentSummaryDto(
            Id: recordedTransaction.Id,
            OperationId: recordedTransaction.OperationId,
            OrderRevision: recordedTransaction.OrderRevision,
            Amount: recordedTransaction.Amount,
            TransactionType: recordedTransaction.TransactionType,
            ReversedPaymentId: recordedTransaction.ReversedPaymentId,
            PerformedByUserId: recordedTransaction.PerformedByUserId,
            PerformedByFullName: performerName,
            OccurredAtUtc: ContractValidationHelper.FromUtcDateTime(recordedTransaction.OccurredAtUtc),
            Note: recordedTransaction.Note,
            IsReversed: isTxReversed,
            CanReverse: txCanReverse);

        return new OrderPaymentOperationResultDto(
            Transaction: txSummary,
            OrderId: orderSnapshot.Id,
            CurrentOrderRevision: orderSnapshot.OrderRevision,
            CurrentPaymentStatus: projected.SummaryExcessPaymentStatus,
            CompanyShare: projected.FinancialSummary.CompanyShare,
            EmployeeShare: projected.SummaryEmployeeShare,
            CollectedExcessAmount: projected.SummaryCollectedExcessAmount,
            OutstandingExcessAmount: projected.SummaryOutstandingExcessAmount,
            CollectedAtUtc: projected.FinancialSummary.CollectedAtUtc,
            CanCollect: projected.FinancialSummary.CanCollect,
            CanReverse: projected.FinancialSummary.CanReverse,
            IsIdempotentRetry: isIdempotentRetry);
    }

    private static List<OrderPaymentLedgerRow> MapLedgerRows(ICollection<OrderPayment> payments) =>
        payments.Select(p => new OrderPaymentLedgerRow(
            p.Id,
            p.OrderId,
            p.OrderRevision,
            p.Amount,
            p.TransactionType,
            p.ReversedPaymentId,
            p.OccurredAtUtc)).ToList();

    private static bool IsOperationIdUniqueViolation(DbUpdateException ex)
    {
        var cur = ex.InnerException;
        while (cur is not null)
        {
            if (cur is SqlException sqlEx
                && sqlEx.Number is 2601 or 2627
                && sqlEx.Message.Contains("UX_OrderPayments_OperationId", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            cur = cur.InnerException;
        }

        return false;
    }
}

/// <summary>
/// Shared normalization and command-identity matching for idempotent excess payment operations.
/// </summary>
public static class OrderPaymentCommandMatcher
{
    public static string? NormalizeOptionalNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return null;
        }

        var trimmed = note.Trim();
        if (trimmed.Length > Core.Constants.FieldLengths.PaymentNoteMaxLength)
        {
            throw new AppValidationException(
                $"Payment note cannot exceed {Core.Constants.FieldLengths.PaymentNoteMaxLength} characters.");
        }

        return trimmed;
    }

    public static string NormalizeRequiredReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new AppValidationException(
                "A non-empty reversal reason is required.",
                errorCode: ApiErrorCodes.ReversalReasonRequired);
        }

        var trimmed = reason.Trim();
        if (trimmed.Length > Core.Constants.FieldLengths.PaymentNoteMaxLength)
        {
            throw new AppValidationException(
                $"Reversal reason cannot exceed {Core.Constants.FieldLengths.PaymentNoteMaxLength} characters.");
        }

        return trimmed;
    }

    public static bool MatchesCollection(
        OrderPayment existing,
        Guid actorAdminId,
        int requestedOrderId,
        int expectedOrderRevision,
        string? normalizedNote)
    {
        ArgumentNullException.ThrowIfNull(existing);
        return existing.TransactionType == PaymentTransactionType.Collection
            && existing.PerformedByUserId == actorAdminId
            && existing.OrderId == requestedOrderId
            && !existing.ReversedPaymentId.HasValue
            && existing.OrderRevision == expectedOrderRevision
            && string.Equals(existing.Note, normalizedNote, StringComparison.Ordinal);
    }

    public static bool MatchesReversal(
        OrderPayment existing,
        Guid actorAdminId,
        int requestedTargetPaymentId,
        string normalizedReason)
    {
        ArgumentNullException.ThrowIfNull(existing);
        return existing.TransactionType == PaymentTransactionType.Reversal
            && existing.PerformedByUserId == actorAdminId
            && existing.ReversedPaymentId == requestedTargetPaymentId
            && string.Equals(existing.Note, normalizedReason, StringComparison.Ordinal);
    }
}
