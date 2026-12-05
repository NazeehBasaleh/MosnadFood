namespace MasnadFood.EF.Seed;

/// <summary>
/// Coordinates idempotent initial database seeding without applying migrations or seeding fictional business/user data.
/// </summary>
public sealed class DatabaseSeeder
{
    private readonly RoleSeeder _roleSeeder;
    private readonly SystemSettingsSeeder _systemSettingsSeeder;

    public DatabaseSeeder(RoleSeeder roleSeeder, SystemSettingsSeeder systemSettingsSeeder)
    {
        _roleSeeder = roleSeeder ?? throw new ArgumentNullException(nameof(roleSeeder));
        _systemSettingsSeeder = systemSettingsSeeder ?? throw new ArgumentNullException(nameof(systemSettingsSeeder));
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        await _roleSeeder.SeedAsync(cancellationToken);
        await _systemSettingsSeeder.SeedAsync(cancellationToken);
    }
}
