using MasnadFood.Core.Contracts.Common;
using MosnadFood.Web.Services.Errors;

namespace MosnadFood.WebTests;

public sealed class ArabicErrorMapperTests
{
    [Theory]
    [InlineData(400, ApiErrorCodeCatalog.ValidationError, ApiErrorCategory.Validation, false)]
    [InlineData(401, ApiErrorCodeCatalog.AuthTokenExpired, ApiErrorCategory.Unauthorized, false)]
    [InlineData(403, ApiErrorCodeCatalog.AuthPasswordChangeRequired, ApiErrorCategory.Forbidden, false)]
    [InlineData(404, ApiErrorCodeCatalog.ResourceNotFound, ApiErrorCategory.NotFound, false)]
    [InlineData(409, ApiErrorCodeCatalog.ConcurrencyConflict, ApiErrorCategory.Conflict, false)]
    [InlineData(409, ApiErrorCodeCatalog.MenuPriceChanged, ApiErrorCategory.Conflict, false)]
    [InlineData(422, ApiErrorCodeCatalog.SessionCompletionBlockedUnpaidExcess, ApiErrorCategory.DomainRule, false)]
    [InlineData(423, ApiErrorCodeCatalog.AuthLockedOut, ApiErrorCategory.Locked, false)]
    [InlineData(429, ApiErrorCodeCatalog.RateLimitExceeded, ApiErrorCategory.RateLimited, true)]
    [InlineData(500, ApiErrorCodeCatalog.InternalServerError, ApiErrorCategory.Unexpected, false)]
    [InlineData(503, ApiErrorCodeCatalog.ServiceUnavailable, ApiErrorCategory.ServiceUnavailable, true)]
    public void FromProblemDetails_MapsKnownStatusAndErrorCodeToArabicMessage(
        int statusCode,
        string errorCode,
        ApiErrorCategory expectedCategory,
        bool expectedRetryable)
    {
        var problem = new ApiProblemDetails(
            Type: $"https://mosnadfood.local/errors/{errorCode.ToLowerInvariant()}",
            Title: "Problem title",
            Status: statusCode,
            Detail: "Raw internal detail should not replace localized Arabic UX copy.",
            Instance: "/api/v1/test",
            ErrorCode: errorCode,
            TraceId: "trace-12345",
            Errors: new Dictionary<string, string[]> { ["FullName"] = ["Name is required."] });

        var mapped = ArabicApiErrorMapper.FromProblemDetails(problem, statusCode);

        Assert.Equal(statusCode, mapped.HttpStatusCode);
        Assert.Equal(errorCode, mapped.ErrorCode);
        Assert.Equal(expectedCategory, mapped.Category);
        Assert.Equal(expectedRetryable, mapped.IsRetryable);
        Assert.Equal("trace-12345", mapped.TraceId);
        Assert.False(string.IsNullOrWhiteSpace(mapped.UserMessageAr));
        Assert.True(mapped.SafeFieldErrors.ContainsKey("FullName"));
        Assert.DoesNotContain("Raw internal detail", mapped.UserMessageAr, StringComparison.Ordinal);
    }

    [Fact]
    public void ApiErrorFlags_DistinguishReauthenticationPasswordChangeAndConflicts()
    {
        var expired = ArabicApiErrorMapper.FromProblemDetails(
            new ApiProblemDetails("t", "title", 401, null, null, ApiErrorCodeCatalog.AuthTokenExpired, "tr-1"),
            401);
        Assert.True(expired.RequiresReauthentication);
        Assert.False(expired.RequiresPasswordChange);

        var badPassword = ArabicApiErrorMapper.FromProblemDetails(
            new ApiProblemDetails("t", "title", 401, null, null, ApiErrorCodeCatalog.AuthInvalidCredentials, "tr-2"),
            401);
        Assert.False(badPassword.RequiresReauthentication);

        var pwdChange = ArabicApiErrorMapper.FromProblemDetails(
            new ApiProblemDetails("t", "title", 403, null, null, ApiErrorCodeCatalog.AuthPasswordChangeRequired, "tr-3"),
            403);
        Assert.True(pwdChange.RequiresPasswordChange);

        var menuPrice = ArabicApiErrorMapper.FromProblemDetails(
            new ApiProblemDetails("t", "title", 409, null, null, ApiErrorCodeCatalog.MenuPriceChanged, "tr-4"),
            409);
        Assert.True(menuPrice.IsMenuPriceChanged);

        var revConflict = ArabicApiErrorMapper.FromProblemDetails(
            new ApiProblemDetails("t", "title", 409, null, null, ApiErrorCodeCatalog.OrderRevisionConflict, "tr-5"),
            409);
        Assert.True(revConflict.IsConcurrencyConflict);
    }

    [Fact]
    public void TransportFailures_ProduceSafeArabicErrorsWithoutLeakingExceptionMessages()
    {
        var network = ArabicApiErrorMapper.FromNetworkException(new HttpRequestException("SQL socket internal IP 10.0.0.5"));
        Assert.Equal(ApiErrorCodeCatalog.ClientNetworkError, network.ErrorCode);
        Assert.DoesNotContain("10.0.0.5", network.UserMessageAr, StringComparison.Ordinal);
        Assert.True(network.IsRetryable);

        var timeout = ArabicApiErrorMapper.FromTimeout();
        Assert.Equal(ApiErrorCategory.Timeout, timeout.Category);
        Assert.True(timeout.IsRetryable);

        var cancelled = ArabicApiErrorMapper.FromCancellation();
        Assert.Equal(ApiErrorCategory.Cancelled, cancelled.Category);
        Assert.False(cancelled.IsRetryable);

        var invalidPayload = ArabicApiErrorMapper.FromInvalidPayload();
        Assert.Equal(ApiErrorCategory.InvalidPayload, invalidPayload.Category);
    }
}
