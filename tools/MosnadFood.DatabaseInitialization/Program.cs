using System.Data;
using MasnadFood.Core.Entities;
using MasnadFood.EF.Data;
using MasnadFood.EF.Extensions;
using MasnadFood.EF.Seed;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Operator-only baseline initialization. No web host, scheduler, migrations,
// synthetic records or administrator creation. Default behavior is read-only.
if (args.Length == 1 && args[0] == "--help")
{
    Console.WriteLine("Usage: --confirm-database <exact-name> [--apply]");
    Console.WriteLine("Connection: ConnectionStrings__DefaultConnection environment secret only.");
    Console.WriteLine("Default: verify database, project migrations and baseline counts without writes.");
    Console.WriteLine("--apply: transactionally invoke existing DatabaseSeeder (roles/settings/menu).");
    return 0;
}

var apply = false;
string? expectedDatabase = null;
for (var index = 0; index < args.Length; index++)
{
    if (args[index] == "--apply" && !apply)
        apply = true;
    else if (args[index] == "--confirm-database" && expectedDatabase is null && index + 1 < args.Length)
        expectedDatabase = args[++index];
    else
    {
        Console.Error.WriteLine("Invalid arguments. Run with --help. No changes made.");
        return 2;
    }
}

if (string.IsNullOrWhiteSpace(expectedDatabase))
{
    Console.Error.WriteLine("--confirm-database <exact-name> is required. No connection attempted.");
    return 2;
}

var connectionSecret = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionSecret))
{
    Console.Error.WriteLine("Required connection environment secret is missing. No connection attempted.");
    return 2;
}

try
{
    var connection = new SqlConnectionStringBuilder(connectionSecret);
    if (!string.Equals(connection.InitialCatalog, expectedDatabase, StringComparison.Ordinal))
    {
        Console.Error.WriteLine("Configured database differs from confirmation. No connection attempted.");
        return 2;
    }

    var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["ConnectionStrings:DefaultConnection"] = connectionSecret
    }).Build();
    var services = new ServiceCollection();
    // No SQL command or connection logging. Errors below never print exception messages.
    services.AddLogging(logging => logging.ClearProviders());
    services.AddPersistence(configuration, allowDevelopmentFallback: false);
    services.AddIdentityCore<ApplicationUser>().AddRoles<ApplicationRole>()
        .AddEntityFrameworkStores<ApplicationDbContext>();
    await using var provider = services.BuildServiceProvider();
    await using var scope = provider.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    var liveName = await db.Database.SqlQueryRaw<string>("SELECT DB_NAME() AS [Value]").SingleAsync();
    if (!string.Equals(liveName, expectedDatabase, StringComparison.Ordinal))
        throw new InvalidOperationException("Database mismatch.");

    var expectedMigrations = db.Database.GetMigrations().Order(StringComparer.Ordinal).ToArray();
    var appliedMigrations = (await db.Database.GetAppliedMigrationsAsync()).Order(StringComparer.Ordinal).ToArray();
    if (expectedMigrations.Length == 0 || !expectedMigrations.SequenceEqual(appliedMigrations, StringComparer.Ordinal))
    {
        Console.Error.WriteLine("Applied migrations do not match project migrations. No migrations or writes performed.");
        return 3;
    }

    Console.WriteLine($"Database target and {expectedMigrations.Length} project migrations verified.");
    Console.WriteLine(
        $"Before: Roles={await db.Roles.CountAsync()}, SystemSettings={await db.SystemSettings.CountAsync()}, Users={await db.Users.CountAsync()}, FoodCategories={await db.FoodCategories.CountAsync()}, FoodItems={await db.FoodItems.CountAsync()}.");
    if (!apply)
    {
        Console.WriteLine("Read-only preflight complete. No records changed.");
        return 0;
    }

    await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
    await scope.ServiceProvider.GetRequiredService<DatabaseSeeder>().SeedAsync();
    await transaction.CommitAsync();
    Console.WriteLine(
        $"After: Roles={await db.Roles.CountAsync()}, SystemSettings={await db.SystemSettings.CountAsync()}, Users={await db.Users.CountAsync()}, FoodCategories={await db.FoodCategories.CountAsync()}, FoodItems={await db.FoodItems.CountAsync()}.");
    Console.WriteLine("Existing seeders completed. Configure real operational settings and use the existing bootstrap-admin CLI separately.");
    return 0;
}
catch (Exception)
{
    Console.Error.WriteLine("Initialization failed; uncommitted writes rolled back. Inspect the environment securely; no secrets are printed.");
    return 1;
}
