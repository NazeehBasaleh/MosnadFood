namespace MasnadFood.Core.Enums;

/// <summary>
/// Identifies the type of cash excess ledger transaction recorded against an order.
/// </summary>
public enum PaymentTransactionType
{
    Collection = 1,
    Reversal = 2
}
