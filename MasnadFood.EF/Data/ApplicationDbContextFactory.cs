using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using MasnadFood.EF.Interceptors;

namespace MasnadFood.EF.Data;

/// <summary>
/// Design-time factory enabling EF Core migration tooling without connecting to a database
/// or hardcoding credentials.
/// </summary>
public sealed class ApplicationDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var connectionString = ResolveConnectionString(args);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Design-time connection string is not configured. Supply '--connection \"<connection-string>\"' " +
                "or set environment variable 'ConnectionStrings__DefaultConnection' or 'MASNADFOOD_CONNECTION_STRING'.");
        }

        var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();
        optionsBuilder.UseSqlServer(connectionString, sqlOptions =>
        {
            sqlOptions.MigrationsAssembly(typeof(ApplicationDbContext).Assembly.FullName);
        });

        optionsBuilder.AddInterceptors(
            new UtcTimestampSaveChangesInterceptor(TimeProvider.System),
            new AppendOnlySaveChangesInterceptor());

        return new ApplicationDbContext(optionsBuilder.Options);
    }

    private static string? ResolveConnectionString(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--connection", StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
            ?? Environment.GetEnvironmentVariable("MASNADFOOD_CONNECTION_STRING");
    }
}
