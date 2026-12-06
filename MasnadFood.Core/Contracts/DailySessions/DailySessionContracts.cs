using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Contracts.DailySessions;

/// <summary>
/// Contract-level operational availability status for <see cref="CurrentDailySessionDto"/>.
/// Distinct from the persisted <see cref="DailySessionStatus"/> entity enum.
/// </summary>
public enum SessionOperationalStatus
{
    SystemNotConfigured = 1,
    NotStarted = 2,
    Open = 3,
    Closed = 4,
    MissingSessionInsideWindow = 5,
    MissedSession = 6,
    Exported = 7,
    Completed = 8,
    EmployeeNotEligible = 9
}

public enum DailySessionCompletionMode
{
    Normal = 1,
    ZeroOrder = 2
}

public sealed record CurrentDailySessionDto(
    SessionOperationalStatus OperationalStatus,
    bool SessionExists,
    int? DailySessionId,
    DateOnly BusinessDate,
    DateTimeOffset ServerUtcNow,
    DailySessionStatus? Status,
    bool IsOrderingOpenNow,
    bool IsCurrentUserEligible,
    bool CanOrder,
    int RemainingSecondsToClose,
    bool IsSystemConfigured,
    string? RestaurantName,
    decimal? BasicBudget,
    decimal? AllowedBudgetExcess,
    TimeOnly? OpeningTime,
    TimeOnly? ClosingTime,
    string TimeZoneId,
    string CurrencyCode,
    OrderStatus? MyOrderStatus,
    int? MyOrderId);

public sealed record DailySessionsQueryDto(
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    [param: DefinedEnum] DailySessionStatus? Status = null,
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

public sealed record DailySessionSummaryDto(
    int Id,
    DateOnly BusinessDate,
    DailySessionStatus Status,
    string RestaurantName,
    decimal BasicBudget,
    decimal AllowedBudgetExcess,
    TimeOnly OpeningTime,
    TimeOnly ClosingTime,
    decimal? DeliveryFee,
    int ParticipantsCount,
    int ConfirmedOrdersCount,
    int PendingApprovalOrdersCount,
    decimal TotalMealCost,
    decimal TotalEmployeeExcess,
    decimal TotalCollectedExcess,
    decimal TotalOutstandingExcess,
    string RowVersion);

public sealed record DailySessionDetailDto(
    int Id,
    DateOnly BusinessDate,
    DailySessionStatus Status,
    string RestaurantName,
    decimal BasicBudget,
    decimal AllowedBudgetExcess,
    TimeOnly OpeningTime,
    TimeOnly ClosingTime,
    decimal? DeliveryFee,
    int ParticipantsCount,
    int ConfirmedOrdersCount,
    int PendingApprovalOrdersCount,
    int DraftOrdersCount,
    int RejectedOrdersCount,
    int CancelledOrdersCount,
    int UnpaidExcessOrdersCount,
    int PaidExcessOrdersCount,
    decimal TotalMealCost,
    decimal TotalCompanyFoodShare,
    decimal TotalEmployeeExcess,
    decimal TotalCollectedExcess,
    decimal TotalOutstandingExcess,
    decimal? CompanyTotalCost,
    decimal? GrandTotal,
    bool CanExport,
    bool CanCompleteNormal,
    bool CanCompleteZeroOrder,
    DateTimeOffset? OpenedAtUtc,
    DateTimeOffset? ClosedAtUtc,
    DateTimeOffset? ExportedAtUtc,
    Guid? ExportedByUserId,
    DateTimeOffset? CompletedAtUtc,
    Guid? CompletedByUserId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string RowVersion);

public sealed record ExportAggregatedItemDto(
    int FoodItemId,
    string FoodItemNameSnapshot,
    string UnitSnapshot,
    decimal UnitPriceSnapshot,
    long TotalQuantity,
    decimal LineTotal);

public sealed record DailySessionExportPreviewDto(
    int DailySessionId,
    DateOnly BusinessDate,
    DailySessionStatus Status,
    string RestaurantName,
    int ConfirmedOrdersCount,
    int PendingApprovalsCount,
    decimal TotalMealCost,
    bool CanExport,
    string? ExportBlockedReason,
    string CurrencyCode,
    IReadOnlyList<ExportAggregatedItemDto> AggregatedItems);

/// <summary>
/// Administrative completion command supporting both normal meal settlement (AD-10)
/// and zero-confirmed-order session completion (AD-07).
/// </summary>
public sealed record CompleteDailySessionRequestDto(
    [property: JsonRequired][param: DefinedEnum] DailySessionCompletionMode CompletionMode,
    bool? ReceiptConfirmed,
    bool? RestaurantSettlementConfirmed,
    [property: JsonRequired][param: MonetaryAmount(AllowZero = true)] decimal DeliveryFee,
    [param: Required(AllowEmptyStrings = false), Base64RowVersion] string RowVersion)
    : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (CompletionMode == DailySessionCompletionMode.Normal)
        {
            if (ReceiptConfirmed != true)
            {
                yield return new ValidationResult(
                    "ReceiptConfirmed must be true when completing a normal daily session.",
                    [nameof(ReceiptConfirmed)]);
            }

            if (RestaurantSettlementConfirmed != true)
            {
                yield return new ValidationResult(
                    "RestaurantSettlementConfirmed must be true when completing a normal daily session.",
                    [nameof(RestaurantSettlementConfirmed)]);
            }
        }
        else if (CompletionMode == DailySessionCompletionMode.ZeroOrder)
        {
            if (DeliveryFee != 0m)
            {
                yield return new ValidationResult(
                    "DeliveryFee must be 0 when completing a zero-order daily session.",
                    [nameof(DeliveryFee)]);
            }

            if (ReceiptConfirmed == true)
            {
                yield return new ValidationResult(
                    "ReceiptConfirmed is not applicable for zero-order sessions and must not be true.",
                    [nameof(ReceiptConfirmed)]);
            }

            if (RestaurantSettlementConfirmed == true)
            {
                yield return new ValidationResult(
                    "RestaurantSettlementConfirmed is not applicable for zero-order sessions and must not be true.",
                    [nameof(RestaurantSettlementConfirmed)]);
            }
        }
    }
}
