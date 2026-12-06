using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.ExceptionHandling;
using MasnadFood.Core.Contracts.Common;

namespace MasnadFood.Api.Infrastructure.Security.Authorization;

/// <summary>
/// Translates authorization rejections (<c>Forbid</c>) into standardized RFC 9457
/// <see cref="ApiProblemDetails"/> payloads with accurate security error codes.
/// </summary>
public sealed class ApiAuthorizationMiddlewareResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _defaultHandler = new();

    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden && !context.Response.HasStarted)
        {
            var failureReason = authorizeResult.AuthorizationFailure?.FailureReasons
                .OfType<PolicyAuthorizationFailureReason>()
                .FirstOrDefault();

            var errorCode = failureReason?.ErrorCode ?? ApiErrorCodes.AuthForbiddenRole;
            var detail = failureReason?.Message ?? "You do not have permission to access this resource.";

            var problem = ApiProblemDetailsFactory.Create(
                context,
                StatusCodes.Status403Forbidden,
                errorCode,
                "Forbidden",
                detail);

            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.ContentType = "application/problem+json";
            await context.Response.WriteAsJsonAsync(
                problem,
                ContractJsonSerializerOptions.Default,
                context.RequestAborted);
            return;
        }

        await _defaultHandler.HandleAsync(next, context, policy, authorizeResult);
    }
}
