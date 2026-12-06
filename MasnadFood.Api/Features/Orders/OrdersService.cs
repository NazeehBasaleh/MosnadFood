using System.Data;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Infrastructure.Auditing;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.Orders;

public sealed class OrdersService(
    ApplicationDbContext dbContext,
    IUserSecurityValidator userSecurityValidator,
    IAuditWriter auditWriter,
    TimeProvider timeProvider) : IOrdersService
{
    private sealed record ResolvedMenuLine(
        int FoodItemId,
        string Name,
        string Unit,
        decimal UnitPrice,
        int Quantity);

    private sealed record LockedOrderContext(
        DailySession Session,
        DailyParticipant Participant,
        DateTime UtcNow);

    public Task<OrderDetailDto> UpsertMyTodayDraftAsync(
        Guid userId,
        UpsertMyTodayOrderRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteInOrderTransactionAsync(
            userId,
            acquireMenuLock: true,
            async ctx =>
            {
                var order = await LoadTrackedOrderForParticipantAsync(ctx.Participant.Id, cancellationToken);

                if (order is null)
                {
                    if (!string.IsNullOrWhiteSpace(request.RowVersion))
                    {
                        throw new ConflictException(
                            ApiErrorCodes.ConcurrencyConflict,
                            "Order concurrency token was provided, but no draft order exists for today's session.");
                    }

                    var resolvedNew = await ValidateAndResolveLiveMenuAsync(
                        request.Items,
                        ctx.Session.BasicBudget,
                        ctx.Session.AllowedBudgetExcess,
                        allowEmpty: true,
                        cancellationToken);

                    order = new Order
                    {
                        DailyParticipantId = ctx.Participant.Id,
                        Status = OrderStatus.Draft,
                        OrderRevision = 1,
                        SubmittedAtUtc = null,
                        CancelledAtUtc = null,
                        CreatedAtUtc = ctx.UtcNow,
                        UpdatedAtUtc = ctx.UtcNow
                    };

                    foreach (var line in resolvedNew)
                    {
                        order.Items.Add(new OrderItem
                        {
                            FoodItemId = line.FoodItemId,
                            FoodItemNameSnapshot = line.Name,
                            UnitSnapshot = line.Unit,
                            UnitPriceSnapshot = line.UnitPrice,
                            Quantity = line.Quantity,
                            CreatedAtUtc = ctx.UtcNow,
                            UpdatedAtUtc = ctx.UtcNow
                        });
                    }

                    dbContext.Orders.Add(order);
                    await dbContext.SaveChangesAsync(cancellationToken);

                    var calc = BudgetCalculator.Calculate(
                        resolvedNew.Select(l => new BudgetOrderLine(l.Quantity, l.UnitPrice)).ToArray(),
                        ctx.Session.BasicBudget,
                        ctx.Session.AllowedBudgetExcess);

                    auditWriter.StageUserEvent(
                        userId,
                        "OrderDraftCreated",
                        nameof(Order),
                        order.Id.ToString(),
                        newValues: new
                        {
                            orderId = order.Id,
                            dailySessionId = ctx.Session.Id,
                            orderRevision = order.OrderRevision,
                            status = nameof(OrderStatus.Draft),
                            itemsCount = resolvedNew.Count,
                            orderTotal = calc.OrderTotal
                        });

                    await dbContext.SaveChangesAsync(cancellationToken);
                    return BuildDetailDto(order, ctx.Session, ctx.Participant);
                }

                if (order.Status != OrderStatus.Draft)
                {
                    throw new ConflictException(
                        ApiErrorCodes.InvalidOrderStateTransition,
                        $"Orders in status '{order.Status}' cannot be modified as a draft; use revise-and-submit.");
                }

                if (string.IsNullOrWhiteSpace(request.RowVersion))
                {
                    throw new AppValidationException(
                        "RowVersion is required when updating an existing draft order.",
                        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["rowVersion"] = ["RowVersion is required when updating an existing draft order."]
                        });
                }

                var rowVersionBytes = Convert.FromBase64String(request.RowVersion);
                EnsureRowVersionMatches(order, rowVersionBytes);

                var resolvedUpdate = await ValidateAndResolveLiveMenuAsync(
                    request.Items,
                    ctx.Session.BasicBudget,
                    ctx.Session.AllowedBudgetExcess,
                    allowEmpty: true,
                    cancellationToken);

                var oldItemsCount = order.Items.Count;
                var oldTotal = order.OrderTotal;

                SyncOrderItemsInPlace(order, resolvedUpdate, ctx.UtcNow);
                order.UpdatedAtUtc = ctx.UtcNow;
                dbContext.Entry(order).Property(o => o.UpdatedAtUtc).IsModified = true;

                var updatedCalc = BudgetCalculator.Calculate(
                    resolvedUpdate.Select(l => new BudgetOrderLine(l.Quantity, l.UnitPrice)).ToArray(),
                    ctx.Session.BasicBudget,
                    ctx.Session.AllowedBudgetExcess);

                auditWriter.StageUserEvent(
                    userId,
                    "OrderDraftUpdated",
                    nameof(Order),
                    order.Id.ToString(),
                    oldValues: new { itemsCount = oldItemsCount, orderTotal = oldTotal },
                    newValues: new
                    {
                        itemsCount = resolvedUpdate.Count,
                        orderTotal = updatedCalc.OrderTotal,
                        orderRevision = order.OrderRevision
                    });

                await SaveChangesWithConcurrencyHandlingAsync(cancellationToken);
                return BuildDetailDto(order, ctx.Session, ctx.Participant);
            },
            cancellationToken);
    }

    public Task<OrderDetailDto> SubmitMyTodayAsync(
        Guid userId,
        SubmitMyTodayOrderRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var rowVersionBytes = Convert.FromBase64String(request.RowVersion);

        return ExecuteInOrderTransactionAsync(
            userId,
            acquireMenuLock: true,
            async ctx =>
            {
                var order = await LoadTrackedOrderForParticipantAsync(ctx.Participant.Id, cancellationToken)
                    ?? throw new ResourceNotFoundException("No draft order exists for today's daily session.");

                if (order.Status != OrderStatus.Draft)
                {
                    throw new ConflictException(
                        ApiErrorCodes.InvalidOrderStateTransition,
                        $"Only Draft orders can be submitted directly (current status: '{order.Status}').");
                }

                EnsureRowVersionMatches(order, rowVersionBytes);

                if (order.Items.Count == 0)
                {
                    throw new BusinessRuleException(
                        ApiErrorCodes.OrderEmptyItems,
                        "Cannot submit an order with no food items.",
                        StatusCodes.Status422UnprocessableEntity);
                }

                var draftInputs = order.Items
                    .Select(i => new OrderLineInputDto(i.FoodItemId, i.Quantity, i.UnitPriceSnapshot))
                    .ToArray();

                _ = await ValidateAndResolveLiveMenuAsync(
                    draftInputs,
                    ctx.Session.BasicBudget,
                    ctx.Session.AllowedBudgetExcess,
                    allowEmpty: false,
                    cancellationToken);

                var calc = BudgetCalculator.Calculate(
                    order.Items.Select(i => new BudgetOrderLine(i.Quantity, i.UnitPriceSnapshot)).ToArray(),
                    ctx.Session.BasicBudget,
                    ctx.Session.AllowedBudgetExcess);

                BudgetCalculator.EnsureWithinMaxLimit(calc, SystemDefaults.CurrencyCode);

                var targetStatus = calc.RequiresApproval
                    ? OrderStatus.PendingApproval
                    : OrderStatus.Confirmed;

                order.Status = targetStatus;
                order.SubmittedAtUtc = ctx.UtcNow;
                order.CancelledAtUtc = null;
                order.UpdatedAtUtc = ctx.UtcNow;
                dbContext.Entry(order).Property(o => o.UpdatedAtUtc).IsModified = true;

                auditWriter.StageUserEvent(
                    userId,
                    "OrderSubmitted",
                    nameof(Order),
                    order.Id.ToString(),
                    oldValues: new { status = nameof(OrderStatus.Draft), orderRevision = order.OrderRevision },
                    newValues: new
                    {
                        status = targetStatus.ToString(),
                        orderRevision = order.OrderRevision,
                        orderTotal = calc.OrderTotal,
                        companyShare = calc.CompanyShare,
                        projectedEmployeeExcess = calc.ProjectedEmployeeExcess,
                        requiresApproval = calc.RequiresApproval,
                        submittedAtUtc = ctx.UtcNow
                    });

                await SaveChangesWithConcurrencyHandlingAsync(cancellationToken);
                return BuildDetailDto(order, ctx.Session, ctx.Participant);
            },
            cancellationToken);
    }

    public Task<OrderDetailDto> ReviseAndSubmitMyTodayAsync(
        Guid userId,
        ReviseAndSubmitMyOrderRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var rowVersionBytes = Convert.FromBase64String(request.RowVersion);

        return ExecuteInOrderTransactionAsync(
            userId,
            acquireMenuLock: true,
            async ctx =>
            {
                var order = await LoadTrackedOrderForParticipantAsync(ctx.Participant.Id, cancellationToken)
                    ?? throw new ResourceNotFoundException("No order exists for today's daily session.");

                if (order.Status == OrderStatus.Draft)
                {
                    throw new ConflictException(
                        ApiErrorCodes.InvalidOrderStateTransition,
                        "Draft orders must be updated via PUT /api/v1/orders/my-today and submitted via POST /api/v1/orders/my-today/submit.");
                }

                if (order.Status is not (OrderStatus.PendingApproval or OrderStatus.Confirmed or OrderStatus.Rejected or OrderStatus.Cancelled))
                {
                    throw new ConflictException(
                        ApiErrorCodes.InvalidOrderStateTransition,
                        $"Orders in status '{order.Status}' cannot be revised.");
                }

                EnsureRowVersionMatches(order, rowVersionBytes);

                if (order.Payments.Count > 0)
                {
                    throw new ConflictException(
                        ApiErrorCodes.InvalidOrderStateTransition,
                        "Orders with recorded payment transactions cannot be revised.");
                }

                var resolvedLines = await ValidateAndResolveLiveMenuAsync(
                    request.Items,
                    ctx.Session.BasicBudget,
                    ctx.Session.AllowedBudgetExcess,
                    allowEmpty: false,
                    cancellationToken);

                var calc = BudgetCalculator.Calculate(
                    resolvedLines.Select(l => new BudgetOrderLine(l.Quantity, l.UnitPrice)).ToArray(),
                    ctx.Session.BasicBudget,
                    ctx.Session.AllowedBudgetExcess);

                BudgetCalculator.EnsureWithinMaxLimit(calc, SystemDefaults.CurrencyCode);

                var isIdenticalPayload = AreOrderLinesIdentical(order.Items, resolvedLines);
                if (order.Status is OrderStatus.PendingApproval or OrderStatus.Confirmed && isIdenticalPayload)
                {
                    // Do not unnecessarily bump revision or invalidate existing approvals on an identical request.
                    return BuildDetailDto(order, ctx.Session, ctx.Participant);
                }

                var oldStatus = order.Status;
                var oldRevision = order.OrderRevision;
                var oldTotal = order.OrderTotal;
                var previousItems = order.Items
                    .OrderBy(i => i.Id)
                    .Select(i => new
                    {
                        foodItemId = i.FoodItemId,
                        foodItemNameSnapshot = i.FoodItemNameSnapshot,
                        unitSnapshot = i.UnitSnapshot,
                        unitPriceSnapshot = i.UnitPriceSnapshot,
                        quantity = i.Quantity,
                        lineTotal = checked(i.Quantity * i.UnitPriceSnapshot)
                    })
                    .ToArray();

                // Cancelled never-submitted drafts have SubmittedAtUtc == null -> keep revision 1 on first submission.
                var isCancelledNeverSubmittedDraft = order.Status == OrderStatus.Cancelled && order.SubmittedAtUtc is null;
                var nextRevision = isCancelledNeverSubmittedDraft
                    ? order.OrderRevision
                    : checked(order.OrderRevision + 1);

                var targetStatus = calc.RequiresApproval
                    ? OrderStatus.PendingApproval
                    : OrderStatus.Confirmed;

                SyncOrderItemsInPlace(order, resolvedLines, ctx.UtcNow);
                order.OrderRevision = nextRevision;
                order.Status = targetStatus;
                order.SubmittedAtUtc = ctx.UtcNow;
                order.CancelledAtUtc = null;
                order.UpdatedAtUtc = ctx.UtcNow;
                dbContext.Entry(order).Property(o => o.UpdatedAtUtc).IsModified = true;

                var newItems = resolvedLines
                    .Select(l => new
                    {
                        foodItemId = l.FoodItemId,
                        foodItemNameSnapshot = l.Name,
                        unitSnapshot = l.Unit,
                        unitPriceSnapshot = l.UnitPrice,
                        quantity = l.Quantity,
                        lineTotal = checked(l.Quantity * l.UnitPrice)
                    })
                    .ToArray();

                auditWriter.StageUserEvent(
                    userId,
                    "OrderRevisedAndSubmitted",
                    nameof(Order),
                    order.Id.ToString(),
                    oldValues: new
                    {
                        status = oldStatus.ToString(),
                        orderRevision = oldRevision,
                        orderTotal = oldTotal,
                        items = previousItems
                    },
                    newValues: new
                    {
                        status = targetStatus.ToString(),
                        orderRevision = nextRevision,
                        orderTotal = calc.OrderTotal,
                        companyShare = calc.CompanyShare,
                        projectedEmployeeExcess = calc.ProjectedEmployeeExcess,
                        requiresApproval = calc.RequiresApproval,
                        submittedAtUtc = ctx.UtcNow,
                        items = newItems
                    });

                await SaveChangesWithConcurrencyHandlingAsync(cancellationToken);
                return BuildDetailDto(order, ctx.Session, ctx.Participant);
            },
            cancellationToken);
    }

    public Task<OrderDetailDto> CancelMyTodayAsync(
        Guid userId,
        ConcurrencyCommandDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var rowVersionBytes = Convert.FromBase64String(request.RowVersion);

        return ExecuteInOrderTransactionAsync(
            userId,
            acquireMenuLock: false,
            async ctx =>
            {
                var order = await LoadTrackedOrderForParticipantAsync(ctx.Participant.Id, cancellationToken)
                    ?? throw new ResourceNotFoundException("No order exists for today's daily session.");

                if (order.Status is not (OrderStatus.Draft or OrderStatus.PendingApproval or OrderStatus.Confirmed))
                {
                    throw new ConflictException(
                        ApiErrorCodes.InvalidOrderStateTransition,
                        $"Orders in status '{order.Status}' cannot be cancelled; rejected orders must use revise-and-submit.");
                }

                if (order.Payments.Count > 0)
                {
                    throw new ConflictException(
                        ApiErrorCodes.InvalidOrderStateTransition,
                        "Orders with recorded payment transactions cannot be cancelled.");
                }

                EnsureRowVersionMatches(order, rowVersionBytes);

                var oldStatus = order.Status;
                var effectiveCancelledAtUtc = order.SubmittedAtUtc.HasValue && ctx.UtcNow < order.SubmittedAtUtc.Value
                    ? order.SubmittedAtUtc.Value
                    : ctx.UtcNow;

                order.Status = OrderStatus.Cancelled;
                order.CancelledAtUtc = effectiveCancelledAtUtc;
                order.UpdatedAtUtc = ctx.UtcNow;
                dbContext.Entry(order).Property(o => o.UpdatedAtUtc).IsModified = true;

                auditWriter.StageUserEvent(
                    userId,
                    "OrderCancelled",
                    nameof(Order),
                    order.Id.ToString(),
                    oldValues: new
                    {
                        status = oldStatus.ToString(),
                        orderRevision = order.OrderRevision
                    },
                    newValues: new
                    {
                        status = nameof(OrderStatus.Cancelled),
                        orderRevision = order.OrderRevision,
                        hadBeenSubmitted = order.SubmittedAtUtc.HasValue,
                        cancelledAtUtc = effectiveCancelledAtUtc
                    });

                await SaveChangesWithConcurrencyHandlingAsync(cancellationToken);
                return BuildDetailDto(order, ctx.Session, ctx.Participant);
            },
            cancellationToken);
    }

    private async Task<T> ExecuteInOrderTransactionAsync<T>(
        Guid userId,
        bool acquireMenuLock,
        Func<LockedOrderContext, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            // Enforce canonical lock hierarchy: UserSecurity (3) -> DailySession (4) -> MenuCatalog (5).
            await AppLockHelper.AcquireSharedTransactionLockAsync(
                dbContext,
                AppLockResources.UserSecurity(userId),
                cancellationToken);

            await userSecurityValidator.ValidateActiveUserInTransactionAsync(
                userId,
                requireAdminRole: false,
                requireEmployeeOrAdminRole: true,
                cancellationToken);

            var initialBusinessDate = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider).BusinessDate;

            await AppLockHelper.AcquireExclusiveTransactionLockAsync(
                dbContext,
                AppLockResources.DailySession(initialBusinessDate),
                cancellationToken);

            // Re-read authoritative Asia/Aden time AFTER acquiring locks to handle midnight rollover safely.
            var (businessDate, localTime, _, utcNow) = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);
            if (businessDate != initialBusinessDate && attempt == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                continue;
            }

            if (acquireMenuLock)
            {
                await AppLockHelper.AcquireSharedTransactionLockAsync(
                    dbContext,
                    AppLockResources.MenuCatalog,
                    cancellationToken);
            }

            var session = await dbContext.DailySessions
                .AsNoTracking()
                .SingleOrDefaultAsync(s => s.BusinessDate == businessDate, cancellationToken);

            if (session is null)
            {
                throw new ConflictException(
                    ApiErrorCodes.OrderingSessionClosed,
                    "Today's daily lunch session has not been opened.");
            }

            if (session.Status is DailySessionStatus.Closed or DailySessionStatus.Exported or DailySessionStatus.Completed
                || (session.Status == DailySessionStatus.Open && localTime >= session.ClosingTime))
            {
                throw new ConflictException(
                    ApiErrorCodes.OrderCutoffPassed,
                    "The ordering cutoff time for today's session has passed.");
            }

            if (session.Status != DailySessionStatus.Open || localTime < session.OpeningTime)
            {
                throw new ConflictException(
                    ApiErrorCodes.OrderingSessionClosed,
                    "Today's ordering window is not currently open.");
            }

            var participant = await dbContext.DailyParticipants
                .AsNoTracking()
                .SingleOrDefaultAsync(p => p.DailySessionId == session.Id && p.UserId == userId, cancellationToken);

            if (participant is null)
            {
                throw new ForbiddenOperationException(
                    ApiErrorCodes.EmployeeNotEligible,
                    "You are not an eligible participant in today's ordering session.");
            }

            var result = await operation(new LockedOrderContext(session, participant, utcNow));
            await transaction.CommitAsync(cancellationToken);
            return result;
        }

        throw new InvalidOperationException("Unable to stabilize business date across order transaction retry.");
    }

    private async Task<Order?> LoadTrackedOrderForParticipantAsync(
        int dailyParticipantId,
        CancellationToken cancellationToken) =>
        await dbContext.Orders
            .Include(o => o.Items.OrderBy(i => i.Id))
            .Include(o => o.Approvals.OrderBy(a => a.OrderRevision).ThenBy(a => a.Id))
                .ThenInclude(a => a.ReviewedByUser)
            .Include(o => o.Payments)
            .SingleOrDefaultAsync(o => o.DailyParticipantId == dailyParticipantId, cancellationToken);

    private async Task<List<ResolvedMenuLine>> ValidateAndResolveLiveMenuAsync(
        IReadOnlyList<OrderLineInputDto> inputs,
        decimal basicBudget,
        decimal allowedBudgetExcess,
        bool allowEmpty,
        CancellationToken cancellationToken)
    {
        if (inputs.Count == 0)
        {
            if (!allowEmpty)
            {
                throw new BusinessRuleException(
                    ApiErrorCodes.OrderEmptyItems,
                    "At least one food item is required.",
                    StatusCodes.Status422UnprocessableEntity);
            }

            return [];
        }

        var itemIds = inputs.Select(i => i.FoodItemId).Distinct().ToArray();
        var liveItems = await dbContext.FoodItems
            .AsNoTracking()
            .Where(f => itemIds.Contains(f.Id))
            .Select(f => new
            {
                f.Id,
                f.Name,
                f.Unit,
                f.Price,
                f.IsAvailable,
                f.IsArchived,
                CategoryIsActive = f.Category.IsActive
            })
            .ToDictionaryAsync(f => f.Id, cancellationToken);

        foreach (var line in inputs)
        {
            if (!liveItems.ContainsKey(line.FoodItemId))
            {
                throw new ResourceNotFoundException($"Food item '{line.FoodItemId}' was not found.");
            }
        }

        var unavailableIds = new List<int>();
        foreach (var line in inputs)
        {
            var item = liveItems[line.FoodItemId];
            if (item.IsArchived || !item.IsAvailable || !item.CategoryIsActive)
            {
                unavailableIds.Add(item.Id);
            }
        }

        if (unavailableIds.Count > 0)
        {
            throw new BusinessRuleException(
                ApiErrorCodes.FoodItemUnavailable,
                "One or more selected food items are currently unavailable or archived.",
                StatusCodes.Status422UnprocessableEntity,
                details: new UnavailableFoodItemsErrorDetailDto(unavailableIds));
        }

        var priceChanges = new List<MenuPriceChangeItemDto>();
        var resolved = new List<ResolvedMenuLine>(inputs.Count);

        foreach (var line in inputs)
        {
            var item = liveItems[line.FoodItemId];
            if (item.Price != line.ExpectedUnitPrice)
            {
                priceChanges.Add(new MenuPriceChangeItemDto(
                    item.Id,
                    item.Name,
                    line.ExpectedUnitPrice,
                    item.Price));
            }

            resolved.Add(new ResolvedMenuLine(
                item.Id,
                item.Name,
                item.Unit,
                item.Price,
                line.Quantity));
        }

        if (priceChanges.Count > 0)
        {
            throw new ConflictException(
                ApiErrorCodes.MenuPriceChanged,
                "Menu prices have changed since your request was prepared. Please review updated prices and retry.",
                details: new MenuPriceChangedErrorDetailDto(priceChanges));
        }

        var calc = BudgetCalculator.Calculate(
            resolved.Select(r => new BudgetOrderLine(r.Quantity, r.UnitPrice)).ToArray(),
            basicBudget,
            allowedBudgetExcess);

        BudgetCalculator.EnsureWithinMaxLimit(calc, SystemDefaults.CurrencyCode);

        return resolved;
    }

    private void SyncOrderItemsInPlace(
        Order order,
        IReadOnlyList<ResolvedMenuLine> targetLines,
        DateTime utcNow)
    {
        var targetByFoodId = targetLines.ToDictionary(t => t.FoodItemId);

        var existingByFoodId = order.Items.ToDictionary(i => i.FoodItemId);
        foreach (var existing in existingByFoodId.Values)
        {
            if (!targetByFoodId.ContainsKey(existing.FoodItemId))
            {
                order.Items.Remove(existing);
                dbContext.OrderItems.Remove(existing);
            }
        }

        foreach (var target in targetLines)
        {
            if (existingByFoodId.TryGetValue(target.FoodItemId, out var existing))
            {
                existing.FoodItemNameSnapshot = target.Name;
                existing.UnitSnapshot = target.Unit;
                existing.UnitPriceSnapshot = target.UnitPrice;
                existing.Quantity = target.Quantity;
                existing.UpdatedAtUtc = utcNow;
            }
            else
            {
                order.Items.Add(new OrderItem
                {
                    FoodItemId = target.FoodItemId,
                    FoodItemNameSnapshot = target.Name,
                    UnitSnapshot = target.Unit,
                    UnitPriceSnapshot = target.UnitPrice,
                    Quantity = target.Quantity,
                    CreatedAtUtc = utcNow,
                    UpdatedAtUtc = utcNow
                });
            }
        }
    }

    private static bool AreOrderLinesIdentical(
        ICollection<OrderItem> existingItems,
        IReadOnlyList<ResolvedMenuLine> targetLines)
    {
        if (existingItems.Count != targetLines.Count)
        {
            return false;
        }

        var existingByFoodId = existingItems.ToDictionary(i => i.FoodItemId);
        foreach (var target in targetLines)
        {
            if (!existingByFoodId.TryGetValue(target.FoodItemId, out var existing))
            {
                return false;
            }

            if (existing.Quantity != target.Quantity
                || existing.UnitPriceSnapshot != target.UnitPrice
                || !string.Equals(existing.FoodItemNameSnapshot, target.Name, StringComparison.Ordinal)
                || !string.Equals(existing.UnitSnapshot, target.Unit, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private void EnsureRowVersionMatches(Order order, byte[] expectedRowVersion)
    {
        if (!order.RowVersion.SequenceEqual(expectedRowVersion))
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                "The order was modified by another operation. Please reload and retry.");
        }

        dbContext.Entry(order).Property(o => o.RowVersion).OriginalValue = expectedRowVersion;
    }

    private async Task SaveChangesWithConcurrencyHandlingAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                "The order was modified by another operation. Please reload and retry.");
        }
    }

    private OrderDetailDto BuildDetailDto(
        Order order,
        DailySession session,
        DailyParticipant participant)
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
                a.ReviewedByUser?.FullName ?? string.Empty,
                ContractValidationHelper.FromUtcDateTime(a.DecisionAtUtc)))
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

        var approvalIntegrityRows = order.Approvals
            .Select(a => new OrderApprovalIntegrityRow(
                a.Id,
                a.OrderRevision,
                a.Decision,
                a.OrderTotalSnapshot,
                a.ExcessAmountSnapshot))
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
