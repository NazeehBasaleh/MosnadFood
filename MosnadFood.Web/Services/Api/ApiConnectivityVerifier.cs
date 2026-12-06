using System.Text.Json;
using MasnadFood.Core.Contracts.Common;
using Microsoft.Extensions.Options;
using MosnadFood.Web.Configuration;

namespace MosnadFood.Web.Services.Api;

/// <summary>Explicit, read-only live probe using the same production client as the UI.</summary>
public static class ApiConnectivityVerifier
{
    public static async Task<int> RunAsync(IServiceProvider services, TextWriter output, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var health = scope.ServiceProvider.GetRequiredService<IHealthApiClient>();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<ApiClientOptions>>().Value;
        var live = await health.GetLivenessAsync(cancellationToken);
        var ready = await health.GetReadinessAsync(cancellationToken);
        var result = new
        {
            checkedAtUtc = services.GetRequiredService<TimeProvider>().GetUtcNow(),
            baseUrl = options.GetNormalizedBaseUri().ToString(),
            live = Describe("health/live", live),
            ready = Describe("health/ready", ready),
            initializationVerified = false
        };
        await output.WriteLineAsync(JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
        return Healthy(live) && Healthy(ready) ? 0 : 1;
    }

    private static bool Healthy(ApiResult<HealthStatusDto> result) =>
        result.IsSuccess && result.Value?.Status == "Healthy";

    private static object Describe(string path, ApiResult<HealthStatusDto> result) => new
    {
        path,
        success = Healthy(result),
        statusCode = result.StatusCode,
        healthStatus = result.Value?.Status,
        errorCode = result.Error?.ErrorCode
    };
}
