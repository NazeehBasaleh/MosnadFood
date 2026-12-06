using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Extensions;
using MosnadFood.Web.Services.Auth;

namespace MosnadFood.WebTests;

public sealed class FrontendOptionsAndDiTests
{
    [Fact]
    public void AddFrontendApiIntegration_ResolvesApiClientSectionAndNormalizesBaseUri()
    {
        var services = CreateServices(new Dictionary<string, string?>
        {
            ["ApiClient:BaseUrl"] = "https://api.example.com",
            ["ApiClient:TimeoutSeconds"] = "45",
            ["ApiClient:PdfTimeoutSeconds"] = "120"
        }, Environments.Production);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<ApiClientOptions>>().Value;

        Assert.Equal("https://api.example.com/", options.GetNormalizedBaseUri().ToString());
        Assert.Equal(45, options.TimeoutSeconds);
        Assert.Equal(120, options.PdfTimeoutSeconds);
        Assert.False(options.IncludeDiagnosticDetailsInDevelopment);
    }

    [Fact]
    public void AddFrontendApiIntegration_FallsBackToLegacyApiBaseUrlKey()
    {
        var services = CreateServices(new Dictionary<string, string?>
        {
            ["ApiBaseUrl"] = "https://mosnadfoodapi.runasp.net"
        }, Environments.Development);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<ApiClientOptions>>().Value;

        Assert.Equal("https://mosnadfoodapi.runasp.net/", options.GetNormalizedBaseUri().ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-url")]
    [InlineData("ftp://api.example.com")]
    [InlineData("https://user:pass@api.example.com")]
    [InlineData("https://api.example.com?foo=bar")]
    public void AddFrontendApiIntegration_RejectsInvalidBaseUrlOnValidation(string invalidBaseUrl)
    {
        var services = CreateServices(new Dictionary<string, string?>
        {
            ["ApiClient:BaseUrl"] = invalidBaseUrl
        }, Environments.Production);

        using var provider = services.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() =>
            _ = provider.GetRequiredService<IOptions<ApiClientOptions>>().Value);
    }

    [Fact]
    public void AuthSessionAccessor_IsScopedPerCircuitAndNeverSharedAcrossScopes()
    {
        var services = CreateServices(new Dictionary<string, string?>
        {
            ["ApiClient:BaseUrl"] = "https://api.example.com"
        }, Environments.Development);

        using var provider = services.BuildServiceProvider();
        using var circuitA = provider.CreateScope();
        using var circuitB = provider.CreateScope();

        var sessionA = circuitA.ServiceProvider.GetRequiredService<IAuthSessionAccessor>();
        var sessionB = circuitB.ServiceProvider.GetRequiredService<IAuthSessionAccessor>();

        var user = new CurrentUserDto(
            Guid.NewGuid(),
            "employee1",
            "أحمد علي",
            "777000111",
            null,
            Gender.Male,
            ["Employee"],
            true,
            false);

        sessionA.SetSession(new LoginResponseDto(
            "secret-jwt-for-circuit-a",
            DateTimeOffset.UtcNow.AddMinutes(30),
            false,
            user));

        Assert.True(sessionA.Current.IsAuthenticated);
        Assert.False(sessionB.Current.IsAuthenticated);
        Assert.Null(sessionB.GetValidAccessToken(DateTimeOffset.UtcNow));
    }

    private static ServiceCollection CreateServices(
        Dictionary<string, string?> settings,
        string environmentName)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFrontendApiIntegration(configuration, new FakeHostEnvironment(environmentName));
        return services;
    }

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "MosnadFood.Web";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
