namespace MosnadFood.Web.Services.Api;

/// <summary>
/// Server-side HTTP client abstraction over <c>IHttpClientFactory</c> using
/// <c>ContractJsonSerializerOptions.Default</c> and standardized RFC 9457 error mapping.
/// Never auto-retries non-idempotent mutations.
/// </summary>
public interface IApiClient
{
    Task<ApiResult<TResponse>> GetAsync<TResponse>(
        string relativeUri,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default);

    Task<ApiResult<TResponse>> PostAsync<TRequest, TResponse>(
        string relativeUri,
        TRequest payload,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default);

    Task<ApiResult<TResponse>> PostAsync<TResponse>(
        string relativeUri,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default);

    Task<ApiResult> PostNoContentAsync<TRequest>(
        string relativeUri,
        TRequest payload,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default);

    Task<ApiResult> PostNoContentAsync(
        string relativeUri,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default);

    Task<ApiResult<TResponse>> PutAsync<TRequest, TResponse>(
        string relativeUri,
        TRequest payload,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default);

    Task<ApiResult<TResponse>> PutMultipartAsync<TResponse>(
        string relativeUri,
        HttpContent content,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default);

    Task<ApiResult<TResponse>> PatchAsync<TRequest, TResponse>(
        string relativeUri,
        TRequest payload,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default);

    Task<ApiResult> PatchNoContentAsync<TRequest>(
        string relativeUri,
        TRequest payload,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default);

    Task<ApiResult> DeleteAsync(
        string relativeUri,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default);

    Task<ApiResult<TResponse>> DeleteAsync<TResponse>(
        string relativeUri,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default);

    Task<ApiResult<BinaryFileResponse>> GetBinaryAsync(
        string relativeUri,
        string expectedContentType = "application/pdf",
        string defaultFileName = "document.pdf",
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default);

    Task<ApiResult<BinaryFileResponse>> PostBinaryAsync<TRequest>(
        string relativeUri,
        TRequest? payload = default,
        string expectedContentType = "application/pdf",
        string defaultFileName = "document.pdf",
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default);
}
