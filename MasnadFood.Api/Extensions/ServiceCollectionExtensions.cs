using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.OpenApi;
using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Features.AuditLogs;
using MasnadFood.Api.Features.Auth;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Features.Employees;
using MasnadFood.Api.Features.Menu;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Features.Payments;
using MasnadFood.Api.Features.Reports;
using MasnadFood.Api.Features.SystemSettings;
using MasnadFood.Api.Infrastructure.Auditing;
using MasnadFood.Api.Infrastructure.BackgroundJobs;
using MasnadFood.Api.Infrastructure.Configuration;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.ExceptionHandling;
using MasnadFood.Api.Infrastructure.Health;
using MasnadFood.Api.Infrastructure.Media;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Api.Infrastructure.Security.Authorization;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Entities;
using MasnadFood.EF.Data;
using MasnadFood.EF.Extensions;

namespace MasnadFood.Api.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddApiFoundation(
        this IServiceCollection services,
        IConfiguration configuration,
        bool isDevelopment = false)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<ApiOptions>()
            .Bind(configuration.GetSection(ApiOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<RequestLimitsOptions>()
            .Bind(configuration.GetSection(RequestLimitsOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<ApiRateLimitingOptions>()
            .Bind(configuration.GetSection(ApiRateLimitingOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<HealthOptions>()
            .Bind(configuration.GetSection(HealthOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<DailySessionSchedulerOptions>()
            .Bind(configuration.GetSection(DailySessionSchedulerOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<IdentitySecurityOptions>()
            .Bind(configuration.GetSection(IdentitySecurityOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddPersistence(configuration, allowDevelopmentFallback: isDevelopment);

        services
            .AddIdentityCore<ApplicationUser>()
            .AddRoles<ApplicationRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddSignInManager<SignInManager<ApplicationUser>>()
            .AddDefaultTokenProviders()
            .AddPasswordValidator<ArabicPasswordValidator>();

        services.AddOptions<IdentityOptions>()
            .Configure<IOptions<IdentitySecurityOptions>>((identity, securityOpts) =>
            {
                var sec = securityOpts.Value;

                identity.Password.RequiredLength = sec.PasswordMinLength;
                identity.Password.RequiredUniqueChars = sec.RequiredUniqueChars;
                identity.Password.RequireDigit = sec.RequireDigit;
                identity.Password.RequireLowercase = sec.RequireLowercase;
                identity.Password.RequireUppercase = sec.RequireUppercase;
                identity.Password.RequireNonAlphanumeric = sec.RequireNonAlphanumeric;

                identity.Lockout.AllowedForNewUsers = true;
                identity.Lockout.MaxFailedAccessAttempts = sec.MaxFailedAccessAttempts;
                identity.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromSeconds(sec.DefaultLockoutSeconds);

                identity.User.RequireUniqueEmail = false;
            });

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddScoped<AdminActorValidator>();
        services.AddScoped<IAdminActorValidator>(sp => sp.GetRequiredService<AdminActorValidator>());
        services.AddScoped<IUserSecurityValidator>(sp => sp.GetRequiredService<AdminActorValidator>());
        services.AddSingleton<ITokenVersionFingerprintService, TokenVersionFingerprintService>();
        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        services.AddScoped<IAuditWriter, AuditWriter>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<ISameDayEligibilityService, SameDayEligibilityService>();
        services.AddScoped<IEmployeesService, EmployeesService>();
        services.AddScoped<ISystemSettingsService, SystemSettingsService>();
        services.AddScoped<IFoodCategoriesService, FoodCategoriesService>();
        services.AddScoped<IFoodItemsService, FoodItemsService>();
        services.AddOptions<ImageStorageOptions>()
            .Bind(configuration.GetSection(ImageStorageOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.AddSingleton<IImageProcessingService, SkiaImageProcessingService>();
        services.AddSingleton<IImageStorageService, LocalDiskImageStorageService>();
        services.AddScoped<IImageUrlResolver, MenuImageUrlResolver>();
        services.AddOptions<RestaurantOrderPdfOptions>()
            .Bind(configuration.GetSection(RestaurantOrderPdfOptions.SectionName));
        services.AddSingleton<IRestaurantOrderPdfRenderer, RestaurantOrderPdfRenderer>();

        services.AddScoped<IOrderingWindowEvaluator, OrderingWindowEvaluator>();
        services.AddScoped<IDailySessionFinancialProjection, DailySessionFinancialProjection>();
        services.AddScoped<IDailySessionLifecycleService, DailySessionLifecycleService>();
        services.AddScoped<IDailySessionsService, DailySessionsService>();
        services.AddScoped<IDailySessionExportService, DailySessionExportService>();
        services.AddScoped<IDailySessionCompletionService, DailySessionCompletionService>();
        services.AddScoped<IOrderQueryService, OrderQueryService>();
        services.AddScoped<IOrdersService, OrdersService>();
        services.AddScoped<IApprovalQueryService, ApprovalQueryService>();
        services.AddScoped<IApprovalsService, ApprovalsService>();
        services.AddScoped<IPaymentQueryService, PaymentQueryService>();
        services.AddScoped<IOrderPaymentsService, OrderPaymentsService>();
        services.AddScoped<IReportsService, ReportsService>();
        services.AddScoped<IAuditLogQueryService, AuditLogQueryService>();
        services.AddScoped<InitialAdminBootstrapService>();

        services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer();

        services.AddSingleton<IConfigureOptions<JwtBearerOptions>, ConfigureJwtBearerOptions>();

        services.AddScoped<IAuthorizationHandler, ActiveUserAuthorizationHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, ApiAuthorizationMiddlewareResultHandler>();

        services.AddAuthorization(options =>
        {
            var allowPasswordChangePolicy = new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new ActiveUserRequirement(requirePasswordChanged: false))
                .Build();

            var authenticatedActivePolicy = new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new ActiveUserRequirement(requirePasswordChanged: true))
                .Build();

            var activeEmployeePolicy = new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new ActiveUserRequirement(requirePasswordChanged: true, RoleNames.Employee, RoleNames.Admin))
                .Build();

            var adminOnlyPolicy = new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new ActiveUserRequirement(requirePasswordChanged: true, RoleNames.Admin))
                .Build();

            options.AddPolicy(SecurityPolicies.AllowPasswordChange, allowPasswordChangePolicy);
            options.AddPolicy(SecurityPolicies.AuthenticatedActiveUser, authenticatedActivePolicy);
            options.AddPolicy(SecurityPolicies.ActiveEmployee, activeEmployeePolicy);
            options.AddPolicy(SecurityPolicies.AdminOnly, adminOnlyPolicy);

            options.DefaultPolicy = authenticatedActivePolicy;
            options.FallbackPolicy = authenticatedActivePolicy;
        });

        services.ConfigureHttpJsonOptions(options =>
            ContractJsonSerializerOptions.Configure(options.SerializerOptions));

        services.AddControllers()
            .AddJsonOptions(options =>
                ContractJsonSerializerOptions.Configure(options.JsonSerializerOptions))
            .ConfigureApiBehaviorOptions(options =>
                options.InvalidModelStateResponseFactory = ValidationErrorResponseFactory.Create);

        services.AddProblemDetails(options =>
        {
            options.CustomizeProblemDetails = ctx =>
            {
                var status = ctx.ProblemDetails.Status ?? ctx.HttpContext.Response.StatusCode;
                var mapped = ApiProblemDetailsFactory.MapStatusCodeDefaults(status);

                ctx.ProblemDetails.Type ??= $"https://httpstatuses.com/{status}";
                ctx.ProblemDetails.Title ??= mapped.Title;
                ctx.ProblemDetails.Instance ??= ctx.HttpContext.Request.Path.Value;
                ctx.ProblemDetails.Extensions.TryAdd("errorCode", mapped.ErrorCode);
                ctx.ProblemDetails.Extensions.TryAdd("traceId", ctx.HttpContext.TraceIdentifier);
            };
        });

        services.AddExceptionHandler<ApiExceptionHandler>();

        services.AddScoped<IDatabaseReadinessChecker, SqlServerReadinessChecker>();
        services.AddSingleton<DailySessionSchedulerState>();
        services.AddHostedService<DailySessionScheduler>();
        services.AddHealthChecks()
            .AddCheck<DailySessionSchedulerHealthCheck>("daily_session_scheduler");

        services.AddOpenApi("v1", options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                var apiOpts = configuration.GetSection(ApiOptions.SectionName).Get<ApiOptions>() ?? new ApiOptions();
                document.Info.Title = apiOpts.Title;
                document.Info.Version = apiOpts.Version;

                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    In = ParameterLocation.Header,
                    Name = "Authorization",
                    Description = "JWT Bearer access token issued by POST /api/v1/auth/login or /change-password."
                };

                return Task.CompletedTask;
            });

            options.AddOperationTransformer((operation, context, _) =>
            {
                var metadata = context.Description.ActionDescriptor.EndpointMetadata;
                var allowsAnonymous = metadata.OfType<IAllowAnonymous>().Any();
                if (!allowsAnonymous)
                {
                    operation.Security ??= new List<OpenApiSecurityRequirement>();
                    operation.Security.Add(new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = new List<string>()
                    });
                }

                return Task.CompletedTask;
            });
        });

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.OnRejected = async (context, cancellationToken) =>
            {
                var response = context.HttpContext.Response;
                if (response.HasStarted)
                {
                    return;
                }

                int? retryAfterSeconds = null;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
                    response.Headers.RetryAfter = retryAfterSeconds.Value.ToString();
                }

                var problem = ApiProblemDetailsFactory.Create(
                    context.HttpContext,
                    StatusCodes.Status429TooManyRequests,
                    ApiErrorCodes.RateLimitExceeded,
                    "Too many requests",
                    "Rate limit exceeded. Please retry later.",
                    details: retryAfterSeconds.HasValue ? new { retryAfterSeconds } : null);

                response.StatusCode = StatusCodes.Status429TooManyRequests;
                response.ContentType = "application/problem+json";
                await response.WriteAsJsonAsync(problem, ContractJsonSerializerOptions.Default, cancellationToken);
            };

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
            {
                var rateLimitConfig = httpContext.RequestServices
                    .GetRequiredService<IOptions<ApiRateLimitingOptions>>().Value;

                if (!rateLimitConfig.Enabled)
                {
                    return RateLimitPartition.GetNoLimiter("disabled");
                }

                var key = ResolveAuthenticatedOrIpPartitionKey(httpContext);
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateLimitConfig.GeneralPermitLimit,
                    Window = TimeSpan.FromSeconds(rateLimitConfig.GeneralWindowSeconds),
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    QueueLimit = rateLimitConfig.GeneralQueueLimit
                });
            });

            options.AddPolicy(RateLimitPolicies.Login, httpContext =>
            {
                var rateLimitConfig = httpContext.RequestServices
                    .GetRequiredService<IOptions<ApiRateLimitingOptions>>().Value;

                if (!rateLimitConfig.Enabled)
                {
                    return RateLimitPartition.GetNoLimiter("disabled");
                }

                var key = $"login:{ResolveTrustedIpPartitionKey(httpContext)}";
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = rateLimitConfig.LoginPermitLimit,
                    Window = TimeSpan.FromSeconds(rateLimitConfig.LoginWindowSeconds),
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                    QueueLimit = rateLimitConfig.LoginQueueLimit
                });
            });
        });

        return services;
    }

    private static string ResolveAuthenticatedOrIpPartitionKey(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var userId = context.User.FindFirstValue(JwtRegisteredClaimNames.Sub)
                ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (Guid.TryParse(userId, out var parsed) && parsed != Guid.Empty)
            {
                return $"user:{parsed:D}";
            }
        }

        return $"ip:{ResolveTrustedIpPartitionKey(context)}";
    }

    private static string ResolveTrustedIpPartitionKey(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown-client";
}
