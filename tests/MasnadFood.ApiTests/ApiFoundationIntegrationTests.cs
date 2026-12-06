using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MasnadFood.Api.Infrastructure.Configuration;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Health;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.ApiTests.TestHost;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;

namespace MasnadFood.ApiTests;

[Collection("SqlServerAuthSequential")]
public sealed class ApiFoundationIntegrationTests
{
    private static readonly string ValidRowVersion = Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

    private static async Task<ApiProblemDetails> ReadProblemAsync(HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<ApiProblemDetails>(ContractJsonSerializerOptions.Default);
        Assert.NotNull(problem);
        Assert.False(string.IsNullOrWhiteSpace(problem.TraceId));
        Assert.False(string.IsNullOrWhiteSpace(problem.ErrorCode));
        return problem;
    }

    private static string IssueValidEmployeeToken(MasnadFoodApiFactory factory, Core.Entities.ApplicationUser user)
    {
        var tokenService = factory.Services.GetRequiredService<IJwtTokenService>();
        return tokenService.IssueAccessToken(user, [RoleNames.Employee]).AccessToken;
    }

    [Fact]
    public async Task T01_T02_ApiTestHostStarts_AndLivenessReturns200()
    {
        await using var factory = new MasnadFoodApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<HealthStatusDto>(ContractJsonSerializerOptions.Default);
        Assert.NotNull(body);
        Assert.Equal("Healthy", body.Status);
        Assert.Equal(TimeSpan.Zero, body.CheckedAtUtc.Offset);
        Assert.True(response.Headers.Contains("X-Trace-Id"));
    }

    [Fact]
    public async Task T03_LivenessRemains200_WhenDatabaseIsUnavailable()
    {
        await using var factory = new MasnadFoodApiFactory(initialReady: false);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task T04_T05_T06_ReadinessReflectsDependencyAvailability_WithoutExposingConnectionDetails()
    {
        await using var factory = new MasnadFoodApiFactory(initialReady: true);
        using var client = factory.CreateClient();

        var okResponse = await client.GetAsync("/api/v1/health/ready");
        Assert.Equal(HttpStatusCode.OK, okResponse.StatusCode);

        factory.ReadinessChecker.IsReady = false;
        var failResponse = await client.GetAsync("/api/v1/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failResponse.StatusCode);

        var raw = await failResponse.Content.ReadAsStringAsync();
        var problem = JsonSerializer.Deserialize<ApiProblemDetails>(raw, ContractJsonSerializerOptions.Default);
        Assert.NotNull(problem);
        Assert.Equal(ApiErrorCodes.ServiceUnavailable, problem.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(problem.TraceId));
        Assert.DoesNotContain("Server=", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("MasnadFood_Test", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SqlException", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T07_InvalidJson_Returns400ValidationProblemDetails()
    {
        await using var factory = new MasnadFoodApiFactory();
        using var client = factory.CreateClient();

        using var content = new StringContent("{ invalid json", Encoding.UTF8, "application/json");
        var response = await client.PostAsync("/_test/echo-order", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.Equal(ApiErrorCodes.ValidationError, problem.ErrorCode);
    }

    [Fact]
    public async Task T08_MissingRequiredJsonProperty_Returns400ValidationError()
    {
        await using var factory = new MasnadFoodApiFactory();
        using var client = factory.CreateClient();

        var jsonMissingQuantity = $$"""{"items":[{"foodItemId":5,"expectedUnitPrice":2500.00}],"rowVersion":"{{ValidRowVersion}}"}""";
        using var content = new StringContent(jsonMissingQuantity, Encoding.UTF8, "application/json");
        var response = await client.PostAsync("/_test/echo-order", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.Equal(ApiErrorCodes.ValidationError, problem.ErrorCode);
        Assert.NotNull(problem.Errors);
    }

    [Fact]
    public async Task T09_T10_NumericAndUndefinedEnumValues_AreRejectedThroughMvcJson()
    {
        await using var factory = new MasnadFoodApiFactory();
        using var client = factory.CreateClient();

        using var validOrderJson = new StringContent(
            $$"""{"items":[{"foodItemId":1,"quantity":1,"expectedUnitPrice":1000}],"rowVersion":"{{ValidRowVersion}}"}""",
            Encoding.UTF8,
            "application/json");
        var validOrderRes = await client.PostAsync("/_test/echo-order", validOrderJson);
        Assert.Equal(HttpStatusCode.OK, validOrderRes.StatusCode);

        using var numericEnum = new StringContent("""{"mode":1}""", Encoding.UTF8, "application/json");
        var numRes = await client.PostAsync("/_test/enum-check", numericEnum);
        Assert.Equal(HttpStatusCode.BadRequest, numRes.StatusCode);
        Assert.Equal(ApiErrorCodes.ValidationError, (await ReadProblemAsync(numRes)).ErrorCode);

        using var undefinedEnum = new StringContent("""{"mode":"BogusMode"}""", Encoding.UTF8, "application/json");
        var undefRes = await client.PostAsync("/_test/enum-check", undefinedEnum);
        Assert.Equal(HttpStatusCode.BadRequest, undefRes.StatusCode);
        Assert.Equal(ApiErrorCodes.ValidationError, (await ReadProblemAsync(undefRes)).ErrorCode);
    }

    [Fact]
    public async Task T11_NestedDtoValidation_RejectsDuplicateFoodItemsAndInvalidLines()
    {
        await using var factory = new MasnadFoodApiFactory();
        using var client = factory.CreateClient();

        var duplicateJson = $$"""
            {
              "items": [
                { "foodItemId": 10, "quantity": 1, "expectedUnitPrice": 2500.00 },
                { "foodItemId": 10, "quantity": 2, "expectedUnitPrice": 2500.00 }
              ],
              "rowVersion": "{{ValidRowVersion}}"
            }
            """;

        using var content = new StringContent(duplicateJson, Encoding.UTF8, "application/json");
        var response = await client.PostAsync("/_test/echo-order", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.Equal(ApiErrorCodes.ValidationError, problem.ErrorCode);
        Assert.NotNull(problem.Errors);
    }

    [Fact]
    public async Task T12_InvalidRowVersion_Returns400ValidationError()
    {
        await using var factory = new MasnadFoodApiFactory();
        using var client = factory.CreateClient();

        using var content = new StringContent("""{"rowVersion":"AQID"}""", Encoding.UTF8, "application/json");
        var response = await client.PostAsync("/_test/concurrency", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.Equal(ApiErrorCodes.ValidationError, problem.ErrorCode);
    }

    [Fact]
    public async Task T13_InvalidMonetaryPrecision_Returns400ValidationError()
    {
        await using var factory = new MasnadFoodApiFactory();
        using var client = factory.CreateClient();

        var badFraction = $$"""{"items":[{"foodItemId":5,"quantity":1,"expectedUnitPrice":400.001}],"rowVersion":"{{ValidRowVersion}}"}""";
        using var content = new StringContent(badFraction, Encoding.UTF8, "application/json");
        var response = await client.PostAsync("/_test/echo-order", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.Equal(ApiErrorCodes.ValidationError, problem.ErrorCode);
    }

    [Fact]
    public async Task T14_QueryParameterValidation_ExecutesCorrectly()
    {
        await using var factory = new MasnadFoodApiFactory();
        using var client = factory.CreateClient();

        var missingParams = await client.GetAsync("/_test/period-query");
        Assert.Equal(HttpStatusCode.BadRequest, missingParams.StatusCode);
        Assert.Equal(ApiErrorCodes.ValidationError, (await ReadProblemAsync(missingParams)).ErrorCode);

        var invertedDates = await client.GetAsync("/_test/period-query?fromDate=2026-12-10&toDate=2026-12-01");
        Assert.Equal(HttpStatusCode.BadRequest, invertedDates.StatusCode);
        Assert.Equal(ApiErrorCodes.ValidationError, (await ReadProblemAsync(invertedDates)).ErrorCode);

        var validQuery = await client.GetAsync("/_test/period-query?fromDate=2026-12-01&toDate=2026-12-10");
        Assert.Equal(HttpStatusCode.OK, validQuery.StatusCode);
    }

    [Fact]
    public async Task T15_KnownApplicationAndConcurrencyExceptions_MapToExpectedStatuses()
    {
        await using var factory = new MasnadFoodApiFactory();
        using var client = factory.CreateClient();

        var conflict = await client.GetAsync("/_test/throw/app-conflict");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var conflictProblem = await ReadProblemAsync(conflict);
        Assert.Equal(ApiErrorCodes.OrderRevisionConflict, conflictProblem.ErrorCode);

        var rule = await client.GetAsync("/_test/throw/app-rule");
        Assert.Equal(HttpStatusCode.Conflict, rule.StatusCode);
        Assert.Equal(ApiErrorCodes.SessionCompletionBlockedUnpaidExcess, (await ReadProblemAsync(rule)).ErrorCode);

        var efConcurrency = await client.GetAsync("/_test/throw/concurrency");
        Assert.Equal(HttpStatusCode.Conflict, efConcurrency.StatusCode);
        Assert.Equal(ApiErrorCodes.ConcurrencyConflict, (await ReadProblemAsync(efConcurrency)).ErrorCode);
    }

    [Fact]
    public async Task T16_T17_T18_T26_UnknownException_ReturnsSanitized500WithoutStackTracesOrSecrets()
    {
        foreach (var env in new[] { "Development", "Production" })
        {
            await using var factory = new MasnadFoodApiFactory(environmentName: env);
            using var client = factory.CreateClient();

            var response = await client.GetAsync("/_test/throw/unknown");
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);

            var raw = await response.Content.ReadAsStringAsync();
            var problem = JsonSerializer.Deserialize<ApiProblemDetails>(raw, ContractJsonSerializerOptions.Default);
            Assert.NotNull(problem);
            Assert.Equal(ApiErrorCodes.InternalServerError, problem.ErrorCode);
            Assert.False(string.IsNullOrWhiteSpace(problem.TraceId));
            Assert.True(response.Headers.Contains("X-Trace-Id"));
            Assert.DoesNotContain("Password=Secret", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("at MasnadFood", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("InvalidOperationException", raw, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task T19_UnmatchedRoute_FailsClosedAnonymously_AndReturns404WhenAuthenticated()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var user = await dbHelper.CreateTestUserAsync("fnd19", "StrongPass!2026", isActive: true, mustChangePassword: false, RoleNames.Employee);
        var token = IssueValidEmployeeToken(factory, user);

        using var anonClient = factory.CreateClient();
        var anonResponse = await anonClient.GetAsync("/api/v1/does-not-exist");
        Assert.Equal(HttpStatusCode.Unauthorized, anonResponse.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthUnauthorized, (await ReadProblemAsync(anonResponse)).ErrorCode);

        using var authClient = factory.CreateClient();
        authClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var authResponse = await authClient.GetAsync("/api/v1/does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, authResponse.StatusCode);
        Assert.Equal(ApiErrorCodes.ResourceNotFound, (await ReadProblemAsync(authResponse)).ErrorCode);
    }

    [Fact]
    public async Task T20_UnsupportedHttpMethod_FailsClosedAnonymously_AndReturns405WhenAuthenticated()
    {
        await using var factory = new MasnadFoodApiFactory();
        await using var dbHelper = new SqlServerAuthTestHelper(factory.Services);
        var user = await dbHelper.CreateTestUserAsync("fnd20", "StrongPass!2026", isActive: true, mustChangePassword: false, RoleNames.Employee);
        var token = IssueValidEmployeeToken(factory, user);

        using var anonClient = factory.CreateClient();
        var anonResponse = await anonClient.PostAsync("/api/v1/health/live", content: null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonResponse.StatusCode);
        Assert.Equal(ApiErrorCodes.AuthUnauthorized, (await ReadProblemAsync(anonResponse)).ErrorCode);

        using var authClient = factory.CreateClient();
        authClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var authResponse = await authClient.PostAsync("/api/v1/health/live", content: null);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, authResponse.StatusCode);
        Assert.Equal(ApiErrorCodes.MethodNotAllowed, (await ReadProblemAsync(authResponse)).ErrorCode);
    }

    [Fact]
    public async Task T21_RateLimitExceeded_Returns429WithErrorCodeAndRetryAfter()
    {
        await using var factory = new MasnadFoodApiFactory(
            environmentName: "Production",
            rateLimitingEnabled: true,
            generalPermitLimit: 2);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/health/live")).StatusCode);

        var blocked = await client.GetAsync("/api/v1/health/live");
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.True(blocked.Headers.Contains("Retry-After"));

        var problem = await ReadProblemAsync(blocked);
        Assert.Equal(ApiErrorCodes.RateLimitExceeded, problem.ErrorCode);
    }

    [Fact]
    public async Task T22_MvcJsonSerialization_FollowsSharedContractStandards()
    {
        await using var factory = new MasnadFoodApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/_test/roundtrip-session");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var raw = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"operationalStatus\":\"Open\"", raw);
        Assert.Contains("\"businessDate\":\"2026-12-06\"", raw);
        Assert.Contains("\"openingTime\":\"08:00:00\"", raw);
        Assert.Contains("\"myOrderStatus\":\"Confirmed\"", raw);
    }

    [Fact]
    public async Task T23_T24_OpenApi_IsAvailableInDevelopmentWithBearerAuth_AndUnavailableInProduction()
    {
        await using var devFactory = new MasnadFoodApiFactory(environmentName: "Development");
        using var devClient = devFactory.CreateClient();
        var devRes = await devClient.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, devRes.StatusCode);
        var doc = await devRes.Content.ReadAsStringAsync();
        Assert.Contains("Mosnad Food API", doc);
        Assert.Contains("/api/v1/health/live", doc);
        Assert.Contains("/api/v1/health/ready", doc);
        Assert.Contains("/api/v1/auth/login", doc);
        Assert.Contains("/api/v1/auth/change-password", doc);
        Assert.Contains("/api/v1/auth/logout", doc);
        Assert.Contains("/api/v1/auth/me", doc);
        Assert.Contains("/api/v1/employees", doc);
        Assert.Contains("/api/v1/system-settings", doc);
        Assert.Contains("/api/v1/food-categories", doc);
        Assert.Contains("/api/v1/food-items", doc);
        Assert.Contains("/api/v1/food-items/menu", doc);
        Assert.Contains("/api/v1/daily-sessions/current", doc);
        Assert.Contains("/api/v1/daily-sessions", doc);
        Assert.Contains("/api/v1/daily-sessions/{id}/collections", doc);
        Assert.Contains("/api/v1/daily-sessions/{id}/export/preview", doc);
        Assert.Contains("/api/v1/daily-sessions/{id}/export\"", doc);
        Assert.Contains("/api/v1/daily-sessions/{id}/export/pdf", doc);
        Assert.Contains("/api/v1/daily-sessions/{id}/complete", doc);
        Assert.Contains("application/pdf", doc);
        Assert.Contains("/api/v1/orders/my-today", doc);
        Assert.Contains("/api/v1/orders/my-today/submit", doc);
        Assert.Contains("/api/v1/orders/my-today/revise", doc);
        Assert.Contains("/api/v1/orders/my-today/cancel", doc);
        Assert.Contains("/api/v1/orders/my-history", doc);
        Assert.Contains("/api/v1/orders/{id}", doc);
        Assert.Contains("/api/v1/orders/{id}/collection", doc);
        Assert.Contains("/api/v1/orders\"", doc);
        Assert.Contains("/api/v1/approvals/pending", doc);
        Assert.Contains("/api/v1/approvals/{orderId}/approve", doc);
        Assert.Contains("/api/v1/approvals/{orderId}/reject", doc);
        Assert.Contains("/api/v1/approvals/history", doc);
        Assert.Contains("/api/v1/order-payments/{id}/reverse", doc);
        Assert.Contains("/api/v1/order-payments\"", doc);
        Assert.Contains("/api/v1/reports/daily-financial", doc);
        Assert.Contains("/api/v1/reports/period-financial", doc);
        Assert.Contains("/api/v1/reports/employee-participation", doc);
        Assert.Contains("/api/v1/audit-logs", doc);
        Assert.Contains("\"bearer\"", doc, StringComparison.OrdinalIgnoreCase);

        await using var prodFactory = new MasnadFoodApiFactory(environmentName: "Production");
        await using var dbHelper = new SqlServerAuthTestHelper(prodFactory.Services);
        var user = await dbHelper.CreateTestUserAsync("fnd24", "StrongPass!2026", isActive: true, mustChangePassword: false, RoleNames.Employee);
        var token = IssueValidEmployeeToken(prodFactory, user);

        using var prodAnonClient = prodFactory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await prodAnonClient.GetAsync("/openapi/v1.json")).StatusCode);

        using var prodAuthClient = prodFactory.CreateClient();
        prodAuthClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var prodAuthRes = await prodAuthClient.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.NotFound, prodAuthRes.StatusCode);
    }

    [Fact]
    public async Task T25_SensitiveValidationValues_AreNotExposedInProblemDetails()
    {
        await using var factory = new MasnadFoodApiFactory();
        using var client = factory.CreateClient();

        using var content = new StringContent(
            """{"userName":"   ","password":"SuperSecretRejectedValue123!"}""",
            Encoding.UTF8,
            "application/json");
        var response = await client.PostAsync("/_test/login-shape", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("SuperSecretRejectedValue123!", raw);
    }

    [Fact]
    public void T27_MissingConnectionString_FailsClearlyWithoutExposingSecrets()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
        {
            using var missingCsFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseSetting("Jwt:SigningKey", MasnadFoodApiFactory.TestSigningKey);
                b.UseSetting("Jwt:TokenVersionFingerprintKey", MasnadFoodApiFactory.TestFingerprintKey);
                b.UseSetting("ConnectionStrings:DefaultConnection", "");
            });
            _ = missingCsFactory.Services;
        });

        Assert.Contains("DefaultConnection", ex.Message);
    }

    [Fact]
    public async Task T28_RealSqlServerReadiness_ReadOnlyAgainstIsolatedTestDatabase()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = MasnadFoodApiFactory.TestConnectionString,
                ["Health:ReadinessTimeoutSeconds"] = "3",
                ["Health:CheckPendingMigrations"] = "true"
            })
            .Build();

        services.AddOptions<HealthOptions>().Bind(config.GetSection(HealthOptions.SectionName));
        MasnadFood.EF.Extensions.DependencyInjection.AddPersistence(services, config);
        services.AddScoped<IDatabaseReadinessChecker, SqlServerReadinessChecker>();

        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var checker = scope.ServiceProvider.GetRequiredService<IDatabaseReadinessChecker>();

        var isReady = await checker.IsReadyAsync(CancellationToken.None);
        Assert.True(isReady);
    }

    [Fact]
    public async Task T29_SecurityResponseHeaders_AreAppliedConsistently()
    {
        await using var factory = new MasnadFoodApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/v1/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
    }

    [Fact]
    public async Task T30_UnsupportedMediaType_Returns415ProblemDetails()
    {
        await using var factory = new MasnadFoodApiFactory();
        using var client = factory.CreateClient();

        using var content = new StringContent("userName=ali&password=Secret!", Encoding.UTF8, "text/plain");
        var response = await client.PostAsync("/api/v1/auth/login", content);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        var problem = await ReadProblemAsync(response);
        Assert.Equal(ApiErrorCodes.UnsupportedMediaType, problem.ErrorCode);
    }

    [Fact]
    public void T31_JwtStartupValidation_RejectsMissingWeakOrSharedSecretKeys()
    {
        // Weak (< 32 bytes) signing key rejected at startup
        Assert.Throws<OptionsValidationException>(() =>
        {
            using var weakFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseSetting("ConnectionStrings:DefaultConnection", MasnadFoodApiFactory.TestConnectionString);
                b.UseSetting("Jwt:SigningKey", "too-short");
                b.UseSetting("Jwt:TokenVersionFingerprintKey", MasnadFoodApiFactory.TestFingerprintKey);
            });
            _ = weakFactory.Services;
        });

        // Sequential weak key rejected at startup
        Assert.Throws<OptionsValidationException>(() =>
        {
            using var seqFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseSetting("ConnectionStrings:DefaultConnection", MasnadFoodApiFactory.TestConnectionString);
                b.UseSetting("Jwt:SigningKey", "1234567890abcdefghijklmnop!@#$%^");
                b.UseSetting("Jwt:TokenVersionFingerprintKey", MasnadFoodApiFactory.TestFingerprintKey);
            });
            _ = seqFactory.Services;
        });

        // Identical signing and fingerprint keys rejected at startup
        Assert.Throws<OptionsValidationException>(() =>
        {
            using var sharedFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
            {
                b.UseSetting("ConnectionStrings:DefaultConnection", MasnadFoodApiFactory.TestConnectionString);
                b.UseSetting("Jwt:SigningKey", MasnadFoodApiFactory.TestSigningKey);
                b.UseSetting("Jwt:TokenVersionFingerprintKey", MasnadFoodApiFactory.TestSigningKey);
            });
            _ = sharedFactory.Services;
        });
    }

    [Fact]
    public void T32_ConnectionStringResolution_EnforcesPriorityOrder_AuthPreservation_AndTestHostGuard()
    {
        const string configuredConn = "Server=cfg;Database=DbCfg;Trusted_Connection=True;";
        const string userSecretConn = "Server=sec;Database=DbSec;User Id=u;Password=p;";
        const string envConn = "Server=env;Database=DbEnv;User Id=u2;Password=p2;";
        const string explicitConn = "Server=exp;Database=MasnadFood_Test;Trusted_Connection=True;";

        // Ordered lowest-to-highest matching ASP.NET Core ConfigurationBuilder order
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = configuredConn })
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = userSecretConn })
            .AddInMemoryCollection(new Dictionary<string, string?> { [MasnadFood.EF.Extensions.ConnectionStringResolver.EnvironmentFallbackVariable] = envConn })
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = explicitConn })
            .Build();

        Assert.Equal(explicitConn, MasnadFood.EF.Extensions.ConnectionStringResolver.ResolveForRuntime(cfg, isDevelopment: true));

        // Without explicit override -> Env (MASNADFOOD_CONNECTION_STRING) beats UserSecrets
        var withoutExplicit = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = configuredConn })
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = userSecretConn })
            .AddInMemoryCollection(new Dictionary<string, string?> { [MasnadFood.EF.Extensions.ConnectionStringResolver.EnvironmentFallbackVariable] = envConn })
            .Build();

        Assert.Equal(envConn, MasnadFood.EF.Extensions.ConnectionStringResolver.ResolveForRuntime(withoutExplicit, isDevelopment: true));

        // Automated test host strictly prohibits fallback even when isDevelopment is true
        var emptyConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = "" })
            .Build();
        Assert.True(MasnadFood.EF.Extensions.ConnectionStringResolver.IsAutomatedTestHost());
        Assert.Null(MasnadFood.EF.Extensions.ConnectionStringResolver.ResolveForRuntime(emptyConfig, isDevelopment: true));
        Assert.Null(MasnadFood.EF.Extensions.ConnectionStringResolver.ResolveForRuntime(emptyConfig, isDevelopment: false));
    }
}
