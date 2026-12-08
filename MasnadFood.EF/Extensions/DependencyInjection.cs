using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MasnadFood.EF.Data;
using MasnadFood.EF.Interceptors;
using MasnadFood.EF.Seed;

namespace MasnadFood.EF.Extensions;

/// <summary>
/// Registers EF Core persistence, SQL Server provider, interceptors, and idempotent seeders.
/// Host applications using <see cref="RoleSeeder"/> must also register ASP.NET Core Identity
/// (<c>AddIdentityCore&lt;ApplicationUser&gt;().AddRoles&lt;ApplicationRole&gt;().AddEntityFrameworkStores&lt;ApplicationDbContext&gt;()</c>).
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddPersistence(
        this IServiceCollection services,
        IConfiguration configuration,
        string connectionStringName = ConnectionStringResolver.DefaultConnectionName,
        bool allowDevelopmentFallback = false)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionStringName);

        var connectionString = ConnectionStringResolver.ResolveForRuntime(
            configuration,
            connectionStringName,
            isDevelopment: allowDevelopmentFallback);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Connection string '{connectionStringName}' is missing or empty.");
        }

        return services.AddPersistence(connectionString);
    }

    public static IServiceCollection AddPersistence(
        this IServiceCollection services,
        string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<UtcTimestampSaveChangesInterceptor>();
        services.AddSingleton<AppendOnlySaveChangesInterceptor>();

        services.AddDbContext<ApplicationDbContext>((serviceProvider, options) =>
        {
            options.UseSqlServer(connectionString, sqlOptions =>
            {
                sqlOptions.MigrationsAssembly(typeof(ApplicationDbContext).Assembly.FullName);
            });

            options.AddInterceptors(
                serviceProvider.GetRequiredService<UtcTimestampSaveChangesInterceptor>(),
                serviceProvider.GetRequiredService<AppendOnlySaveChangesInterceptor>());
        });

        services.AddScoped<RoleSeeder>();
        services.AddScoped<SystemSettingsSeeder>();
        services.AddScoped<MenuSeeder>();
        services.AddScoped<DatabaseSeeder>();

        return services;
    }
}
