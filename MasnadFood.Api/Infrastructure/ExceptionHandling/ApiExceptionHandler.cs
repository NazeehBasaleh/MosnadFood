using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Contracts.Common;

namespace MasnadFood.Api.Infrastructure.ExceptionHandling;

/// <summary>
/// Centralized exception handler converting known application, concurrency, cancellation,
/// bad-request, and unexpected failures into safe <see cref="Core.Contracts.Common.ApiProblemDetails"/> payloads.
/// Never exposes stack traces, SQL exceptions, or connection strings.
/// </summary>
public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogDebug(
                "HTTP {Method} {Path} was cancelled by client. TraceId={TraceId}",
                httpContext.Request.Method,
                httpContext.Request.Path.Value,
                httpContext.TraceIdentifier);

            httpContext.Response.StatusCode = 499;
            return true;
        }

        if (exception is BadHttpRequestException badRequest)
        {
            var mapped = ApiProblemDetailsFactory.MapStatusCodeDefaults(badRequest.StatusCode);
            var badProblem = ApiProblemDetailsFactory.Create(
                httpContext,
                badRequest.StatusCode,
                mapped.ErrorCode,
                mapped.Title,
                mapped.Detail);

            httpContext.Response.StatusCode = badRequest.StatusCode;
            httpContext.Response.ContentType = "application/problem+json";
            await httpContext.Response.WriteAsJsonAsync(badProblem, ContractJsonSerializerOptions.Default, cancellationToken);
            return true;
        }

        if (exception is AppException appEx)
        {
            logger.LogWarning(
                "Handled application error {ErrorCode} ({StatusCode}) on {Method} {Path}. TraceId={TraceId}",
                appEx.ErrorCode,
                appEx.StatusCode,
                httpContext.Request.Method,
                httpContext.Request.Path.Value,
                httpContext.TraceIdentifier);

            var problem = ApiProblemDetailsFactory.Create(
                httpContext,
                appEx.StatusCode,
                appEx.ErrorCode,
                appEx.Title,
                appEx.Message,
                appEx.Errors,
                appEx.Details);

            httpContext.Response.StatusCode = appEx.StatusCode;
            httpContext.Response.ContentType = "application/problem+json";
            await httpContext.Response.WriteAsJsonAsync(problem, ContractJsonSerializerOptions.Default, cancellationToken);
            return true;
        }

        if (exception is DbUpdateConcurrencyException)
        {
            logger.LogWarning(
                "Database concurrency conflict on {Method} {Path}. TraceId={TraceId}",
                httpContext.Request.Method,
                httpContext.Request.Path.Value,
                httpContext.TraceIdentifier);

            var concurrencyProblem = ApiProblemDetailsFactory.Create(
                httpContext,
                StatusCodes.Status409Conflict,
                ApiErrorCodes.ConcurrencyConflict,
                "Concurrency conflict",
                "The record was modified by another operation. Please reload and retry.");

            httpContext.Response.StatusCode = StatusCodes.Status409Conflict;
            httpContext.Response.ContentType = "application/problem+json";
            await httpContext.Response.WriteAsJsonAsync(concurrencyProblem, ContractJsonSerializerOptions.Default, cancellationToken);
            return true;
        }

        logger.LogError(
            exception,
            "Unhandled {ExceptionCategory} during {Method} {Path}. TraceId={TraceId}",
            exception.GetType().Name,
            httpContext.Request.Method,
            httpContext.Request.Path.Value,
            httpContext.TraceIdentifier);

        var serverError = ApiProblemDetailsFactory.Create(
            httpContext,
            StatusCodes.Status500InternalServerError,
            ApiErrorCodes.InternalServerError,
            "Internal server error",
            "An unexpected error occurred while processing the request.");

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        httpContext.Response.ContentType = "application/problem+json";
        await httpContext.Response.WriteAsJsonAsync(serverError, ContractJsonSerializerOptions.Default, cancellationToken);
        return true;
    }
}
