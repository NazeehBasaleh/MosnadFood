using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Contracts.Payments;

public sealed record OrderPaymentSummaryDto(
    int Id,
    Guid OperationId,
    int OrderRevision,
    decimal Amount,
    PaymentTransactionType TransactionType,
    int? ReversedPaymentId,
    Guid PerformedByUserId,
    string PerformedByFullName,
    DateTimeOffset OccurredAtUtc,
    string? Note,
    bool IsReversed,
    bool CanReverse);

/// <summary>
/// Records full cash collection for a confirmed order excess.
/// Amount, actor identity, timestamp, and transaction type are strictly server-determined.
/// </summary>
public sealed record CollectOrderExcessRequestDto(
    [property: JsonRequired][param: NonEmptyGuid] Guid OperationId,
    [property: JsonRequired][param: PositiveInt] int ExpectedOrderRevision,
    [param: Required(AllowEmptyStrings = false), Base64RowVersion] string OrderRowVersion,
    [param: StringLength(FieldLengths.PaymentNoteMaxLength)] string? Note);

/// <summary>
/// Reverses an erroneously recorded collection transaction with a mandatory audit reason (FIN-12..FIN-14).
/// </summary>
public sealed record ReverseOrderPaymentRequestDto(
    [property: JsonRequired][param: NonEmptyGuid] Guid OperationId,
    [param: RequiredNotBlank(MaxTrimmedLength = FieldLengths.PaymentNoteMaxLength)] string Reason);

/// <summary>
/// Separates the recorded (or idempotently replayed) transaction result from the live calculated
/// payment and eligibility state of the order.
/// </summary>
public sealed record OrderPaymentOperationResultDto(
    OrderPaymentSummaryDto Transaction,
    int OrderId,
    int CurrentOrderRevision,
    ExcessPaymentStatus? CurrentPaymentStatus,
    decimal CompanyShare,
    decimal EmployeeShare,
    decimal CollectedExcessAmount,
    decimal OutstandingExcessAmount,
    DateTimeOffset? CollectedAtUtc,
    bool CanCollect,
    bool CanReverse,
    bool IsIdempotentRetry);

public sealed record DailySessionCollectionsQueryDto(
    [param: DefinedEnum] ExcessPaymentStatus? PaymentStatus = null,
    [param: Range(1, int.MaxValue)] int Page = PaginationDefaults.DefaultPage,
    [param: Range(1, PaginationDefaults.MaxPageSize)] int PageSize = PaginationDefaults.DefaultPageSize);

public sealed record DailySessionCollectionItemDto(
    int OrderId,
    int OrderRevision,
    Guid EmployeeUserId,
    string EmployeeFullNameSnapshot,
    decimal OrderTotal,
    decimal CompanyShare,
    decimal EmployeeShare,
    ExcessPaymentStatus ExcessPaymentStatus,
    decimal CollectedExcessAmount,
    decimal OutstandingExcessAmount,
    DateTimeOffset? CollectedAtUtc,
    int? ActiveCollectionPaymentId,
    bool CanCollect,
    bool CanReverse,
    string OrderRowVersion);

public sealed record DailySessionCollectionsDto(
    int DailySessionId,
    DateOnly BusinessDate,
    DailySessionStatus SessionStatus,
    bool OrderingWindowEnded,
    decimal TotalMealCost,
    decimal TotalCompanyFoodShare,
    decimal TotalEmployeeExcess,
    decimal TotalCollectedExcess,
    decimal TotalOutstandingExcess,
    int EmployeesWithOutstandingExcessCount,
    string CurrencyCode,
    PagedResponseDto<DailySessionCollectionItemDto> Orders);

public sealed record OrderPaymentsQueryDto(
    [param: PositiveInt] int? DailySessionId = null,
    DateOnly? BusinessDate = null,
    [param: PositiveInt] int? OrderId = null,
    [param: NonEmptyGuid] Guid? PerformedByUserId = null,
    [param: DefinedEnum] PaymentTransactionType? TransactionType = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    [param: Range(1, int.MaxValue)] int Page = PaginationDefaults.DefaultPage,
    [param: Range(1, PaginationDefaults.MaxPageSize)] int PageSize = PaginationDefaults.DefaultPageSize)
    : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (FromUtc.HasValue && ToUtc.HasValue && FromUtc.Value > ToUtc.Value)
        {
            yield return new ValidationResult(
                "FromUtc must be less than or equal to ToUtc.",
                [nameof(FromUtc), nameof(ToUtc)]);
        }
    }
}

public sealed record OrderPaymentLedgerItemDto(
    int Id,
    Guid OperationId,
    int DailySessionId,
    DateOnly BusinessDate,
    int OrderId,
    int OrderRevision,
    Guid EmployeeUserId,
    string EmployeeFullNameSnapshot,
    decimal Amount,
    PaymentTransactionType TransactionType,
    int? ReversedPaymentId,
    bool IsReversed,
    Guid PerformedByUserId,
    string PerformedByFullName,
    DateTimeOffset OccurredAtUtc,
    string? Note);
