using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;

namespace MosnadFood.Web.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFrontendApiIntegration(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        services.TryAddSingleton(TimeProvider.System);

        services
            .AddOptions<ApiClientOptions>()
            .Bind(configuration.GetSection(ApiClientOptions.SectionName))
            .PostConfigure(options =>
            {
                options.BaseUrl = options.BaseUrl.Trim();

                if (!environment.IsDevelopment())
                {
                    options.IncludeDiagnosticDetailsInDevelopment = false;
                }
            })
            .ValidateDataAnnotations()
            .Validate(options => Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttps ||
                 (environment.IsDevelopment() && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)),
                "API transport requires HTTPS; HTTP is allowed only for loopback in Development.")
            .ValidateOnStart();

        services.AddScoped<IAuthSessionAccessor, CircuitAuthSessionAccessor>();
        services.AddScoped<IdempotentOperationTracker>();
        services.AddTransient<BearerTokenHandler>();

        services
            .AddHttpClient(MosnadApiClient.HttpClientName, (serviceProvider, client) =>
            {
                var apiOptions = serviceProvider.GetRequiredService<IOptions<ApiClientOptions>>().Value;
                client.BaseAddress = apiOptions.GetNormalizedBaseUri();
                client.Timeout = Timeout.InfiniteTimeSpan;
                client.DefaultRequestHeaders.Accept.Clear();
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/problem+json"));
            })
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<BearerTokenHandler>();

        services.AddScoped<IApiClient, MosnadApiClient>();
        services.AddScoped<IHealthApiClient, HealthApiClient>();

        return services;
    }
}
