using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using MasnadFood.EF.Extensions;
using MasnadFood.EF.Interceptors;

namespace MasnadFood.EF.Data;

/// <summary>
/// Design-time factory enabling EF Core CLI and migration tooling with unified
/// connection resolution matching ASP.NET Core runtime precedence.
/// </summary>
public sealed class ApplicationDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    // Plaintext hosting credentials must live in local User Secrets or Environment Variables, never tracked source.
    private const string? FallbackConnection = null;

    internal static string? DevelopmentFallbackConnection => FallbackConnection;

    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var connectionString = ConnectionStringResolver.ResolveForDesignTime(args);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Design-time connection string 'DefaultConnection' is not configured. Supply '--connection \"<connection-string>\"', " +
                "set environment variable 'ConnectionStrings__DefaultConnection' or 'MASNADFOOD_CONNECTION_STRING', or configure User Secrets.");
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
}
