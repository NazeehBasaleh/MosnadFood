namespace MasnadFood.Core.Enums;

/// <summary>
/// Represents the lifecycle states of an independent daily lunch session.
/// </summary>
public enum DailySessionStatus
{
    Scheduled = 1,
    Open = 2,
    Closed = 3,
    Exported = 4,
    Completed = 5
}
