using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using MasnadFood.Api.Infrastructure.Configuration;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.ExceptionHandling;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Infrastructure.Security;

/// <summary>
/// Configures JWT Bearer validation parameters, fail-closed live database account verification,
/// and standardized RFC 9457 challenge responses.
/// </summary>
public sealed class ConfigureJwtBearerOptions(
    IOptions<JwtOptions> jwtOptions,
    ITokenVersionFingerprintService fingerprintService,
    TimeProvider timeProvider,
    ILogger<ConfigureJwtBearerOptions> logger) : IConfigureNamedOptions<JwtBearerOptions>
{
    public void Configure(string? name, JwtBearerOptions options)
    {
        if (!string.Equals(name, JwtBearerDefaults.AuthenticationScheme, StringComparison.Ordinal))
        {
            return;
        }

        Configure(options);
    }

    public void Configure(JwtBearerOptions options)
    {
        var jwt = jwtOptions.Value;
        var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey));

        options.TimeProvider = timeProvider;
        options.MapInboundClaims = false;
        options.SaveToken = false;
        options.RequireHttpsMetadata = false; // Symmetric signing key is validated locally; transport HTTPS is enforced in middleware/host.

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = signingKey,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ClockSkew = TimeSpan.FromSeconds(jwt.ClockSkewSeconds),
            NameClaimType = JwtRegisteredClaimNames.Sub,
            RoleClaimType = SecurityPolicies.RoleClaimType,
            LifetimeValidator = (notBefore, expires, _, parameters) =>
            {
                if (!expires.HasValue)
                {
                    return false;
                }

                var now = timeProvider.GetUtcNow().UtcDateTime;
                var skew = parameters.ClockSkew;

                if (notBefore.HasValue && now < DateTime.SpecifyKind(notBefore.Value, DateTimeKind.Utc).Subtract(skew))
                {
                    throw new SecurityTokenNotYetValidException("The token is not yet valid.");
                }

                if (now > DateTime.SpecifyKind(expires.Value, DateTimeKind.Utc).Add(skew))
                {
                    throw new SecurityTokenExpiredException("The token has expired.");
                }

                return true;
            }
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                const int MaxBearerTokenLength = 4096;
                var authHeader = context.Request.Headers.Authorization.ToString();
                if (!string.IsNullOrEmpty(authHeader)
                    && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    var rawToken = authHeader["Bearer ".Length..].Trim();
                    if (rawToken.Length > MaxBearerTokenLength)
                    {
                        SetFailureContext(
                            context.HttpContext,
                            StatusCodes.Status401Unauthorized,
                            ApiErrorCodes.AuthUnauthorized,
                            "Unauthorized",
                            "Authentication token exceeds the maximum accepted size.");
                        context.Fail("Oversized bearer token rejected prior to cryptographic validation.");
                    }
                }

                return Task.CompletedTask;
            },

            OnAuthenticationFailed = context =>
            {
                if (context.Exception is SecurityTokenExpiredException)
                {
                    SetFailureContext(
                        context.HttpContext,
                        StatusCodes.Status401Unauthorized,
                        ApiErrorCodes.AuthTokenExpired,
                        "Token expired",
                        "The access token has expired.");
                }
                else
                {
                    SetFailureContext(
                        context.HttpContext,
                        StatusCodes.Status401Unauthorized,
                        ApiErrorCodes.AuthUnauthorized,
                        "Unauthorized",
                        "Invalid or malformed authentication token.");
                }

                return Task.CompletedTask;
            },

            OnTokenValidated = async context =>
            {
                var subRaw = context.Principal?.FindFirstValue(JwtRegisteredClaimNames.Sub);
                var jtiRaw = context.Principal?.FindFirstValue(JwtRegisteredClaimNames.Jti);
                var presentedTv = context.Principal?.FindFirstValue(SecurityPolicies.TokenVersionClaimType);

                if (!Guid.TryParse(subRaw, out var userId) || userId == Guid.Empty
                    || !Guid.TryParse(jtiRaw, out var jti) || jti == Guid.Empty
                    || string.IsNullOrWhiteSpace(presentedTv))
                {
                    SetFailureContext(
                        context.HttpContext,
                        StatusCodes.Status401Unauthorized,
                        ApiErrorCodes.AuthUnauthorized,
                        "Unauthorized",
                        "Authentication token is missing required identity or security claims.");
                    context.Fail("Missing required claims.");
                    return;
                }

                try
                {
                    var dbContext = context.HttpContext.RequestServices.GetRequiredService<ApplicationDbContext>();
                    var userState = await dbContext.Users
                        .AsNoTracking()
                        .Where(u => u.Id == userId)
                        .Select(u => new
                        {
                            u.Id,
                            u.IsActive,
                            u.MustChangePassword,
                            u.SecurityStamp,
                            Roles = (
                                from ur in dbContext.UserRoles
                                join r in dbContext.Roles on ur.RoleId equals r.Id
                                where ur.UserId == u.Id && r.Name != null
                                select r.Name!)
                                .ToList()
                        })
                        .SingleOrDefaultAsync(context.HttpContext.RequestAborted);

                    if (userState is null)
                    {
                        SetFailureContext(
                            context.HttpContext,
                            StatusCodes.Status401Unauthorized,
                            ApiErrorCodes.AuthTokenRevoked,
                            "Token revoked",
                            "Authentication token is no longer valid.");
                        context.Fail("Account no longer exists.");
                        return;
                    }

                    if (!userState.IsActive)
                    {
                        SetFailureContext(
                            context.HttpContext,
                            StatusCodes.Status403Forbidden,
                            ApiErrorCodes.AuthAccountDisabled,
                            "Account disabled",
                            "This account has been disabled.");
                        context.Fail("Account is disabled.");
                        return;
                    }

                    if (!fingerprintService.VerifyFingerprint(userState.Id, userState.SecurityStamp, presentedTv))
                    {
                        SetFailureContext(
                            context.HttpContext,
                            StatusCodes.Status401Unauthorized,
                            ApiErrorCodes.AuthTokenRevoked,
                            "Token revoked",
                            "Authentication token has been revoked.");
                        context.Fail("Token version mismatch.");
                        return;
                    }

                    // Store server-verified state for authorization handlers and CurrentUserService.
                    context.HttpContext.Items[SecurityPolicies.VerifiedIsActiveItemKey] = true;
                    context.HttpContext.Items[SecurityPolicies.VerifiedMustChangePasswordItemKey] = userState.MustChangePassword;

                    // Rebuild principal using live DB role membership rather than trusting stale JWT role claims.
                    var verifiedClaims = new List<Claim>(3 + userState.Roles.Count)
                    {
                        new(JwtRegisteredClaimNames.Sub, userState.Id.ToString("D")),
                        new(JwtRegisteredClaimNames.Jti, jti.ToString("D")),
                        new(SecurityPolicies.TokenVersionClaimType, presentedTv)
                    };

                    foreach (var role in userState.Roles.Distinct(StringComparer.Ordinal))
                    {
                        verifiedClaims.Add(new Claim(SecurityPolicies.RoleClaimType, role));
                    }

                    context.Principal = new ClaimsPrincipal(
                        new ClaimsIdentity(
                            verifiedClaims,
                            authenticationType: JwtBearerDefaults.AuthenticationScheme,
                            nameType: JwtRegisteredClaimNames.Sub,
                            roleType: SecurityPolicies.RoleClaimType));
                }
                catch (OperationCanceledException) when (context.HttpContext.RequestAborted.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogError(
                        ex,
                        "Database failure while validating bearer token for {Method} {Path}. TraceId={TraceId}",
                        context.HttpContext.Request.Method,
                        context.HttpContext.Request.Path.Value,
                        context.HttpContext.TraceIdentifier);

                    SetFailureContext(
                        context.HttpContext,
                        StatusCodes.Status503ServiceUnavailable,
                        ApiErrorCodes.ServiceUnavailable,
                        "Service unavailable",
                        "Authentication verification failed because a required service dependency is unavailable.");
                    context.Fail("Database unavailable during token validation.");
                }
            },

            OnChallenge = async context =>
            {
                context.HandleResponse();
                if (context.Response.HasStarted)
                {
                    return;
                }

                var statusCode = context.HttpContext.Items.TryGetValue(SecurityPolicies.AuthFailureStatusCodeItemKey, out var scObj)
                    && scObj is int sc
                    ? sc
                    : StatusCodes.Status401Unauthorized;

                var errorCode = context.HttpContext.Items.TryGetValue(SecurityPolicies.AuthFailureErrorCodeItemKey, out var ecObj)
                    && ecObj is string ec
                    ? ec
                    : ApiErrorCodes.AuthUnauthorized;

                var title = context.HttpContext.Items.TryGetValue(SecurityPolicies.AuthFailureTitleItemKey, out var tObj)
                    && tObj is string t
                    ? t
                    : statusCode == StatusCodes.Status403Forbidden ? "Forbidden" : "Unauthorized";

                var detail = context.HttpContext.Items.TryGetValue(SecurityPolicies.AuthFailureDetailItemKey, out var dObj)
                    && dObj is string d
                    ? d
                    : "Authentication is required to access this resource.";

                if (statusCode == StatusCodes.Status401Unauthorized)
                {
                    var challengeHeader = errorCode switch
                    {
                        ApiErrorCodes.AuthTokenExpired => "Bearer error=\"invalid_token\", error_description=\"The access token expired\"",
                        ApiErrorCodes.AuthTokenRevoked => "Bearer error=\"invalid_token\", error_description=\"The access token was revoked\"",
                        _ when context.AuthenticateFailure is not null => "Bearer error=\"invalid_token\"",
                        _ => "Bearer"
                    };

                    context.Response.Headers.WWWAuthenticate = challengeHeader;
                }

                var problem = ApiProblemDetailsFactory.Create(
                    context.HttpContext,
                    statusCode,
                    errorCode,
                    title,
                    detail);

                context.Response.StatusCode = statusCode;
                context.Response.ContentType = "application/problem+json";
                await context.Response.WriteAsJsonAsync(
                    problem,
                    ContractJsonSerializerOptions.Default,
                    context.HttpContext.RequestAborted);
            }
        };
    }

    private static void SetFailureContext(
        HttpContext httpContext,
        int statusCode,
        string errorCode,
        string title,
        string detail)
    {
        httpContext.Items[SecurityPolicies.AuthFailureStatusCodeItemKey] = statusCode;
        httpContext.Items[SecurityPolicies.AuthFailureErrorCodeItemKey] = errorCode;
        httpContext.Items[SecurityPolicies.AuthFailureTitleItemKey] = title;
        httpContext.Items[SecurityPolicies.AuthFailureDetailItemKey] = detail;
    }
}
