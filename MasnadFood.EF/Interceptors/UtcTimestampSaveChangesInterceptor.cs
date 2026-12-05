using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MasnadFood.Core.Common;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Interceptors;

/// <summary>
/// Centralizes UTC creation and modification timestamp updates using <see cref="TimeProvider"/>.
/// Does not alter append-only <see cref="OrderApproval.DecisionAtUtc"/> or <see cref="AuditLog.OccurredAtUtc"/>.
/// </summary>
public sealed class UtcTimestampSaveChangesInterceptor : SaveChangesInterceptor
{
    private readonly TimeProvider _timeProvider;

    public UtcTimestampSaveChangesInterceptor(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        ApplyTimestamps(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ApplyTimestamps(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void ApplyTimestamps(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity is ICreatableEntity creatable)
                {
                    creatable.CreatedAtUtc = utcNow;
                }

                if (entry.Entity is IAuditableEntity auditable)
                {
                    auditable.UpdatedAtUtc = utcNow;
                }
                else if (entry.Entity is SystemSetting setting)
                {
                    setting.UpdatedAtUtc = utcNow;
                }
            }
            else if (entry.State == EntityState.Modified)
            {
                if (entry.Entity is ICreatableEntity)
                {
                    entry.Property(nameof(ICreatableEntity.CreatedAtUtc)).IsModified = false;
                }

                if (entry.Entity is IAuditableEntity auditable)
                {
                    auditable.UpdatedAtUtc = utcNow;
                }
                else if (entry.Entity is SystemSetting setting)
                {
                    setting.UpdatedAtUtc = utcNow;
                }
            }
        }
    }
}
