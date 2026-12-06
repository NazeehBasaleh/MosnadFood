using System.Text.Json;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Entities;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Infrastructure.Auditing;

public interface IAuditWriter
{
    void StageUserEvent(
        Guid actorUserId,
        string action,
        string entityType,
        string entityId,
        object? oldValues = null,
        object? newValues = null);

    void StageSystemEvent(
        string action,
        string entityType,
        string entityId,
        object? oldValues = null,
        object? newValues = null);
}

/// <summary>
/// Centralized append-only <see cref="AuditLog"/> writer that stages allowlisted JSON audit entries
/// on <see cref="ApplicationDbContext"/> so business/security mutations and their audit trails commit atomically.
/// </summary>
public sealed class AuditWriter(
    ApplicationDbContext dbContext,
    TimeProvider timeProvider) : IAuditWriter
{
    public void StageUserEvent(
        Guid actorUserId,
        string action,
        string entityType,
        string entityId,
        object? oldValues = null,
        object? newValues = null)
    {
        var log = AuditLog.ForUser(
            actorUserId,
            action,
            entityType,
            entityId,
            timeProvider.GetUtcNow().UtcDateTime,
            SerializeAllowlisted(oldValues),
            SerializeAllowlisted(newValues));

        dbContext.AuditLogs.Add(log);
    }

    public void StageSystemEvent(
        string action,
        string entityType,
        string entityId,
        object? oldValues = null,
        object? newValues = null)
    {
        var log = AuditLog.ForSystem(
            action,
            entityType,
            entityId,
            timeProvider.GetUtcNow().UtcDateTime,
            SerializeAllowlisted(oldValues),
            SerializeAllowlisted(newValues));

        dbContext.AuditLogs.Add(log);
    }

    private static string? SerializeAllowlisted(object? payload) =>
        payload is null
            ? null
            : JsonSerializer.Serialize(payload, ContractJsonSerializerOptions.Default);
}
