using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using MasnadFood.Core.Contracts.Common;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Errors;

namespace MosnadFood.Web.Services.Api;

public sealed class MosnadApiClient(
    IHttpClientFactory httpClientFactory,
    IAuthSessionAccessor authSessionAccessor,
    TimeProvider timeProvider,
    IOptions<ApiClientOptions> options,
    ILogger<MosnadApiClient> logger) : IApiClient
{
    public const string HttpClientName = "MosnadApi";

    private static readonly MediaTypeWithQualityHeaderValue PdfAcceptHeader = new("application/pdf");
    private static readonly MediaTypeWithQualityHeaderValue ProblemJsonAcceptHeader = new("application/problem+json");

    private readonly ApiClientOptions _options = options.Value;

    public Task<ApiResult<TResponse>> GetAsync<TResponse>(
        string relativeUri,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<TResponse>(
            HttpMethod.Get,
            relativeUri,
            content: null,
            requiresAuthentication,
            cancellationToken);

    public Task<ApiResult<TResponse>> PostAsync<TRequest, TResponse>(
        string relativeUri,
        TRequest payload,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var content = JsonContent.Create(payload, options: ContractJsonSerializerOptions.Default);
        return SendJsonAsync<TResponse>(
            HttpMethod.Post,
            relativeUri,
            content,
            requiresAuthentication,
            cancellationToken);
    }

    public Task<ApiResult<TResponse>> PostAsync<TResponse>(
        string relativeUri,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<TResponse>(
            HttpMethod.Post,
            relativeUri,
            content: null,
            requiresAuthentication,
            cancellationToken);

    public Task<ApiResult> PostNoContentAsync<TRequest>(
        string relativeUri,
        TRequest payload,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var content = JsonContent.Create(payload, options: ContractJsonSerializerOptions.Default);
        return SendNoContentAsync(
            HttpMethod.Post,
            relativeUri,
            content,
            requiresAuthentication,
            cancellationToken);
    }

    public Task<ApiResult> PostNoContentAsync(
        string relativeUri,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default) =>
        SendNoContentAsync(
            HttpMethod.Post,
            relativeUri,
            content: null,
            requiresAuthentication,
            cancellationToken);

    public Task<ApiResult<TResponse>> PutAsync<TRequest, TResponse>(
        string relativeUri,
        TRequest payload,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var content = JsonContent.Create(payload, options: ContractJsonSerializerOptions.Default);
        return SendJsonAsync<TResponse>(
            HttpMethod.Put,
            relativeUri,
            content,
            requiresAuthentication,
            cancellationToken);
    }

    public Task<ApiResult<TResponse>> PutMultipartAsync<TResponse>(
        string relativeUri,
        HttpContent content,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return SendJsonAsync<TResponse>(
            HttpMethod.Put,
            relativeUri,
            content,
            requiresAuthentication,
            cancellationToken);
    }

    public Task<ApiResult<TResponse>> PatchAsync<TRequest, TResponse>(
        string relativeUri,
        TRequest payload,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var content = JsonContent.Create(payload, options: ContractJsonSerializerOptions.Default);
        return SendJsonAsync<TResponse>(
            HttpMethod.Patch,
            relativeUri,
            content,
            requiresAuthentication,
            cancellationToken);
    }

    public Task<ApiResult> PatchNoContentAsync<TRequest>(
        string relativeUri,
        TRequest payload,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var content = JsonContent.Create(payload, options: ContractJsonSerializerOptions.Default);
        return SendNoContentAsync(
            HttpMethod.Patch,
            relativeUri,
            content,
            requiresAuthentication,
            cancellationToken);
    }

    public Task<ApiResult> DeleteAsync(
        string relativeUri,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default) =>
        SendNoContentAsync(
            HttpMethod.Delete,
            relativeUri,
            content: null,
            requiresAuthentication,
            cancellationToken);

    public Task<ApiResult<TResponse>> DeleteAsync<TResponse>(
        string relativeUri,
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<TResponse>(
            HttpMethod.Delete,
            relativeUri,
            content: null,
            requiresAuthentication,
            cancellationToken);

    public Task<ApiResult<BinaryFileResponse>> GetBinaryAsync(
        string relativeUri,
        string expectedContentType = "application/pdf",
        string defaultFileName = "document.pdf",
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default) =>
        SendBinaryAsync(
            HttpMethod.Get,
            relativeUri,
            content: null,
            expectedContentType,
            defaultFileName,
            requiresAuthentication,
            cancellationToken);

    public Task<ApiResult<BinaryFileResponse>> PostBinaryAsync<TRequest>(
        string relativeUri,
        TRequest? payload = default,
        string expectedContentType = "application/pdf",
        string defaultFileName = "document.pdf",
        bool requiresAuthentication = true,
        CancellationToken cancellationToken = default)
    {
        HttpContent? content = payload is null
            ? null
            : JsonContent.Create(payload, options: ContractJsonSerializerOptions.Default);

        return SendBinaryAsync(
            HttpMethod.Post,
            relativeUri,
            content,
            expectedContentType,
            defaultFileName,
            requiresAuthentication,
            cancellationToken);
    }

    private async Task<ApiResult<TResponse>> SendJsonAsync<TResponse>(
        HttpMethod method,
        string relativeUri,
        HttpContent? content,
        bool requiresAuthentication,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(method, relativeUri, content, requiresAuthentication);
        if (request is null)
        {
            return ApiResult<TResponse>.Failure(ArabicApiErrorMapper.FromStatusCode(401, ApiErrorCodeCatalog.AuthUnauthorized));
        }

        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadFailureAsync(response, timeoutCts.Token);
                return ApiResult<TResponse>.Failure(error);
            }

            if (response.Content.Headers.ContentLength == 0)
            {
                return ApiResult<TResponse>.Failure(ArabicApiErrorMapper.FromInvalidPayload());
            }

            var data = await response.Content.ReadFromJsonAsync<TResponse>(
                ContractJsonSerializerOptions.Default,
                timeoutCts.Token);

            if (data is null)
            {
                return ApiResult<TResponse>.Failure(ArabicApiErrorMapper.FromInvalidPayload());
            }

            return ApiResult<TResponse>.Success(data, (int)response.StatusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ApiResult<TResponse>.Failure(ArabicApiErrorMapper.FromCancellation());
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("API request timed out for {Method} {Uri}", method.Method, SanitizeUriForLog(relativeUri));
            return ApiResult<TResponse>.Failure(ArabicApiErrorMapper.FromTimeout());
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("API network failure for {Method} {Uri}", method.Method, SanitizeUriForLog(relativeUri));
            return ApiResult<TResponse>.Failure(ArabicApiErrorMapper.FromNetworkException(ex));
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            logger.LogWarning("Invalid JSON payload from API for {Method} {Uri}", method.Method, SanitizeUriForLog(relativeUri));
            return ApiResult<TResponse>.Failure(ArabicApiErrorMapper.FromInvalidPayload());
        }
    }

    private async Task<ApiResult> SendNoContentAsync(
        HttpMethod method,
        string relativeUri,
        HttpContent? content,
        bool requiresAuthentication,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(method, relativeUri, content, requiresAuthentication);
        if (request is null)
        {
            return ApiResult.Failure(ArabicApiErrorMapper.FromStatusCode(401, ApiErrorCodeCatalog.AuthUnauthorized));
        }

        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadFailureAsync(response, timeoutCts.Token);
                return ApiResult.Failure(error);
            }

            return ApiResult.Success((int)response.StatusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ApiResult.Failure(ArabicApiErrorMapper.FromCancellation());
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("API request timed out for {Method} {Uri}", method.Method, SanitizeUriForLog(relativeUri));
            return ApiResult.Failure(ArabicApiErrorMapper.FromTimeout());
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("API network failure for {Method} {Uri}", method.Method, SanitizeUriForLog(relativeUri));
            return ApiResult.Failure(ArabicApiErrorMapper.FromNetworkException(ex));
        }
    }

    private async Task<ApiResult<BinaryFileResponse>> SendBinaryAsync(
        HttpMethod method,
        string relativeUri,
        HttpContent? content,
        string expectedContentType,
        string defaultFileName,
        bool requiresAuthentication,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(method, relativeUri, content, requiresAuthentication);
        if (request is null)
        {
            return ApiResult<BinaryFileResponse>.Failure(
                ArabicApiErrorMapper.FromStatusCode(401, ApiErrorCodeCatalog.AuthUnauthorized));
        }

        request.Headers.Accept.Clear();
        request.Headers.Accept.Add(PdfAcceptHeader);
        request.Headers.Accept.Add(ProblemJsonAcceptHeader);

        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.PdfTimeoutSeconds));

            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                var error = await ReadFailureAsync(response, timeoutCts.Token);
                return ApiResult<BinaryFileResponse>.Failure(error);
            }

            var actualMediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.Equals(actualMediaType, expectedContentType, StringComparison.OrdinalIgnoreCase))
            {
                logger.LogWarning(
                    "Unexpected binary content type {ContentType} for {Method} {Uri}",
                    actualMediaType,
                    method.Method,
                    SanitizeUriForLog(relativeUri));
                return ApiResult<BinaryFileResponse>.Failure(ArabicApiErrorMapper.FromInvalidPayload());
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(timeoutCts.Token);
            if (bytes.Length == 0)
            {
                return ApiResult<BinaryFileResponse>.Failure(ArabicApiErrorMapper.FromInvalidPayload());
            }

            var fileName = ExtractSafeFileName(response.Content.Headers.ContentDisposition, defaultFileName);
            return ApiResult<BinaryFileResponse>.Success(
                new BinaryFileResponse(fileName, expectedContentType, bytes),
                (int)response.StatusCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ApiResult<BinaryFileResponse>.Failure(ArabicApiErrorMapper.FromCancellation());
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Binary API request timed out for {Method} {Uri}", method.Method, SanitizeUriForLog(relativeUri));
            return ApiResult<BinaryFileResponse>.Failure(ArabicApiErrorMapper.FromTimeout());
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("Binary API network failure for {Method} {Uri}", method.Method, SanitizeUriForLog(relativeUri));
            return ApiResult<BinaryFileResponse>.Failure(ArabicApiErrorMapper.FromNetworkException(ex));
        }
    }

    private HttpRequestMessage? CreateRequest(
        HttpMethod method,
        string relativeUri,
        HttpContent? content,
        bool requiresAuthentication)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativeUri);

        // Only API-relative resource paths are accepted. Never send a circuit's JWT
        // to an absolute URL, an origin-relative URL, or a path outside /api/v1/.
        var path = relativeUri.Split('?', 2)[0];
        if (!Regex.IsMatch(path, @"\A[a-zA-Z0-9][a-zA-Z0-9/_-]*\z") ||
            path.StartsWith("api/", StringComparison.OrdinalIgnoreCase) ||
            relativeUri.Contains('#') || relativeUri.Contains('\\') || relativeUri.Any(char.IsControl))
        {
            content?.Dispose();
            throw new ArgumentException("Use an API-relative resource path, for example health/live.", nameof(relativeUri));
        }

        var request = new HttpRequestMessage(method, relativeUri)
        {
            Content = content
        };

        if (requiresAuthentication)
        {
            var token = authSessionAccessor.GetValidAccessToken(timeProvider.GetUtcNow());
            if (string.IsNullOrWhiteSpace(token))
            {
                request.Dispose();
                return null;
            }

            request.Options.Set(BearerTokenHandler.AccessTokenOptionKey, token);
        }

        return request;
    }

    private async Task<ApiError> ReadFailureAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var statusCode = (int)response.StatusCode;
        // All 401 variants invalidate the local session, including unknown codes,
        // malformed bodies and failures while reading an error response.
        if (statusCode == 401)
        {
            authSessionAccessor.Clear();
        }
        string? rawBody = null;

        try
        {
            rawBody = await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return ArabicApiErrorMapper.FromStatusCode(statusCode);
        }

        if (!string.IsNullOrWhiteSpace(rawBody))
        {
            try
            {
                var problem = JsonSerializer.Deserialize<ApiProblemDetails>(
                    rawBody,
                    ContractJsonSerializerOptions.Default);

                if (problem is not null)
                {
                    return ArabicApiErrorMapper.FromProblemDetails(problem, statusCode);
                }
            }
            catch (JsonException)
            {
                logger.LogWarning(
                    "Non-RFC9457 error response received for HTTP status {StatusCode}",
                    statusCode);
            }
        }

        if (statusCode == 401)
        {
            authSessionAccessor.Clear();
        }

        return ArabicApiErrorMapper.FromStatusCode(statusCode);
    }

    private static string ExtractSafeFileName(
        ContentDispositionHeaderValue? contentDisposition,
        string fallbackFileName)
    {
        var raw = contentDisposition?.FileNameStar ?? contentDisposition?.FileName;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallbackFileName;
        }

        var trimmed = Path.GetFileName(raw.Trim().Trim('"'));
        return string.IsNullOrWhiteSpace(trimmed) ? fallbackFileName : trimmed;
    }

    private static string SanitizeUriForLog(string relativeUri)
    {
        var queryIndex = relativeUri.IndexOf('?', StringComparison.Ordinal);
        return queryIndex >= 0 ? relativeUri[..queryIndex] : relativeUri;
    }
}
