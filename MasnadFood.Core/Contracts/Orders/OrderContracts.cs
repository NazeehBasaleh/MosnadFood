using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Contracts.Orders;

/// <summary>
/// Server-authoritative financial breakdown attached to order responses.
/// Distinguishes projected excess before confirmation from confirmed collectible excess obligations,
/// and omits internal OperationId/payment-note details.
/// </summary>
public sealed record OrderFinancialSummaryDto(
    decimal OrderTotal,
    decimal BasicBudget,
    decimal AllowedBudgetExcess,
    decimal MaximumAllowedTotal,
    decimal CompanyShare,
    decimal ProjectedEmployeeExcess,
    decimal EmployeeShare,
    bool RequiresApproval,
    bool ExceedsMaxLimit,
    ExcessPaymentStatus? ExcessPaymentStatus,
    decimal CollectedExcessAmount,
    decimal OutstandingExcessAmount,
    DateTimeOffset? CollectedAtUtc,
    bool CanCollect,
    bool CanReverse,
    string CurrencyCode);

public sealed record OrderItemDto(
    int Id,
    int FoodItemId,
    string FoodItemNameSnapshot,
    string UnitSnapshot,
    decimal UnitPriceSnapshot,
    int Quantity,
    decimal LineTotal);

public sealed record OrderApprovalSummaryDto(
    int Id,
    int OrderRevision,
    ApprovalDecision Decision,
    string? DecisionNote,
    decimal OrderTotalSnapshot,
    decimal ExcessAmountSnapshot,
    Guid ReviewedByUserId,
    string ReviewedByFullName,
    DateTimeOffset DecisionAtUtc);

public sealed record OrderSummaryDto(
    int Id,
    int DailySessionId,
    DateOnly BusinessDate,
    Guid EmployeeUserId,
    string EmployeeFullNameSnapshot,
    OrderStatus Status,
    int OrderRevision,
    int ItemsCount,
    decimal OrderTotal,
    decimal CompanyShare,
    decimal EmployeeShare,
    ExcessPaymentStatus? ExcessPaymentStatus,
    decimal CollectedExcessAmount,
    decimal OutstandingExcessAmount,
    DateTimeOffset? SubmittedAtUtc,
    DateTimeOffset? CancelledAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string RowVersion);

public sealed record OrderDetailDto(
    int Id,
    int DailySessionId,
    DateOnly BusinessDate,
    DailySessionStatus SessionStatus,
    Guid EmployeeUserId,
    string EmployeeFullNameSnapshot,
    OrderStatus Status,
    int OrderRevision,
    OrderFinancialSummaryDto FinancialSummary,
    IReadOnlyList<OrderItemDto> Items,
    IReadOnlyList<OrderApprovalSummaryDto> ApprovalHistory,
    DateTimeOffset? SubmittedAtUtc,
    DateTimeOffset? CancelledAtUtc,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string RowVersion);

public sealed record MyTodayOrderDto(
    DailySessions.CurrentDailySessionDto Session,
    OrderDetailDto? Order,
    bool CanEditDraft,
    bool CanSubmit,
    bool CanReviseAndSubmit,
    bool CanCancel);

public sealed record OrderLineInputDto(
    [property: JsonRequired][param: PositiveInt] int FoodItemId,
    [property: JsonRequired][param: PositiveInt] int Quantity,
    [property: JsonRequired][param: MonetaryAmount(AllowZero = false)] decimal ExpectedUnitPrice);

internal static class OrderLineCollectionValidation
{
    public static IReadOnlyList<ValidationResult> ValidateLines(
        IReadOnlyList<OrderLineInputDto>? items,
        string memberName,
        bool allowEmpty)
    {
        var results = new List<ValidationResult>();
        if (items is null)
        {
            return results;
        }

        if (!allowEmpty && items.Count == 0)
        {
            results.Add(new ValidationResult(
                "At least one food item is required.",
                [memberName]));
            return results;
        }

        var seenIds = new HashSet<int>();
        decimal runningTotal = 0m;

        for (var i = 0; i < items.Count; i++)
        {
            var line = items[i];
            if (line is null)
            {
                results.Add(new ValidationResult(
                    "Order line item cannot be null.",
                    [$"{memberName}[{i}]"]));
                continue;
            }

            if (!seenIds.Add(line.FoodItemId))
            {
                results.Add(new ValidationResult(
                    $"Duplicate FoodItemId {line.FoodItemId} is not allowed within the same order.",
                    [$"{memberName}[{i}].{nameof(OrderLineInputDto.FoodItemId)}"]));
            }

            try
            {
                checked
                {
                    var lineTotal = line.ExpectedUnitPrice * line.Quantity;
                    runningTotal += lineTotal;
                    if (runningTotal > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2)
                    {
                        results.Add(new ValidationResult(
                            "Order total exceeds maximum supported monetary range.",
                            [memberName]));
                        break;
                    }
                }
            }
            catch (OverflowException)
            {
                results.Add(new ValidationResult(
                    "Order line total causes arithmetic overflow.",
                    [$"{memberName}[{i}]"]));
                break;
            }
        }

        return results;
    }
}

public sealed record UpsertMyTodayOrderRequestDto(
    [param: Required] IReadOnlyList<OrderLineInputDto> Items,
    [param: Base64RowVersion] string? RowVersion)
    : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        OrderLineCollectionValidation.ValidateLines(Items, nameof(Items), allowEmpty: true);
}

public sealed record SubmitMyTodayOrderRequestDto(
    [param: Required(AllowEmptyStrings = false), Base64RowVersion] string RowVersion);

public sealed record ReviseAndSubmitMyOrderRequestDto(
    [param: Required] IReadOnlyList<OrderLineInputDto> Items,
    [param: Required(AllowEmptyStrings = false), Base64RowVersion] string RowVersion)
    : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        OrderLineCollectionValidation.ValidateLines(Items, nameof(Items), allowEmpty: false);
}

public sealed record MyOrdersQueryDto(
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    [param: DefinedEnum] OrderStatus? Status = null,
    [param: Range(1, int.MaxValue)] int Page = PaginationDefaults.DefaultPage,
    [param: Range(1, PaginationDefaults.MaxPageSize)] int PageSize = PaginationDefaults.DefaultPageSize)
    : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (FromDate.HasValue && ToDate.HasValue && FromDate.Value > ToDate.Value)
        {
            yield return new ValidationResult(
                "FromDate must be less than or equal to ToDate.",
                [nameof(FromDate), nameof(ToDate)]);
        }
    }
}

public sealed record AdminOrdersQueryDto(
    [param: PositiveInt] int? DailySessionId = null,
    DateOnly? BusinessDate = null,
    [param: DefinedEnum] OrderStatus? Status = null,
    [param: NonEmptyGuid] Guid? UserId = null,
    bool? RequiresApprovalOnly = null,
    [param: DefinedEnum] ExcessPaymentStatus? ExcessPaymentStatus = null,
    [param: Range(1, int.MaxValue)] int Page = PaginationDefaults.DefaultPage,
    [param: Range(1, PaginationDefaults.MaxPageSize)] int PageSize = PaginationDefaults.DefaultPageSize);
