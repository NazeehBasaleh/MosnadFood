namespace MasnadFood.Core.Enums;

/// <summary>
/// Distinguishes user-initiated actions from automated system actions in the audit trail.
/// </summary>
public enum AuditActorType
{
    User = 1,
    System = 2
}
