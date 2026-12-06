using System.ComponentModel.DataAnnotations;

namespace MasnadFood.Api.Infrastructure.Configuration;

public sealed class ApiOptions
{
    public const string SectionName = "Api";

    [Required(AllowEmptyStrings = false)]
    public string Title { get; init; } = "Mosnad Food API";

    [Required(AllowEmptyStrings = false)]
    public string Version { get; init; } = "v1";

    public bool EnableHttpsRedirection { get; init; } = true;

    public bool EnableHstsInProduction { get; init; } = true;

    /// <summary>
    /// Rejects non-HTTPS requests to sensitive API routes in non-Development environments
    /// before credentials or tokens are processed over cleartext HTTP.
    /// </summary>
    public bool RequireHttpsForSensitiveEndpoints { get; init; } = true;
}

public sealed class RequestLimitsOptions
{
    public const string SectionName = "RequestLimits";

    [Range(1024, 104_857_600)]
    public long MaxRequestBodySizeBytes { get; init; } = 1_048_576;

    [Range(1024, 65536)]
    public int MaxRequestHeadersTotalSizeBytes { get; init; } = 32_768;
}

public sealed class ApiRateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    public bool Enabled { get; init; } = true;

    [Range(1, 100_000)]
    public int GeneralPermitLimit { get; init; } = 120;

    [Range(1, 3600)]
    public int GeneralWindowSeconds { get; init; } = 60;

    [Range(0, 1000)]
    public int GeneralQueueLimit { get; init; } = 0;

    [Range(1, 1000)]
    public int LoginPermitLimit { get; init; } = 10;

    [Range(1, 3600)]
    public int LoginWindowSeconds { get; init; } = 60;

    [Range(0, 100)]
    public int LoginQueueLimit { get; init; } = 0;
}

public static class RateLimitPolicies
{
    public const string GeneralApi = "general-api";
    public const string Login = "login";
}

public sealed class HealthOptions
{
    public const string SectionName = "Health";

    [Range(1, 30)]
    public int ReadinessTimeoutSeconds { get; init; } = 3;

    /// <summary>
    /// Optional compatibility check for pending EF migrations.
    /// Defaults to false so readiness stays lightweight (SELECT 1).
    /// </summary>
    public bool CheckPendingMigrations { get; init; } = false;
}
