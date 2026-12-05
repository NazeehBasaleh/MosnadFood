namespace MasnadFood.Core.Enums;

/// <summary>
/// Represents the lifecycle states of an employee's individual order within a daily session.
/// </summary>
public enum OrderStatus
{
    Draft = 1,
    PendingApproval = 2,
    Confirmed = 3,
    Rejected = 4,
    Cancelled = 5
}
