using System.ComponentModel.DataAnnotations;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Payments;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

public sealed class CollectExcessFormModel : IValidatableObject
{
    public int OrderId { get; init; }
    public int ExpectedOrderRevision { get; init; }
    public string OrderRowVersion { get; init; } = string.Empty;
    public string EmployeeName { get; init; } = string.Empty;
    public decimal ServerAmountDue { get; init; }
    public string CurrencyCode { get; init; } = SystemDefaults.CurrencyCode;
    public string? Note { get; set; }

    public static CollectExcessFormModel FromItem(DailySessionCollectionItemDto item, string currencyCode)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new CollectExcessFormModel
        {
            OrderId = item.OrderId,
            ExpectedOrderRevision = item.OrderRevision,
            OrderRowVersion = item.OrderRowVersion,
            EmployeeName = item.EmployeeFullNameSnapshot,
            ServerAmountDue = item.OutstandingExcessAmount,
            CurrencyCode = currencyCode
        };
    }

    public CollectOrderExcessRequestDto BuildIdempotentRequest(IdempotentOperationTracker tracker)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        return tracker.BuildCollectRequest(OrderId, ExpectedOrderRevision, OrderRowVersion, Note);
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!string.IsNullOrEmpty(Note) && Note.Trim().Length > FieldLengths.PaymentNoteMaxLength)
        {
            yield return new ValidationResult(
                $"الملاحظة يجب أن لا تتجاوز {FieldLengths.PaymentNoteMaxLength} حرفاً.",
                [nameof(Note)]);
        }
    }
}

public sealed class ReversePaymentFormModel : IValidatableObject
{
    public int PaymentId { get; init; }
    public int OrderId { get; init; }
    public string EmployeeName { get; init; } = string.Empty;
    public decimal CollectedAmount { get; init; }
    public string CurrencyCode { get; init; } = SystemDefaults.CurrencyCode;
    public string Reason { get; set; } = string.Empty;

    public static ReversePaymentFormModel FromItem(DailySessionCollectionItemDto item, string currencyCode)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.ActiveCollectionPaymentId.HasValue)
        {
            throw new InvalidOperationException("Cannot reverse without an ActiveCollectionPaymentId.");
        }

        return new ReversePaymentFormModel
        {
            PaymentId = item.ActiveCollectionPaymentId.Value,
            OrderId = item.OrderId,
            EmployeeName = item.EmployeeFullNameSnapshot,
            CollectedAmount = item.CollectedExcessAmount,
            CurrencyCode = currencyCode
        };
    }

    public ReverseOrderPaymentRequestDto BuildIdempotentRequest(IdempotentOperationTracker tracker)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        return tracker.BuildReverseRequest(PaymentId, Reason);
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var trimmed = Reason?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            yield return new ValidationResult("سبب عكس العملية مطلوب.", [nameof(Reason)]);
        }
        else if (trimmed.Length > FieldLengths.PaymentNoteMaxLength)
        {
            yield return new ValidationResult(
                $"سبب العكس يجب أن لا يتجاوز {FieldLengths.PaymentNoteMaxLength} حرفاً.",
                [nameof(Reason)]);
        }
    }
}
