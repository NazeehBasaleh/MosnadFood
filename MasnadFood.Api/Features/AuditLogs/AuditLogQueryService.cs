using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.AuditLogs;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.AuditLogs;

/// <summary>
/// Read-only administrative audit trail query service performing indexed DB-side filtering,
/// deterministic descending chronology ordering (<c>OccurredAtUtc DESC, Id DESC</c>),
/// and defensive read-side JSON secret scrubbing.
/// </summary>
public sealed class AuditLogQueryService(ApplicationDbContext dbContext) : IAuditLogQueryService
{
    public async Task<PagedResponseDto<AuditLogDto>> GetPagedAsync(
        AuditLogsQueryDto query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.FromUtc.HasValue && query.ToUtc.HasValue && query.FromUtc.Value > query.ToUtc.Value)
        {
            throw new AppValidationException("FromUtc must be less than or equal to ToUtc.");
        }

        if (query.Page < 1)
        {
            throw new AppValidationException("Page must be greater than or equal to 1.");
        }

        if (query.PageSize < 1 || query.PageSize > PaginationDefaults.MaxPageSize)
        {
            throw new AppValidationException($"PageSize must be between 1 and {PaginationDefaults.MaxPageSize}.");
        }

        var filtered = dbContext.AuditLogs.AsNoTracking();

        if (query.FromUtc.HasValue)
        {
            var fromUtc = query.FromUtc.Value.UtcDateTime;
            filtered = filtered.Where(l => l.OccurredAtUtc >= fromUtc);
        }

        if (query.ToUtc.HasValue)
        {
            var toUtc = query.ToUtc.Value.UtcDateTime;
            filtered = filtered.Where(l => l.OccurredAtUtc <= toUtc);
        }

        if (query.ActorUserId.HasValue)
        {
            var actorUserId = query.ActorUserId.Value;
            filtered = filtered.Where(l => l.ActorUserId == actorUserId);
        }

        if (query.ActorType.HasValue)
        {
            var actorType = query.ActorType.Value;
            filtered = filtered.Where(l => l.ActorType == actorType);
        }

        if (!string.IsNullOrWhiteSpace(query.Action))
        {
            var action = query.Action.Trim();
            filtered = filtered.Where(l => l.Action == action);
        }

        if (!string.IsNullOrWhiteSpace(query.EntityType))
        {
            var entityType = query.EntityType.Trim();
            filtered = filtered.Where(l => l.EntityType == entityType);
        }

        if (!string.IsNullOrWhiteSpace(query.EntityId))
        {
            var entityId = query.EntityId.Trim();
            filtered = filtered.Where(l => l.EntityId == entityId);
        }

        var totalCount = await filtered.CountAsync(cancellationToken);
        if (totalCount == 0)
        {
            return PagedResponseDto<AuditLogDto>.Create([], query.Page, query.PageSize, 0);
        }

        var rows = await filtered
            .OrderByDescending(l => l.OccurredAtUtc)
            .ThenByDescending(l => l.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(l => new
            {
                l.Id,
                l.ActorUserId,
                ActorFullName = l.ActorUser != null ? l.ActorUser.FullName : null,
                l.ActorType,
                l.Action,
                l.EntityType,
                l.EntityId,
                l.OldValuesJson,
                l.NewValuesJson,
                l.OccurredAtUtc
            })
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(r => new AuditLogDto(
                Id: r.Id,
                ActorUserId: r.ActorUserId,
                ActorFullName: r.ActorFullName,
                ActorType: r.ActorType,
                Action: r.Action,
                EntityType: r.EntityType,
                EntityId: r.EntityId,
                OldValuesJson: AuditJsonSanitizer.Sanitize(r.OldValuesJson),
                NewValuesJson: AuditJsonSanitizer.Sanitize(r.NewValuesJson),
                OccurredAtUtc: new DateTimeOffset(DateTime.SpecifyKind(r.OccurredAtUtc, DateTimeKind.Utc))))
            .ToArray();

        return PagedResponseDto<AuditLogDto>.Create(items, query.Page, query.PageSize, totalCount);
    }
}
