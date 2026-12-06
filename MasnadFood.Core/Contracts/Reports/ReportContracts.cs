using System.ComponentModel.DataAnnotations;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Contracts.Reports;

public enum FinancialCompletenessStatus
{
    Complete = 1,
    PendingApprovals = 2,
    AwaitingExcessCollection = 3,
    AwaitingDeliveryFee = 4,
    AwaitingCollectionAndDelivery = 5,
    SessionNotClosed = 6,
    ZeroOrderCompleted = 7,
    MissingSession = 8
}

public sealed record DailyFinancialOrderLineDto(
    int OrderId,
    Guid EmployeeUserId,
    string EmployeeFullNameSnapshot,
    int OrderRevision,
    bool IsSelfApproved,
    decimal OrderTotal,
    decimal CompanyShare,
    decimal EmployeeShare,
    ExcessPaymentStatus ExcessPaymentStatus,
    decimal CollectedExcessAmount,
    decimal OutstandingExcessAmount);

public sealed record DailyFinancialReportDto(
    DateOnly BusinessDate,
    bool SessionExists,
    int? DailySessionId,
    DailySessionStatus? SessionStatus,
    string? RestaurantName,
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
    int EmployeesWithOutstandingExcessCount,
    int SelfApprovedOrdersCount,
    decimal SelfApprovedExcessTotal,
    FinancialCompletenessStatus FinancialCompletenessStatus,
    decimal ProjectedPendingMealCost,
    decimal ProjectedPendingExcess,
    string CurrencyCode,
    IReadOnlyList<DailyFinancialOrderLineDto> Orders);

public sealed record PeriodFinancialReportQueryDto(
    [param: Required] DateOnly? FromDate,
    [param: Required] DateOnly? ToDate)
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

public sealed record PeriodDailyBreakdownDto(
    DateOnly BusinessDate,
    bool SessionExists,
    DailySessionStatus? SessionStatus,
    int ConfirmedOrdersCount,
    decimal TotalMealCost,
    decimal TotalCompanyFoodShare,
    decimal TotalEmployeeExcess,
    decimal TotalCollectedExcess,
    decimal TotalOutstandingExcess,
    decimal? DeliveryFee,
    decimal? CompanyTotalCost,
    decimal? GrandTotal,
    int EmployeesWithOutstandingExcessCount,
    FinancialCompletenessStatus FinancialCompletenessStatus);

public sealed record PeriodFinancialReportDto(
    DateOnly FromDate,
    DateOnly ToDate,
    int SessionsCount,
    int ZeroOrderCompletedSessionsCount,
    int MissingSessionsCount,
    int ConfirmedOrdersCount,
    decimal TotalMealCost,
    decimal TotalCompanyFoodShare,
    decimal TotalEmployeeExcess,
    decimal TotalCollectedExcess,
    decimal TotalOutstandingExcess,
    decimal KnownDeliveryFees,
    int SessionsWithUnknownDeliveryFeeCount,
    decimal? CompanyTotalCost,
    decimal? GrandTotal,
    int EmployeesWithOutstandingExcessCount,
    int SelfApprovedOrdersCount,
    decimal SelfApprovedExcessTotal,
    FinancialCompletenessStatus FinancialCompletenessStatus,
    string CurrencyCode,
    IReadOnlyList<PeriodDailyBreakdownDto> DailyBreakdown);

public sealed record EmployeeParticipationQueryDto(
    [param: Required] DateOnly? FromDate,
    [param: Required] DateOnly? ToDate,
    [param: NonEmptyGuid] Guid? UserId = null,
    bool? HasOutstandingExcessOnly = null,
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

public sealed record EmployeeParticipationReportItemDto(
    Guid UserId,
    string FullName,
    bool IsActive,
    int ParticipatedSessionsCount,
    int ConfirmedOrdersCount,
    int RejectedOrdersCount,
    int CancelledOrdersCount,
    int SelfApprovedOrdersCount,
    decimal TotalMealCost,
    decimal TotalCompanyFoodShare,
    decimal TotalEmployeeExcess,
    decimal TotalCollectedExcess,
    decimal TotalOutstandingExcess);
