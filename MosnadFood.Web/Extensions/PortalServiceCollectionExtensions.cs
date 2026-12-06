using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Admin;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Employee;
using MosnadFood.Web.Services.Notifications;

namespace MosnadFood.Web.Extensions;

public static class PortalServiceCollectionExtensions
{
    public static IServiceCollection AddFrontendPortals(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment? environment = null)
    {
        services.AddOptions<FrontendHostOptions>()
            .Bind(configuration.GetSection(FrontendHostOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddHttpContextAccessor();
        services.TryAddSingleton<IServerAuthTicketStore, InMemoryServerAuthTicketStore>();

        var isDevelopment = environment?.IsDevelopment() == true;

        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.LoginPath = AuthRedirectResolver.LoginRoute;
                options.AccessDeniedPath = "/auth/access-denied";
                options.Cookie.Name = isDevelopment ? ".MosnadFood.Session" : "__Host-MosnadFood";
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = isDevelopment
                    ? CookieSecurePolicy.SameAsRequest
                    : CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.SlidingExpiration = false;
            });

        services.AddSingleton<IPostConfigureOptions<CookieAuthenticationOptions>, ConfigureCookieTicketStore>();

        services.AddAuthorization(PortalPolicies.Configure);
        services.AddCascadingAuthenticationState();
        services.AddScoped<AuthenticationStateProvider, CircuitAuthenticationStateProvider>();
        services.AddScoped<IAuthApiClient, AuthApiClient>();
        services.AddScoped<IAuthWorkflowService, FrontendAuthWorkflowService>();
        services.AddScoped<ISystemSettingsApiClient, SystemSettingsApiClient>();
        services.AddScoped<IEmployeesApiClient, EmployeesApiClient>();
        services.AddScoped<IFoodCategoriesApiClient, FoodCategoriesApiClient>();
        services.AddScoped<IFoodItemsApiClient, FoodItemsApiClient>();
        services.AddScoped<IEmployeeOrderingApiClient, EmployeeOrderingApiClient>();
        services.AddScoped<EmployeeCartState>();
        services.AddScoped<IAdminDailyOrdersApiClient, AdminDailyOrdersApiClient>();
        services.AddScoped<IDailySessionSettlementApiClient, DailySessionSettlementApiClient>();
        services.AddScoped<IBrowserFileDownloader, JsBrowserFileDownloader>();
        services.AddScoped<IApprovalsApiClient, ApprovalsApiClient>();
        services.AddScoped<ICashCollectionsApiClient, CashCollectionsApiClient>();
        services.AddScoped<IReportsApiClient, ReportsApiClient>();
        services.AddScoped<IAuditLogsApiClient, AuditLogsApiClient>();
        services.AddScoped<ISnackbarService, SnackbarService>();

        return services;
    }

    private sealed class ConfigureCookieTicketStore(IServerAuthTicketStore ticketStore)
        : IPostConfigureOptions<CookieAuthenticationOptions>
    {
        public void PostConfigure(string? name, CookieAuthenticationOptions options)
        {
            if (string.Equals(name, CookieAuthenticationDefaults.AuthenticationScheme, StringComparison.Ordinal))
            {
                options.SessionStore = ticketStore;
            }
        }
    }
}
