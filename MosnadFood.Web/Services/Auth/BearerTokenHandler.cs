using System.Net.Http.Headers;

namespace MosnadFood.Web.Services.Auth;

/// <summary>
/// Outgoing HTTP handler that applies a circuit-provided bearer token attached via
/// <see cref="HttpRequestMessage.Options"/>. Reading the token from per-request options
/// prevents cross-circuit leakage inside <see cref="IHttpClientFactory"/> pooled handler scopes.
/// </summary>
public sealed class BearerTokenHandler : DelegatingHandler
{
    public static readonly HttpRequestOptionsKey<string?> AccessTokenOptionKey = new("Mosnad.AccessToken");

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (request.Headers.Authorization is null &&
            request.Options.TryGetValue(AccessTokenOptionKey, out var token) &&
            !string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
