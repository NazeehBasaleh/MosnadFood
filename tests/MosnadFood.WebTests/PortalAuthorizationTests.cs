using System.Security.Claims;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using MosnadFood.Web.Components.Pages.Administration;
using MosnadFood.Web.Components.Pages.Employee;
using MosnadFood.Web.Services.Auth;

namespace MosnadFood.WebTests;

public sealed class PortalAuthorizationTests
{
    [Theory]
    [InlineData("Admin", true, false, true, true, true)]
    [InlineData("Employee", true, false, false, true, true)]
    [InlineData("Admin", true, true, false, false, true)]
    [InlineData("Employee", false, false, false, false, false)]
    [InlineData("Unknown", true, false, false, false, true)]
    public async Task Policies_EnforceActiveRoleAndPasswordRotation(
        string role, bool active, bool mustChange, bool adminAllowed, bool orderingAllowed, bool passwordAllowed)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(PortalPolicies.Configure);
        using var container = services.BuildServiceProvider();
        var authorization = container.GetRequiredService<IAuthorizationService>();
        var session = new CircuitAuthSessionAccessor();
        session.SetSession(Login(role, active, mustChange, DateTimeOffset.UtcNow.AddMinutes(10)));
        using var provider = new CircuitAuthenticationStateProvider(session, TimeProvider.System);
        var principal = (await provider.GetAuthenticationStateAsync()).User;
        Assert.Equal(adminAllowed, (await authorization.AuthorizeAsync(principal, null, PortalPolicies.Administration)).Succeeded);
        Assert.Equal(orderingAllowed, (await authorization.AuthorizeAsync(principal, null, PortalPolicies.PersonalOrdering)).Succeeded);
        Assert.Equal(passwordAllowed, (await authorization.AuthorizeAsync(principal, null, PortalPolicies.PasswordChange)).Succeeded);
        Assert.DoesNotContain(principal.Claims, claim => claim.Value.Contains("server-only-jwt", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Provider_NotifiesOnRevocationAndRejectsExpiry()
    {
        var time = new ControlledTimeProvider();
        var session = new CircuitAuthSessionAccessor();
        using var provider = new CircuitAuthenticationStateProvider(session, time);
        var notifications = 0;
        provider.AuthenticationStateChanged += _ => notifications++;
        session.SetSession(Login("Admin", true, false, time.GetUtcNow().AddMinutes(1)));
        Assert.True((await provider.GetAuthenticationStateAsync()).User.Identity!.IsAuthenticated);
        time.UtcNow = time.GetUtcNow().AddMinutes(2);
        Assert.False((await provider.GetAuthenticationStateAsync()).User.Identity!.IsAuthenticated);
        Assert.Null(session.Current.AccessToken);
        Assert.True(notifications >= 2);
    }

    [Fact]
    public async Task Provider_HydratesCircuitSessionFromServerTicketOnceAndDoesNotResurrectAfterClear()
    {
        var time = new ControlledTimeProvider();
        var session = new CircuitAuthSessionAccessor();
        var ticketStore = new InMemoryServerAuthTicketStore(time);
        var user = new CurrentUserDto(Guid.NewGuid(), "admin", "مدير النظام", "", null, Gender.Male, ["Admin"], true, false);
        var ticketKey = ticketStore.PreRegisterSession(new AuthSessionState(user, "fresh-jwt-token", time.GetUtcNow().AddMinutes(30)));

        var httpContext = new DefaultHttpContext
        {
            User = ticketStore.CreatePrincipal(user, ticketKey, "Cookies")
        };
        var httpContextAccessor = new HttpContextAccessor { HttpContext = httpContext };

        using var provider = new CircuitAuthenticationStateProvider(session, time, ticketStore, httpContextAccessor);

        // Initial auth check immediately hydrates the circuit JWT before page OnInitializedAsync() fires.
        var authState = await provider.GetAuthenticationStateAsync();
        Assert.True(authState.User.Identity!.IsAuthenticated);
        Assert.Equal("fresh-jwt-token", session.GetValidAccessToken(time.GetUtcNow()));

        // Explicitly clearing the circuit session (e.g., on API 401) does not resurrect from ticketStore.
        session.Clear();
        var clearedState = await provider.GetAuthenticationStateAsync();
        Assert.False(clearedState.User.Identity!.IsAuthenticated);
        Assert.Null(session.GetValidAccessToken(time.GetUtcNow()));
    }

    [Theory]
    [InlineData(typeof(Dashboard), PortalPolicies.Administration)]
    [InlineData(typeof(Today), PortalPolicies.PersonalOrdering)]
    public void PortalEntryComponents_HaveInheritedAuthorizationAndSeparateLayouts(Type page, string policy)
    {
        var auth = Assert.Single(page.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>());
        Assert.Equal(policy, auth.Policy);
        var layout = Assert.Single(page.GetCustomAttributes(typeof(LayoutAttribute), true).Cast<LayoutAttribute>());
        Assert.Equal(policy == PortalPolicies.Administration ? "AdministrationLayout" : "EmployeeLayout", layout.LayoutType.Name);
    }

    private static LoginResponseDto Login(string role, bool active, bool mustChange, DateTimeOffset expires) =>
        new("server-only-jwt", expires, mustChange,
            new CurrentUserDto(Guid.NewGuid(), "test", "اختبار", "", null, Gender.Male, [role], active, mustChange));

    private sealed class ControlledTimeProvider : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 6, 6, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }
}
