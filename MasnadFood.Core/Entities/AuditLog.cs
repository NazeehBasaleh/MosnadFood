using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Entities;

/// <summary>
/// Append-only audit trail entry recording user and automated system operations
/// without exposing authentication secrets.
/// </summary>
public class AuditLog
{
    private AuditLog()
    {
    }

    private AuditLog(
        Guid? actorUserId,
        AuditActorType actorType,
        string action,
        string entityType,
        string entityId,
        DateTime occurredAtUtc,
        string? oldValuesJson,
        string? newValuesJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);

        ActorUserId = actorUserId;
        ActorType = actorType;
        Action = action.Trim();
        EntityType = entityType.Trim();
        EntityId = entityId.Trim();
        OccurredAtUtc = occurredAtUtc;
        OldValuesJson = oldValuesJson;
        NewValuesJson = newValuesJson;
    }

    public long Id { get; private set; }

    public Guid? ActorUserId { get; private set; }

    public AuditActorType ActorType { get; private set; }

    public string Action { get; private set; } = null!;

    public string EntityType { get; private set; } = null!;

    public string EntityId { get; private set; } = null!;

    public string? OldValuesJson { get; private set; }

    public string? NewValuesJson { get; private set; }

    public DateTime OccurredAtUtc { get; private set; }

    public ApplicationUser? ActorUser { get; private set; }

    public static AuditLog ForUser(
        Guid actorUserId,
        string action,
        string entityType,
        string entityId,
        DateTime occurredAtUtc,
        string? oldValuesJson = null,
        string? newValuesJson = null)
    {
        if (actorUserId == Guid.Empty)
        {
            throw new ArgumentException("Actor user id is required for user audit entries.", nameof(actorUserId));
        }

        return new AuditLog(
            actorUserId,
            AuditActorType.User,
            action,
            entityType,
            entityId,
            occurredAtUtc,
            oldValuesJson,
            newValuesJson);
    }

    public static AuditLog ForSystem(
        string action,
        string entityType,
        string entityId,
        DateTime occurredAtUtc,
        string? oldValuesJson = null,
        string? newValuesJson = null) =>
        new(
            actorUserId: null,
            AuditActorType.System,
            action,
            entityType,
            entityId,
            occurredAtUtc,
            oldValuesJson,
            newValuesJson);
}
