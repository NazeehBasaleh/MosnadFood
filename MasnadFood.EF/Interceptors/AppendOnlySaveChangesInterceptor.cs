using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MasnadFood.Core.Entities;

namespace MasnadFood.EF.Interceptors;

/// <summary>
/// Enforces append-only semantics on <see cref="OrderApproval"/>, <see cref="AuditLog"/>, and <see cref="OrderPayment"/>,
/// and blocks physical deletion of <see cref="ApplicationUser"/> (accounts must be deactivated via <c>IsActive = false</c>)
/// for tracked EF Core <c>SaveChanges</c> and <c>SaveChangesAsync</c> operations.
/// Note: Direct SQL, <c>ExecuteUpdate</c>, and <c>ExecuteDelete</c> bypass change-tracker interceptors
/// and must be restricted via application boundaries and production database permissions.
/// </summary>
public sealed class AppendOnlySaveChangesInterceptor : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        ValidateProtectedOperations(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ValidateProtectedOperations(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private static void ValidateProtectedOperations(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.Entity is ApplicationUser && entry.State == EntityState.Deleted)
            {
                throw new InvalidOperationException(
                    "Physical deletion of ApplicationUser is prohibited. Deactivate the account by setting IsActive = false.");
            }

            if (entry.Entity is not (OrderApproval or AuditLog or OrderPayment))
            {
                continue;
            }

            if (entry.State is EntityState.Modified or EntityState.Deleted)
            {
                throw new InvalidOperationException(
                    $"Entity '{entry.Entity.GetType().Name}' is append-only and cannot be {entry.State.ToString().ToLowerInvariant()}.");
            }
        }
    }
}
