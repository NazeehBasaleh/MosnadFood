using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.Layout;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Navigation;

namespace MosnadFood.WebTests;

public sealed class PortalLayoutNavigationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _webFactory;

    public PortalLayoutNavigationTests(WebApplicationFactory<Program> webFactory)
    {
        _webFactory = webFactory;
    }

    [Fact]
    public void PortalNavigationRegistry_DefinesExpectedAdminGroupsAndEmployeeBottomItems()
    {
        var adminKeys = PortalNavigationRegistry.AdminGroups
            .SelectMany(g => g.Items)
            .Select(i => i.Key)
            .ToList();

        Assert.Equal(9, adminKeys.Count);
        Assert.Contains("admin-dashboard", adminKeys);
        Assert.Contains("admin-sessions", adminKeys);
        Assert.Contains("admin-approvals", adminKeys);
        Assert.Contains("admin-collections", adminKeys);
        Assert.Contains("admin-menu", adminKeys);
        Assert.Contains("admin-employees", adminKeys);
        Assert.Contains("admin-reports", adminKeys);
        Assert.Contains("admin-settings", adminKeys);
        Assert.Contains("admin-audit", adminKeys);

        var (title, group) = PortalNavigationRegistry.ResolveAdminPageMeta("https://localhost:7076/admin/dashboard");
        Assert.Equal("لوحة التحكم", title);
        Assert.Equal("التشغيل اليومي", group);

        Assert.Equal(4, PortalNavigationRegistry.EmployeeNavItems.Count);
        Assert.Equal(["الرئيسية", "قائمة الطعام", "طلباتي", "حسابي"],
            PortalNavigationRegistry.EmployeeNavItems.Select(x => x.TitleAr).ToArray());
        Assert.Equal("الرئيسية", PortalNavigationRegistry.ResolveEmployeePageTitle("/employee/today"));
    }

    [Fact]
    public async Task AdministrationAndEmployeeLayouts_RenderExpectedNavigationForRoles()
    {
        var adminUser = CreateUser("مدير مسند", ["Admin", "Employee"]);
        var adminHtml = await RenderLayoutAsync<AdministrationLayout>(adminUser, "https://localhost:7076/admin/dashboard");

        Assert.Contains("mf-admin-shell", adminHtml, StringComparison.Ordinal);
        Assert.Contains("mf-sidebar", adminHtml, StringComparison.Ordinal);
        Assert.Contains("/image/logo.png", adminHtml, StringComparison.Ordinal);
        Assert.Contains("mf-admin-content__breadcrumb", adminHtml, StringComparison.Ordinal);
        Assert.Contains("mf-breadcrumb", adminHtml, StringComparison.Ordinal);
        Assert.Contains("لوحة التحكم", adminHtml, StringComparison.Ordinal);
        Assert.Contains("طلبات الاعتماد", adminHtml, StringComparison.Ordinal);
        Assert.Contains("التقارير المالية", adminHtml, StringComparison.Ordinal);
        Assert.Contains("سجل التدقيق", adminHtml, StringComparison.Ordinal);
        Assert.Contains("طلبي الشخصي", adminHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("الانتقال إلى طلبي الشخصي", adminHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("قريباً", adminHtml, StringComparison.Ordinal);

        // Admin retains access to Employee portal with switch link back to Admin
        var adminInEmployeeHtml = await RenderLayoutAsync<EmployeeLayout>(adminUser, "https://localhost:7076/employee/today");
        Assert.Contains("mf-emp-shell", adminInEmployeeHtml, StringComparison.Ordinal);
        Assert.Contains("mf-bottom-nav", adminInEmployeeHtml, StringComparison.Ordinal);
        Assert.Contains("بوابة الإدارة", adminInEmployeeHtml, StringComparison.Ordinal);

        // Employee renders compact EmployeeLayout without Admin switch
        var employeeUser = CreateUser("موظف مسند", ["Employee"]);
        var employeeHtml = await RenderLayoutAsync<EmployeeLayout>(employeeUser, "https://localhost:7076/employee/today");
        Assert.Contains("mf-emp-shell", employeeHtml, StringComparison.Ordinal);
        Assert.Contains("mf-bottom-nav", employeeHtml, StringComparison.Ordinal);
        Assert.Contains("الرئيسية", employeeHtml, StringComparison.Ordinal);
        Assert.Contains("قائمة الطعام", employeeHtml, StringComparison.Ordinal);
        Assert.Contains("طلباتي", employeeHtml, StringComparison.Ordinal);
        Assert.Contains("حسابي", employeeHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("بوابة الإدارة", employeeHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PortalRoutes_PreserveRouteAuthorizationAndAdminSwitchWithoutReauth()
    {
        var ticketStore = _webFactory.Services.GetRequiredService<IServerAuthTicketStore>();

        var adminCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser("مدير مسند", ["Admin", "Employee"]), "admin-secret-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/admin/dashboard");

        using var adminClient = CreateCookieClient();
        await adminClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(adminCode)}");

        var adminResp = await adminClient.GetAsync("/admin/dashboard");
        Assert.Equal(HttpStatusCode.OK, adminResp.StatusCode);
        Assert.DoesNotContain("admin-secret-jwt", await adminResp.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // Same cookie accesses Employee portal without reauthentication
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/employee/today")).StatusCode);

        var empCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser("موظف مسند", ["Employee"]), "emp-secret-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/employee/today");

        using var empClient = CreateCookieClient();
        await empClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(empCode)}");
        Assert.Equal(HttpStatusCode.OK, (await empClient.GetAsync("/employee/today")).StatusCode);

        var deniedResp = await empClient.GetAsync("/admin/dashboard");
        Assert.Equal(HttpStatusCode.Redirect, deniedResp.StatusCode);
        Assert.Contains("/auth/access-denied", deniedResp.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string> RenderLayoutAsync<TLayout>(CurrentUserDto user, string currentUri)
        where TLayout : LayoutComponentBase
    {
        using var scope = _webFactory.Services.CreateScope();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(PortalPolicies.Configure);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<NavigationManager>(new TestNavigationManager(currentUri));
        services.AddSingleton<IErrorBoundaryLogger, NoopErrorBoundaryLogger>();

        var session = new CircuitAuthSessionAccessor();
        session.SetSession(new LoginResponseDto("test-token", DateTimeOffset.UtcNow.AddMinutes(30), false, user));
        services.AddSingleton<IAuthSessionAccessor>(session);
        services.AddScoped<AuthenticationStateProvider, CircuitAuthenticationStateProvider>();
        services.AddScoped<IAuthWorkflowService>(_ => scope.ServiceProvider.GetRequiredService<IAuthWorkflowService>());

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        return await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingAuthenticationState.ChildContent)] = (RenderFragment)(builder =>
                {
                    builder.OpenComponent<TLayout>(0);
                    builder.AddAttribute(1, nameof(LayoutComponentBase.Body),
                        (RenderFragment)(body => body.AddContent(0, "محتوى البوابة")));
                    builder.CloseComponent();
                })
            });

            var output = await htmlRenderer.RenderComponentAsync<CascadingAuthenticationState>(parameters);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });
    }

    private HttpClient CreateCookieClient() =>
        _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    private static CurrentUserDto CreateUser(string fullName, IReadOnlyList<string> roles) =>
        new(
            Guid.NewGuid(),
            "testuser",
            fullName,
            "777000111",
            null,
            Gender.Male,
            roles,
            true,
            false);

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager(string uri)
        {
            Initialize("https://localhost:7076/", uri);
        }

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }

    private sealed class NoopErrorBoundaryLogger : IErrorBoundaryLogger
    {
        public ValueTask LogErrorAsync(Exception exception) => ValueTask.CompletedTask;
    }
}
