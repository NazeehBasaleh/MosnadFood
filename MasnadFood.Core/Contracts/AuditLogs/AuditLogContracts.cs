using System.ComponentModel.DataAnnotations;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Contracts.AuditLogs;

public sealed record AuditLogsQueryDto(
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    [param: NonEmptyGuid] Guid? ActorUserId = null,
    [param: DefinedEnum] AuditActorType? ActorType = null,
    [param: StringLength(FieldLengths.AuditActionMaxLength)] string? Action = null,
    [param: StringLength(FieldLengths.AuditEntityTypeMaxLength)] string? EntityType = null,
    [param: StringLength(FieldLengths.AuditEntityIdMaxLength)] string? EntityId = null,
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

public sealed record AuditLogDto(
    long Id,
    Guid? ActorUserId,
    string? ActorFullName,
    AuditActorType ActorType,
    string Action,
    string EntityType,
    string EntityId,
    string? OldValuesJson,
    string? NewValuesJson,
    DateTimeOffset OccurredAtUtc);
