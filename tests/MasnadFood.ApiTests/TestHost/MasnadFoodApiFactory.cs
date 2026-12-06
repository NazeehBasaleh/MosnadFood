using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MasnadFood.Api.Infrastructure.Health;

namespace MasnadFood.ApiTests.TestHost;

public sealed class MutableTestTimeProvider(DateTimeOffset initialUtc) : TimeProvider
{
    private DateTimeOffset _utcNow = initialUtc.ToUniversalTime();

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void SetUtcNow(DateTimeOffset utcNow) => _utcNow = utcNow.ToUniversalTime();

    public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
}

public sealed class FakeDatabaseReadinessChecker : IDatabaseReadinessChecker
{
    public bool IsReady { get; set; } = true;

    public Task<bool> IsReadyAsync(CancellationToken cancellationToken) =>
        Task.FromResult(IsReady);
}

public sealed class MasnadFoodApiFactory(
    string environmentName = "Development",
    bool rateLimitingEnabled = false,
    int generalPermitLimit = 120,
    int loginPermitLimit = 10,
    bool initialReady = true,
    bool includeTestControllers = true,
    bool requireHttpsForSensitiveEndpoints = false,
    int maxFailedAccessAttempts = 5,
    int defaultLockoutSeconds = 900,
    int accessTokenLifetimeMinutes = 60,
    int clockSkewSeconds = 30,
    string? connectionStringOverride = null,
    MutableTestTimeProvider? customTimeProvider = null,
    Action<IServiceCollection>? extraServices = null) : WebApplicationFactory<Program>
{
    public const string TestConnectionString =
        "Server=localhost;Database=MasnadFood_Test;Trusted_Connection=True;TrustServerCertificate=True;";

    // Deterministic non-production test-only secrets (at least 32 UTF-8 bytes each and distinct).
    public const string TestSigningKey =
        "TestOnly_JwtSigningKey_MasnadFood_API05_9f8e7d6c5b4a3210!";

    public const string TestFingerprintKey =
        "TestOnly_FingerprintKey_MasnadFood_API05_1234567890ABCDEF!";

    public const string TestIssuer = "MasnadFood.Api";
    public const string TestAudience = "MosnadFood.Web";

    public FakeDatabaseReadinessChecker ReadinessChecker { get; } = new() { IsReady = initialReady };

    public MutableTestTimeProvider Time { get; } =
        customTimeProvider ?? new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 6, 7, 0, 0, TimeSpan.Zero));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environmentName);

        builder.UseSetting("ConnectionStrings:DefaultConnection", connectionStringOverride ?? TestConnectionString);
        builder.UseSetting("Api:EnableHttpsRedirection", "false");
        builder.UseSetting("Api:RequireHttpsForSensitiveEndpoints", requireHttpsForSensitiveEndpoints.ToString());
        builder.UseSetting("RateLimiting:Enabled", rateLimitingEnabled.ToString());
        builder.UseSetting("RateLimiting:GeneralPermitLimit", generalPermitLimit.ToString());
        builder.UseSetting("RateLimiting:GeneralWindowSeconds", "60");
        builder.UseSetting("RateLimiting:GeneralQueueLimit", "0");
        builder.UseSetting("RateLimiting:LoginPermitLimit", loginPermitLimit.ToString());
        builder.UseSetting("RateLimiting:LoginWindowSeconds", "60");
        builder.UseSetting("RateLimiting:LoginQueueLimit", "0");
        builder.UseSetting("Jwt:Issuer", TestIssuer);
        builder.UseSetting("Jwt:Audience", TestAudience);
        builder.UseSetting("Jwt:SigningKey", TestSigningKey);
        builder.UseSetting("Jwt:TokenVersionFingerprintKey", TestFingerprintKey);
        builder.UseSetting("Jwt:AccessTokenLifetimeMinutes", accessTokenLifetimeMinutes.ToString());
        builder.UseSetting("Jwt:ClockSkewSeconds", clockSkewSeconds.ToString());
        builder.UseSetting("IdentitySecurity:MaxFailedAccessAttempts", maxFailedAccessAttempts.ToString());
        builder.UseSetting("IdentitySecurity:DefaultLockoutSeconds", defaultLockoutSeconds.ToString());

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);

            services.RemoveAll<IDatabaseReadinessChecker>();
            services.AddSingleton<IDatabaseReadinessChecker>(ReadinessChecker);

            if (includeTestControllers)
            {
                services.AddControllers()
                    .AddApplicationPart(typeof(DiagnosticTestController).Assembly);
            }

            extraServices?.Invoke(services);
        });
    }
}
