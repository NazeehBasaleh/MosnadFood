using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace MosnadFood.WebTests;

/// <summary>Tests the real Web host only; these are not hosted backend connectivity evidence.</summary>
public sealed class HealthIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _webFactory;

    public HealthIntegrationTests(WebApplicationFactory<Program> webFactory) => _webFactory = webFactory;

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
        Assert.DoesNotContain("AccessToken", html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/admin")]
    [InlineData("/admin/dashboard")]
    [InlineData("/employee")]
    [InlineData("/employee/today")]
    [InlineData("/auth/change-password")]
    public async Task ProtectedRoutes_ChallengeDirectAnonymousRequests(string path)
    {
        using var client = _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/auth/login", new Uri(response.Headers.Location!.ToString()).AbsolutePath);
    }

    [Theory]
    [InlineData("/auth/login")]
    [InlineData("/auth/access-denied")]
    public async Task PublicAuthRoutes_DoNotRedirectInALoop(string path)
    {
        using var client = _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
