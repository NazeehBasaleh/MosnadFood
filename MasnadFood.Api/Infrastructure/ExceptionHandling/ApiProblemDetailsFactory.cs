using System.Diagnostics;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Contracts.Common;

namespace MasnadFood.Api.Infrastructure.ExceptionHandling;

public static class ApiProblemDetailsFactory
{
    public static ApiProblemDetails Create(
        HttpContext httpContext,
        int statusCode,
        string errorCode,
        string title,
        string? detail = null,
        IDictionary<string, string[]>? errors = null,
        object? details = null)
    {
        var traceId = Activity.Current?.Id ?? httpContext.TraceIdentifier;
        var instance = httpContext.Request.Path.HasValue ? httpContext.Request.Path.Value : null;

        return new ApiProblemDetails(
            Type: $"https://httpstatuses.com/{statusCode}",
            Title: title,
            Status: statusCode,
            Detail: detail,
            Instance: instance,
            ErrorCode: errorCode,
            TraceId: traceId,
            Errors: errors,
            Details: details);
    }

    public static (string Title, string ErrorCode, string Detail) MapStatusCodeDefaults(int statusCode) =>
        statusCode switch
        {
            StatusCodes.Status400BadRequest => ("Bad request", ApiErrorCodes.ValidationError, "The request could not be processed."),
            StatusCodes.Status401Unauthorized => ("Unauthorized", ApiErrorCodes.AuthUnauthorized, "Authentication is required."),
            StatusCodes.Status403Forbidden => ("Forbidden", ApiErrorCodes.AuthForbiddenRole, "You do not have permission to access this resource."),
            StatusCodes.Status404NotFound => ("Resource not found", ApiErrorCodes.ResourceNotFound, "The requested endpoint or resource was not found."),
            StatusCodes.Status405MethodNotAllowed => ("Method not allowed", ApiErrorCodes.MethodNotAllowed, "The HTTP method is not supported for this endpoint."),
            StatusCodes.Status413PayloadTooLarge => ("Payload too large", ApiErrorCodes.RequestTooLarge, "The request payload exceeds the configured size limit."),
            StatusCodes.Status415UnsupportedMediaType => ("Unsupported media type", ApiErrorCodes.UnsupportedMediaType, "The request content type is not supported."),
            StatusCodes.Status423Locked => ("Account locked", ApiErrorCodes.AuthLockedOut, "Account is temporarily locked due to repeated failed login attempts."),
            StatusCodes.Status429TooManyRequests => ("Too many requests", ApiErrorCodes.RateLimitExceeded, "Rate limit exceeded. Please retry later."),
            StatusCodes.Status503ServiceUnavailable => ("Service unavailable", ApiErrorCodes.ServiceUnavailable, "The service is temporarily unavailable."),
            _ => ("Request error", ApiErrorCodes.InternalServerError, "An error occurred while processing the request.")
        };
}
