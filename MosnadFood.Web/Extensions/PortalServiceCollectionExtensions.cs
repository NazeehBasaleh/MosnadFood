using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Auth;

namespace MosnadFood.Web.Extensions;

public static class PortalServiceCollectionExtensions
{
    public static IServiceCollection AddFrontendPortals(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<FrontendHostOptions>().Bind(configuration.GetSection(FrontendHostOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        // FE-01 issues no cookies. This scheme handles direct HTTP challenges.
        // Any FE-03 reload persistence must use an opaque server session key.
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.LoginPath = "/auth/login";
            options.AccessDeniedPath = "/auth/access-denied";
            options.Cookie.Name = "__Host-MosnadFood";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.SlidingExpiration = false;
        });
        services.AddAuthorization(PortalPolicies.Configure);
        services.AddCascadingAuthenticationState();
        services.AddScoped<AuthenticationStateProvider, CircuitAuthenticationStateProvider>();
        return services;
    }
}
