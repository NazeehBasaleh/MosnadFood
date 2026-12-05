using Microsoft.EntityFrameworkCore;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;
using MasnadFood.EF.Data;

namespace MasnadFood.EF.Seed;

/// <summary>
/// Idempotently seeds the single <see cref="SystemSetting"/> record (Id = 1) with approved initial defaults
/// without overwriting existing administrator configuration.
/// </summary>
public sealed class SystemSettingsSeeder
{
    private readonly ApplicationDbContext _dbContext;

    public SystemSettingsSeeder(ApplicationDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        var exists = await _dbContext.SystemSettings
            .AsNoTracking()
            .AnyAsync(s => s.Id == SystemDefaults.SystemSettingId, cancellationToken);

        if (exists)
        {
            return;
        }

        _dbContext.SystemSettings.Add(new SystemSetting());
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
