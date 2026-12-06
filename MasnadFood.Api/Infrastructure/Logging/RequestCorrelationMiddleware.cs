using System.Diagnostics;

namespace MasnadFood.Api.Infrastructure.Logging;

/// <summary>
/// Propagates trace correlation headers and emits safe structured HTTP request logs
/// without recording Authorization headers, credentials, bodies, or connection strings.
/// </summary>
public sealed class RequestCorrelationMiddleware(
    RequestDelegate next,
    ILogger<RequestCorrelationMiddleware> logger)
{
    private const string TraceHeaderName = "X-Trace-Id";

    public async Task InvokeAsync(HttpContext context)
    {
        var traceId = Activity.Current?.Id ?? context.TraceIdentifier;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[TraceHeaderName] = traceId;
            return Task.CompletedTask;
        });

        var startTimestamp = Stopwatch.GetTimestamp();

        try
        {
            await next(context);
        }
        finally
        {
            var elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            var safePath = context.Request.Path.HasValue ? context.Request.Path.Value : "/";

            logger.LogInformation(
                "HTTP {Method} {Path} responded {StatusCode} in {ElapsedMs:0.0} ms. TraceId={TraceId}",
                context.Request.Method,
                safePath,
                context.Response.StatusCode,
                elapsedMs,
                traceId);
        }
    }
}
