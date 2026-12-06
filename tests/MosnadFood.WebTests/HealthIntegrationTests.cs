extern alias ApiApp;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ApiDbChecker = ApiApp::MasnadFood.Api.Infrastructure.Health.IDatabaseReadinessChecker;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Errors;

namespace MosnadFood.WebTests;

public sealed class HealthIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _webFactory;

    public HealthIntegrationTests(WebApplicationFactory<Program> webFactory)
    {
        _webFactory = webFactory;
    }

    [Fact]
    public async Task WebShell_RendersArabicRtlAndDesignSystemWithoutLeakingSecrets()
    {
        using var client = _webFactory.CreateClient();
        using var response = await client.GetAsync("/");
        response.EnsureSuccessStatusCode();

        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("lang=\"ar\"", html, StringComparison.Ordinal);
        Assert.Contains("dir=\"rtl\"", html, StringComparison.Ordinal);
        Assert.Contains("Readex+Pro", html, StringComparison.Ordinal);
        Assert.Matches(@"bootstrap\.rtl\.min(\.[A-Za-z0-9_-]+)?\.css", html);
        Assert.Matches(@"mosnadfood(\.[A-Za-z0-9_-]+)?\.css", html);
        Assert.Contains("class=\"mf-app\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("ConnectionStrings", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("JwtSigningKey", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HealthApiClient_ConsumesLiveAndReadyEndpointsFromMasnadApi()
    {
        var readinessChecker = new ToggleDatabaseReadinessChecker { IsReady = true };

        await using var apiFactory = new WebApplicationFactory<ApiApp::Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("ConnectionStrings:DefaultConnection",
                    "Server=localhost;Database=MasnadFood_Test;Trusted_Connection=True;TrustServerCertificate=True;");
                builder.UseSetting("Api:EnableHttpsRedirection", "false");
                builder.UseSetting("RateLimiting:Enabled", "false");
                builder.UseSetting("DailySessionScheduler:Enabled", "false");
                builder.UseSetting("Jwt:Issuer", "MasnadFood.Api");
                builder.UseSetting("Jwt:Audience", "MosnadFood.Web");
                builder.UseSetting("Jwt:SigningKey", "TestOnly_WebTests_JwtSigningKey_1234567890ABCDEF!");
                builder.UseSetting("Jwt:TokenVersionFingerprintKey", "TestOnly_WebTests_FingerprintKey_1234567890ABCDEF!");

                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<ApiDbChecker>();
                    services.AddSingleton<ApiDbChecker>(readinessChecker);
                });
            });

        using var apiHttpClient = apiFactory.CreateClient();
        var healthClient = CreateHealthClient(apiHttpClient);

        var live = await healthClient.GetLivenessAsync();
        Assert.True(live.IsSuccess);
        Assert.Equal("Healthy", live.Value!.Status);

        var ready = await healthClient.GetReadinessAsync();
        Assert.True(ready.IsSuccess);
        Assert.Equal("Healthy", ready.Value!.Status);

        readinessChecker.IsReady = false;
        var unavailable = await healthClient.GetReadinessAsync();
        Assert.True(unavailable.IsFailure);
        Assert.Equal(503, unavailable.StatusCode);
        Assert.Equal(ApiErrorCodeCatalog.ServiceUnavailable, unavailable.Error!.ErrorCode);
        Assert.Equal(ApiErrorCategory.ServiceUnavailable, unavailable.Error.Category);
    }

    private static HealthApiClient CreateHealthClient(HttpClient apiHttpClient)
    {
        var apiClient = new MosnadApiClient(
            new FactoryAdapter(apiHttpClient),
            new CircuitAuthSessionAccessor(),
            TimeProvider.System,
            Options.Create(new ApiClientOptions
            {
                BaseUrl = apiHttpClient.BaseAddress!.ToString(),
                TimeoutSeconds = 30,
                PdfTimeoutSeconds = 90
            }),
            NullLogger<MosnadApiClient>.Instance);

        return new HealthApiClient(apiClient);
    }

    private sealed class FactoryAdapter(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class ToggleDatabaseReadinessChecker : ApiDbChecker
    {
        public bool IsReady { get; set; } = true;

        public Task<bool> IsReadyAsync(CancellationToken cancellationToken) =>
            Task.FromResult(IsReady);
    }
}
