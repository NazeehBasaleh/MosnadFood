using Microsoft.Extensions.Options;
using MasnadFood.Api.Infrastructure.Configuration;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.ExceptionHandling;
using MasnadFood.Api.Infrastructure.Logging;
using MasnadFood.Core.Contracts.Common;

namespace MasnadFood.Api.Extensions;

public static class ApplicationBuilderExtensions
{
    public static WebApplication UseApiFoundationPipeline(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var apiOptions = app.Services.GetRequiredService<IOptions<ApiOptions>>().Value;

        // 1. Outermost centralized exception handling
        app.UseExceptionHandler();

        // 2. Trace correlation and sanitized request logging
        app.UseMiddleware<RequestCorrelationMiddleware>();

        // 3. Transport security (HSTS, HTTPS enforcement, and safe HTTPS redirection)
        if (!app.Environment.IsDevelopment() && apiOptions.EnableHstsInProduction)
        {
            app.UseHsts();
        }

        if (!app.Environment.IsDevelopment() && apiOptions.RequireHttpsForSensitiveEndpoints)
        {
            app.Use(async (context, next) =>
            {
                var isHealthProbe = context.Request.Path.StartsWithSegments("/api/v1/health", StringComparison.OrdinalIgnoreCase);
                if (!context.Request.IsHttps && !isHealthProbe)
                {
                    var problem = ApiProblemDetailsFactory.Create(
                        context,
                        StatusCodes.Status426UpgradeRequired,
                        ApiErrorCodes.AuthUnauthorized,
                        "HTTPS required",
                        "HTTPS is required for authentication and protected API endpoints.");

                    context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
                    context.Response.ContentType = "application/problem+json";
                    await context.Response.WriteAsJsonAsync(
                        problem,
                        ContractJsonSerializerOptions.Default,
                        context.RequestAborted);
                    return;
                }

                await next();
            });
        }

        if (apiOptions.EnableHttpsRedirection)
        {
            app.UseHttpsRedirection();
        }

        // 4. Baseline security response headers
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.TryAdd("X-Content-Type-Options", "nosniff");
                context.Response.Headers.TryAdd("Referrer-Policy", "no-referrer");
                return Task.CompletedTask;
            });

            await next();
        });

        // 5. Status-code normalization (e.g. 404/405 for authenticated callers)
        app.UseStatusCodePages(async statusCodeContext =>
        {
            var httpContext = statusCodeContext.HttpContext;
            var response = httpContext.Response;
            if (response.HasStarted || response.StatusCode < 400)
            {
                return;
            }

            var mapped = ApiProblemDetailsFactory.MapStatusCodeDefaults(response.StatusCode);
            var problem = ApiProblemDetailsFactory.Create(
                httpContext,
                response.StatusCode,
                mapped.ErrorCode,
                mapped.Title,
                mapped.Detail);

            response.ContentType = "application/problem+json";
            await response.WriteAsJsonAsync(problem, ContractJsonSerializerOptions.Default, httpContext.RequestAborted);
        });

        // 6. Routing
        app.UseRouting();

        // 7. Authentication (runs prior to rate limiting so user buckets use verified identity only)
        app.UseAuthentication();

        // 8. Rate limiting
        app.UseRateLimiter();

        // 9. Authorization (enforces policies and fail-closed FallbackPolicy)
        app.UseAuthorization();

        // 10. Endpoints
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi().AllowAnonymous();
        }

        app.MapControllers();

        return app;
    }
}
