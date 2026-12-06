using System.Text.Json;
using Microsoft.Extensions.Configuration;
using MasnadFood.EF.Data;

namespace MasnadFood.EF.Extensions;

/// <summary>
/// Resolves SQL Server connection strings across ASP.NET Core runtime and EF Core design-time tools
/// using strict priority:
/// 1. Explicit connection configuration (<c>--connection</c> or command-line/host override)
/// 2. Environment variables (<c>ConnectionStrings__DefaultConnection</c>, <c>MASNADFOOD_CONNECTION_STRING</c>)
/// 3. User Secrets (Development only)
/// 4. Configured <c>ConnectionStrings:DefaultConnection</c> (<c>appsettings.*.json</c>)
/// 5. Preserved <c>FallbackConnection</c> (Development-only, strictly blocked in Production and automated test hosts)
/// </summary>
public static class ConnectionStringResolver
{
    public const string DefaultConnectionName = "DefaultConnection";
    public const string EnvironmentFallbackVariable = "MASNADFOOD_CONNECTION_STRING";
    private const string ApiUserSecretsId = "d4c7f6f8-9a21-4e3b-8b0c-19a4f8b2d105";

    public static string? ResolveForRuntime(
        IConfiguration configuration,
        string connectionStringName = DefaultConnectionName,
        bool isDevelopment = false)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionStringName);

        var connectionKey = $"ConnectionStrings:{connectionStringName}";
        var isTestHost = IsAutomatedTestHost();

        if (configuration is IConfigurationRoot root)
        {
            var providers = root.Providers.ToArray();
            for (var i = providers.Length - 1; i >= 0; i--)
            {
                var provider = providers[i];
                var providerName = provider.GetType().Name;
                var providerDesc = provider.ToString() ?? string.Empty;

                // Never allow automated test hosts to read a developer's local secrets.json.
                if (isTestHost && providerDesc.Contains("secrets.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (provider.TryGet(connectionKey, out var directValue))
                {
                    if (!string.IsNullOrWhiteSpace(directValue))
                    {
                        return directValue;
                    }

                    // An explicit empty override from host/CLI/memory stops lower fallback layers cleanly.
                    if (!providerName.Contains("JsonConfigurationProvider", StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }
                }

                if (string.Equals(connectionStringName, DefaultConnectionName, StringComparison.OrdinalIgnoreCase)
                    && provider.TryGet(EnvironmentFallbackVariable, out var altValue)
                    && !string.IsNullOrWhiteSpace(altValue))
                {
                    return altValue;
                }
            }
        }
        else
        {
            var primary = configuration.GetConnectionString(connectionStringName);
            if (!string.IsNullOrWhiteSpace(primary))
            {
                return primary;
            }

            if (string.Equals(connectionStringName, DefaultConnectionName, StringComparison.OrdinalIgnoreCase))
            {
                var alt = configuration[EnvironmentFallbackVariable];
                if (!string.IsNullOrWhiteSpace(alt))
                {
                    return alt;
                }
            }
        }

        if (isDevelopment && !isTestHost)
        {
            var fallback = ApplicationDbContextFactory.DevelopmentFallbackConnection;
            if (!string.IsNullOrWhiteSpace(fallback))
            {
                return fallback;
            }
        }

        return null;
    }

    public static string? ResolveForDesignTime(string[] args, string? startupProjectDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(args);

        // 1. Explicit CLI --connection argument
        var explicitConn = TryReadExplicitConnectionArg(args);
        if (!string.IsNullOrWhiteSpace(explicitConn))
        {
            return explicitConn;
        }

        // 2. Environment variables
        var envDefault = Environment.GetEnvironmentVariable($"ConnectionStrings__{DefaultConnectionName}");
        if (!string.IsNullOrWhiteSpace(envDefault))
        {
            return envDefault;
        }

        var envAlt = Environment.GetEnvironmentVariable(EnvironmentFallbackVariable);
        if (!string.IsNullOrWhiteSpace(envAlt))
        {
            return envAlt;
        }

        var environmentName =
            Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
            ?? "Development";
        var isDevelopment = string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase);

        // 3. User Secrets (non-Production design-time convenience)
        if (isDevelopment)
        {
            var secretConn = TryReadUserSecretsConnectionString(ApiUserSecretsId);
            if (!string.IsNullOrWhiteSpace(secretConn))
            {
                return secretConn;
            }
        }

        // 4. Configured DefaultConnection in appsettings.{Environment}.json -> appsettings.json
        var apiDir = ResolveApiDirectory(startupProjectDirectory);
        if (apiDir is not null)
        {
            var envSettingsConn = TryReadAppSettingsConnectionString(
                Path.Combine(apiDir, $"appsettings.{environmentName}.json"),
                DefaultConnectionName);
            if (!string.IsNullOrWhiteSpace(envSettingsConn))
            {
                return envSettingsConn;
            }

            var baseSettingsConn = TryReadAppSettingsConnectionString(
                Path.Combine(apiDir, "appsettings.json"),
                DefaultConnectionName);
            if (!string.IsNullOrWhiteSpace(baseSettingsConn))
            {
                return baseSettingsConn;
            }
        }

        // 5. Final development-only fallback (never active in Production or test hosts)
        if (isDevelopment && !IsAutomatedTestHost())
        {
            var fallback = ApplicationDbContextFactory.DevelopmentFallbackConnection;
            if (!string.IsNullOrWhiteSpace(fallback))
            {
                return fallback;
            }
        }

        return null;
    }

    public static bool IsAutomatedTestHost()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VSTEST_HOST_DEBUG"))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MASNADFOOD_TEST_CONNECTION_STRING")))
        {
            return true;
        }

        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            var name = asm.GetName().Name;
            if (name is null)
            {
                continue;
            }

            if (name.StartsWith("xunit", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("testhost", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Microsoft.TestPlatform", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? TryReadExplicitConnectionArg(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--connection", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                return args[i + 1];
            }

            if (arg.StartsWith("--connection=", StringComparison.OrdinalIgnoreCase))
            {
                return arg["--connection=".Length..];
            }

            if (arg.StartsWith("--ConnectionStrings:DefaultConnection=", StringComparison.OrdinalIgnoreCase))
            {
                return arg["--ConnectionStrings:DefaultConnection=".Length..];
            }
        }

        return null;
    }

    private static string? TryReadUserSecretsConnectionString(string userSecretsId)
    {
        var baseDir = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "UserSecrets")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".microsoft", "usersecrets");

        var secretsPath = Path.Combine(baseDir, userSecretsId, "secrets.json");
        if (!File.Exists(secretsPath))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(secretsPath));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (root.TryGetProperty($"ConnectionStrings:{DefaultConnectionName}", out var flatProp)
                && flatProp.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(flatProp.GetString()))
            {
                return flatProp.GetString();
            }

            if (root.TryGetProperty("ConnectionStrings", out var csObj)
                && csObj.ValueKind == JsonValueKind.Object
                && csObj.TryGetProperty(DefaultConnectionName, out var nestedProp)
                && nestedProp.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(nestedProp.GetString()))
            {
                return nestedProp.GetString();
            }

            if (root.TryGetProperty(EnvironmentFallbackVariable, out var altProp)
                && altProp.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(altProp.GetString()))
            {
                return altProp.GetString();
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static string? TryReadAppSettingsConnectionString(string filePath, string connectionStringName)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(filePath));
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("ConnectionStrings", out var csObj)
                || csObj.ValueKind != JsonValueKind.Object
                || !csObj.TryGetProperty(connectionStringName, out var connProp)
                || connProp.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var value = connProp.GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ResolveApiDirectory(string? hintDirectory)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(hintDirectory))
        {
            candidates.Add(hintDirectory);
        }

        var cwd = Directory.GetCurrentDirectory();
        candidates.Add(cwd);
        candidates.Add(Path.Combine(cwd, "MasnadFood.Api"));
        candidates.Add(Path.GetFullPath(Path.Combine(cwd, "..", "MasnadFood.Api")));

        foreach (var candidate in candidates)
        {
            if (File.Exists(Path.Combine(candidate, "appsettings.json"))
                && File.Exists(Path.Combine(candidate, "MasnadFood.Api.csproj")))
            {
                return candidate;
            }
        }

        return null;
    }
}
