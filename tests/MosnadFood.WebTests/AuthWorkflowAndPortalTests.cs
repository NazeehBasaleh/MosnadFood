using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Errors;

namespace MosnadFood.WebTests;

public sealed class AuthWorkflowAndPortalTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _webFactory;

    public AuthWorkflowAndPortalTests(WebApplicationFactory<Program> webFactory)
    {
        _webFactory = webFactory;
    }

    [Theory]
    [InlineData("https://evil.com/steal")]
    [InlineData("//evil.com/steal")]
    [InlineData("/\\evil.com")]
    [InlineData("/auth/login")]
    [InlineData("/auth/session/establish?code=123")]
    [InlineData("relative-no-slash")]
    public void AuthRedirectResolver_RejectsOpenRedirectsAndUnsafePaths(string unsafeUrl)
    {
        Assert.Null(AuthRedirectResolver.SanitizeLocalReturnUrl(unsafeUrl));
    }

    [Fact]
    public void AuthRedirectResolver_RoutesRolesAndEnforcesMandatoryPasswordChange()
    {
        var admin = CreateUser(["Admin", "Employee"], mustChangePassword: false);
        var employee = CreateUser(["Employee"], mustChangePassword: false);
        var tempUser = CreateUser(["Admin"], mustChangePassword: true);

        Assert.Equal("/admin", AuthRedirectResolver.ResolvePostLoginRoute(admin, null));
        Assert.Equal("/employee/today", AuthRedirectResolver.ResolvePostLoginRoute(admin, "/employee/today"));
        Assert.Equal("/employee", AuthRedirectResolver.ResolvePostLoginRoute(employee, null));
        Assert.Equal("/employee", AuthRedirectResolver.ResolvePostLoginRoute(employee, "/admin/dashboard"));
        Assert.Equal("/auth/change-password", AuthRedirectResolver.ResolvePostLoginRoute(tempUser, "/admin"));
    }

    [Fact]
    public async Task LoginChangePasswordAndLogout_ManageTokensServerSideAndHandleErrors()
    {
        var loginJwt = "super-secret-jwt-initial";
        var rotatedJwt = "super-secret-jwt-rotated";
        var logoutCalled = false;
        var meCallCount = 0;

        var handler = new StubHttpMessageHandler(async (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/api/v1/auth/login", StringComparison.Ordinal))
            {
                var body = JsonSerializer.Deserialize<LoginRequestDto>(
                    await request.Content!.ReadAsStringAsync(),
                    ContractJsonSerializerOptions.Default)!;

                if (body.UserName == "disabled.user")
                {
                    return ProblemResponse(403, ApiErrorCodeCatalog.AuthAccountDisabled);
                }

                if (body.UserName == "locked.user")
                {
                    return ProblemResponse(423, ApiErrorCodeCatalog.AuthLockedOut);
                }

                if (body.Password == "wrong")
                {
                    return ProblemResponse(401, ApiErrorCodeCatalog.AuthInvalidCredentials);
                }

                return JsonResponse(new LoginResponseDto(
                    loginJwt,
                    DateTimeOffset.UtcNow.AddMinutes(30),
                    true,
                    CreateUser(["Admin"], mustChangePassword: true)));
            }

            if (path.EndsWith("/api/v1/auth/change-password", StringComparison.Ordinal))
            {
                Assert.Equal($"Bearer {loginJwt}", request.Headers.Authorization?.ToString());
                return JsonResponse(new LoginResponseDto(
                    rotatedJwt,
                    DateTimeOffset.UtcNow.AddMinutes(30),
                    false,
                    CreateUser(["Admin"], mustChangePassword: false)));
            }

            if (path.EndsWith("/api/v1/auth/me", StringComparison.Ordinal))
            {
                meCallCount++;
                return ProblemResponse(401, ApiErrorCodeCatalog.AuthTokenExpired);
            }

            if (path.EndsWith("/api/v1/auth/logout", StringComparison.Ordinal))
            {
                Assert.Equal($"Bearer {rotatedJwt}", request.Headers.Authorization?.ToString());
                logoutCalled = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var sessionAccessor = new CircuitAuthSessionAccessor();
        var ticketStore = new InMemoryServerAuthTicketStore(TimeProvider.System);
        var workflow = CreateWorkflow(handler, sessionAccessor, ticketStore);

        // Disabled & locked & invalid credential cases
        var disabled = await workflow.LoginAsync(new LoginRequestDto("disabled.user", "pass"), null);
        Assert.False(disabled.Succeeded);
        Assert.Equal(ApiErrorCodeCatalog.AuthAccountDisabled, disabled.Error!.ErrorCode);

        var locked = await workflow.LoginAsync(new LoginRequestDto("locked.user", "pass"), null);
        Assert.False(locked.Succeeded);
        Assert.Equal(ApiErrorCodeCatalog.AuthLockedOut, locked.Error!.ErrorCode);

        var invalid = await workflow.LoginAsync(new LoginRequestDto("ahmad", "wrong"), null);
        Assert.False(invalid.Succeeded);
        Assert.Equal(ApiErrorCodeCatalog.AuthInvalidCredentials, invalid.Error!.ErrorCode);

        // Successful login -> mustChangePassword routes to /auth/change-password via server handoff
        var login = await workflow.LoginAsync(new LoginRequestDto("admin", "TempPass1!"), "/admin");
        Assert.True(login.Succeeded);
        Assert.StartsWith("/auth/session/establish?code=", login.RedirectUrl, StringComparison.Ordinal);
        Assert.Equal(loginJwt, sessionAccessor.Current.AccessToken);

        // Mandatory password change -> rotates token & routes to /admin
        var change = await workflow.ChangePasswordAsync(new ChangePasswordRequestDto("TempPass1!", "NewStrong123!", "NewStrong123!"));
        Assert.True(change.Succeeded);
        Assert.Equal(rotatedJwt, sessionAccessor.Current.AccessToken);
        Assert.False(sessionAccessor.Current.MustChangePassword);

        // Logout -> calls API logout & clears circuit session
        var signOutUrl = await workflow.LogoutAsync();
        Assert.True(logoutCalled);
        Assert.False(sessionAccessor.Current.IsAuthenticated);
        Assert.Equal("/auth/session/signout", signOutUrl);

        // Expired token detected via /api/v1/auth/me clears session cleanly
        sessionAccessor.SetSession(new LoginResponseDto(
            rotatedJwt,
            DateTimeOffset.UtcNow.AddMinutes(10),
            false,
            CreateUser(["Employee"], mustChangePassword: false)));
        var secondWorkflow = CreateWorkflow(handler, sessionAccessor, ticketStore);
        var valid = await secondWorkflow.EnsureCircuitInitializedAsync();
        Assert.False(valid);
        Assert.Equal(1, meCallCount);
        Assert.False(sessionAccessor.Current.IsAuthenticated);
    }

    [Fact]
    public async Task PortalRoutes_EnforceRolesPasswordChangeAndOpaqueServerCookieWithoutLeakingJwt()
    {
        const string adminJwt = "never-expose-admin-jwt-in-browser";
        const string employeeJwt = "never-expose-employee-jwt-in-browser";

        using var anonymousClient = CreateCookieClient();
        var anonAdminResp = await anonymousClient.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.Redirect, anonAdminResp.StatusCode);
        Assert.Contains("/auth/login", anonAdminResp.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);

        var ticketStore = _webFactory.Services.GetRequiredService<IServerAuthTicketStore>();

        // 1. Admin session: accesses both /admin and /employee; cookie & HTML never contain JWT
        var adminCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser(["Admin"], mustChangePassword: false), adminJwt, DateTimeOffset.UtcNow.AddMinutes(30)),
            "/admin");

        using var adminClient = CreateCookieClient();
        var adminEstablish = await adminClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(adminCode)}");
        Assert.Equal(HttpStatusCode.Redirect, adminEstablish.StatusCode);
        Assert.Equal("/admin", adminEstablish.Headers.Location!.OriginalString);

        var setCookieHeader = string.Join(";", adminEstablish.Headers.GetValues("Set-Cookie"));
        Assert.DoesNotContain(adminJwt, setCookieHeader, StringComparison.Ordinal);

        var adminPage = await adminClient.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.OK, adminPage.StatusCode);
        var adminHtml = await adminPage.Content.ReadAsStringAsync();
        Assert.DoesNotContain(adminJwt, adminHtml, StringComparison.Ordinal);

        var adminEmployeePage = await adminClient.GetAsync("/employee");
        Assert.Equal(HttpStatusCode.OK, adminEmployeePage.StatusCode);

        // Sign out revokes access
        var signOut = await adminClient.GetAsync("/auth/session/signout");
        Assert.Equal(HttpStatusCode.Redirect, signOut.StatusCode);
        var afterSignOut = await adminClient.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.Redirect, afterSignOut.StatusCode);
        Assert.Contains("/auth/login", afterSignOut.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);

        // 2. Employee session: accesses /employee, blocked from /admin
        var employeeCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser(["Employee"], mustChangePassword: false), employeeJwt, DateTimeOffset.UtcNow.AddMinutes(30)),
            "/employee");

        using var empClient = CreateCookieClient();
        var empEstablish = await empClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(employeeCode)}");
        Assert.Equal("/employee", empEstablish.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await empClient.GetAsync("/employee")).StatusCode);

        var empBlocked = await empClient.GetAsync("/admin");
        Assert.Equal(HttpStatusCode.Redirect, empBlocked.StatusCode);
        Assert.Contains("/auth/access-denied", empBlocked.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);

        // 3. MustChangePassword user: blocked from /employee, allowed on /auth/change-password
        var tempCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser(["Employee"], mustChangePassword: true), employeeJwt, DateTimeOffset.UtcNow.AddMinutes(30)),
            "/auth/change-password");

        using var tempClient = CreateCookieClient();
        await tempClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(tempCode)}");
        Assert.Equal(HttpStatusCode.OK, (await tempClient.GetAsync("/auth/change-password")).StatusCode);

        var tempBlocked = await tempClient.GetAsync("/employee");
        Assert.Equal(HttpStatusCode.Redirect, tempBlocked.StatusCode);
        Assert.Contains("/auth/access-denied", tempBlocked.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private HttpClient CreateCookieClient() =>
        _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    private static FrontendAuthWorkflowService CreateWorkflow(
        StubHttpMessageHandler handler,
        IAuthSessionAccessor sessionAccessor,
        IServerAuthTicketStore ticketStore)
    {
        var bearerHandler = new BearerTokenHandler { InnerHandler = handler };
        var httpClient = new HttpClient(bearerHandler)
        {
            BaseAddress = new Uri("https://api.example.test/api/v1/")
        };

        var apiClient = new MosnadApiClient(
            new SingleFactory(httpClient),
            sessionAccessor,
            TimeProvider.System,
            Options.Create(new ApiClientOptions
            {
                BaseUrl = "https://api.example.test/api/v1",
                TimeoutSeconds = 30,
                PdfTimeoutSeconds = 90
            }),
            NullLogger<MosnadApiClient>.Instance);

        return new FrontendAuthWorkflowService(
            new AuthApiClient(apiClient),
            sessionAccessor,
            ticketStore,
            new Microsoft.AspNetCore.Http.HttpContextAccessor(),
            TimeProvider.System);
    }

    private static CurrentUserDto CreateUser(IReadOnlyList<string> roles, bool mustChangePassword) =>
        new(
            Guid.NewGuid(),
            "user1",
            "سالم محمد",
            "777123456",
            null,
            Gender.Male,
            roles,
            true,
            mustChangePassword);

    private static HttpResponseMessage JsonResponse<T>(T value) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(value, ContractJsonSerializerOptions.Default),
                Encoding.UTF8,
                "application/json")
        };

    private static HttpResponseMessage ProblemResponse(int statusCode, string errorCode)
    {
        var problem = new ApiProblemDetails(
            $"https://mosnadfood.local/errors/{errorCode.ToLowerInvariant()}",
            "Error",
            statusCode,
            null,
            "/api/v1/auth",
            errorCode,
            "trace-test");

        return new HttpResponseMessage((HttpStatusCode)statusCode)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(problem, ContractJsonSerializerOptions.Default),
                Encoding.UTF8,
                "application/problem+json")
        };
    }

    private sealed class SingleFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }
}
