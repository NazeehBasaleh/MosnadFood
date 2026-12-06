using MasnadFood.Core.Constants;
using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Entities;

/// <summary>
/// Append-only financial ledger transaction recording cash collection or full reversal
/// of an employee's approved meal excess for a specific order revision.
/// Historical records must never be updated or physically deleted.
/// </summary>
public class OrderPayment
{
    private OrderPayment()
    {
    }

    private OrderPayment(
        Guid operationId,
        int orderId,
        int orderRevision,
        decimal amount,
        PaymentTransactionType transactionType,
        int? reversedPaymentId,
        Guid performedByUserId,
        DateTime occurredAtUtc,
        string? note)
    {
        OperationId = operationId;
        OrderId = orderId;
        OrderRevision = orderRevision;
        Amount = amount;
        TransactionType = transactionType;
        ReversedPaymentId = reversedPaymentId;
        PerformedByUserId = performedByUserId;
        OccurredAtUtc = occurredAtUtc;
        Note = note;
    }

    public int Id { get; private set; }

    public Guid OperationId { get; private set; }

    public int OrderId { get; private set; }

    public int OrderRevision { get; private set; }

    public decimal Amount { get; private set; }

    public PaymentTransactionType TransactionType { get; private set; }

    public int? ReversedPaymentId { get; private set; }

    public Guid PerformedByUserId { get; private set; }

    public DateTime OccurredAtUtc { get; private set; }

    public string? Note { get; private set; }

    public Order Order { get; private set; } = null!;

    public ApplicationUser PerformedByUser { get; private set; } = null!;

    public OrderPayment? ReversedPayment { get; private set; }

    /// <summary>
    /// Creates an append-only cash collection transaction after validating entity-local invariants.
    /// Cross-table rules (confirmed order, closed session, approved excess, no active duplicate)
    /// must be enforced by the transactional application service.
    /// </summary>
    public static OrderPayment CreateCollection(
        Guid operationId,
        int orderId,
        int orderRevision,
        decimal amount,
        Guid performedByUserId,
        DateTime occurredAtUtc,
        string? note = null)
    {
        ValidateCommon(operationId, orderId, orderRevision, amount, performedByUserId, occurredAtUtc);

        string? normalizedNote = null;
        if (!string.IsNullOrWhiteSpace(note))
        {
            normalizedNote = note.Trim();
            if (normalizedNote.Length > FieldLengths.PaymentNoteMaxLength)
            {
                throw new ArgumentException(
                    $"Payment note cannot exceed {FieldLengths.PaymentNoteMaxLength} characters.",
                    nameof(note));
            }
        }

        return new OrderPayment(
            operationId,
            orderId,
            orderRevision,
            amount,
            PaymentTransactionType.Collection,
            reversedPaymentId: null,
            performedByUserId,
            occurredAtUtc,
            normalizedNote);
    }

    /// <summary>
    /// Creates an append-only full reversal transaction referencing an existing collection record.
    /// Cross-row rules (target is a Collection of the same order, revision, and full amount,
    /// and session is not Completed) must be enforced by the transactional application service.
    /// </summary>
    public static OrderPayment CreateReversal(
        Guid operationId,
        int orderId,
        int orderRevision,
        decimal amount,
        int reversedPaymentId,
        Guid performedByUserId,
        DateTime occurredAtUtc,
        string reason)
    {
        ValidateCommon(operationId, orderId, orderRevision, amount, performedByUserId, occurredAtUtc);
        ArgumentOutOfRangeException.ThrowIfLessThan(reversedPaymentId, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var normalizedReason = reason.Trim();
        if (normalizedReason.Length > FieldLengths.PaymentNoteMaxLength)
        {
            throw new ArgumentException(
                $"Reversal reason cannot exceed {FieldLengths.PaymentNoteMaxLength} characters.",
                nameof(reason));
        }

        return new OrderPayment(
            operationId,
            orderId,
            orderRevision,
            amount,
            PaymentTransactionType.Reversal,
            reversedPaymentId,
            performedByUserId,
            occurredAtUtc,
            normalizedReason);
    }

    private static void ValidateCommon(
        Guid operationId,
        int orderId,
        int orderRevision,
        decimal amount,
        Guid performedByUserId,
        DateTime occurredAtUtc)
    {
        if (operationId == Guid.Empty)
        {
            throw new ArgumentException("Operation id cannot be empty.", nameof(operationId));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(orderId, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(orderRevision, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(amount, 0m);

        const decimal maxDecimal18Scale2 = 9_999_999_999_999_999.99m;
        if (amount > maxDecimal18Scale2)
        {
            throw new ArgumentOutOfRangeException(
                nameof(amount),
                amount,
                "Amount exceeds maximum supported decimal(18,2) precision.");
        }

        if (decimal.Round(amount, 2, MidpointRounding.ToZero) != amount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(amount),
                amount,
                "Amount cannot contain more than 2 decimal places.");
        }

        if (performedByUserId == Guid.Empty)
        {
            throw new ArgumentException("Performing user id cannot be empty.", nameof(performedByUserId));
        }

        if (occurredAtUtc == default)
        {
            throw new ArgumentException("Occurrence UTC timestamp is required.", nameof(occurredAtUtc));
        }

        if (occurredAtUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException(
                "Occurrence timestamp must explicitly specify DateTimeKind.Utc.",
                nameof(occurredAtUtc));
        }
    }
}
