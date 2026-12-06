namespace MasnadFood.Core.Enums;

/// <summary>
/// Calculated employee excess payment status for a confirmed order.
/// Not persisted as a database column; non-confirmed orders evaluate to null in API contracts.
/// </summary>
public enum ExcessPaymentStatus
{
    NotRequired = 1,
    Unpaid = 2,
    Paid = 3
}
