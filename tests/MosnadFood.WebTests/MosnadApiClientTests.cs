using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Errors;

namespace MosnadFood.WebTests;

public sealed class MosnadApiClientTests
{
    [Fact]
    public async Task PostAsync_NeverAutoRetriesAndUsesContractJsonSerializerOptions()
    {
        var attempts = 0;
        string? capturedBody = null;
        string? capturedAuth = null;

        var handler = new StubHttpMessageHandler(async (request, _) =>
        {
            attempts++;
            capturedAuth = request.Headers.Authorization?.ToString();
            capturedBody = await request.Content!.ReadAsStringAsync();

            var problem = new ApiProblemDetails(
                "https://mosnadfood.local/errors/service-unavailable",
                "Service unavailable",
                503,
                "Transient failure",
                "/api/v1/orders/my-today/submit",
                ApiErrorCodeCatalog.ServiceUnavailable,
                "trace-abc");

            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(problem, ContractJsonSerializerOptions.Default),
                    Encoding.UTF8,
                    "application/problem+json")
            };
        });

        var session = new CircuitAuthSessionAccessor();
        session.SetSession(CreateLoginResponse("valid-jwt-token"));

        var client = CreateClient(handler, session);
        var payload = new SubmitMyTodayOrderRequestDto("AAAAAAAAF9E=");

        var result = await client.PostAsync<SubmitMyTodayOrderRequestDto, OrderDetailDto>(
            "orders/my-today/submit",
            payload,
            requiresAuthentication: true);

        Assert.Equal(1, attempts);
        Assert.Equal("Bearer valid-jwt-token", capturedAuth);
        Assert.Contains("\"rowVersion\":\"AAAAAAAAF9E=\"", capturedBody);
        Assert.True(result.IsFailure);
        Assert.Equal(503, result.StatusCode);
        Assert.Equal(ApiErrorCodeCatalog.ServiceUnavailable, result.Error!.ErrorCode);
    }

    [Fact]
    public async Task PostAsync_WhenApiReturns401ExpiredToken_ClearsCircuitSession()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var problem = new ApiProblemDetails(
                "https://mosnadfood.local/errors/auth-token-expired",
                "Token expired",
                401,
                "Expired",
                "/api/v1/orders/my-today",
                ApiErrorCodeCatalog.AuthTokenExpired,
                "trace-401");

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(problem, ContractJsonSerializerOptions.Default),
                    Encoding.UTF8,
                    "application/problem+json")
            });
        });

        var session = new CircuitAuthSessionAccessor();
        session.SetSession(CreateLoginResponse("soon-rejected-token"));

        var client = CreateClient(handler, session);
        var result = await client.GetAsync<OrderDetailDto>("orders/my-today");

        Assert.True(result.IsFailure);
        Assert.Equal(ApiErrorCodeCatalog.AuthTokenExpired, result.Error!.ErrorCode);
        Assert.False(session.Current.IsAuthenticated);
    }

    [Fact]
    public async Task PostBinaryAsync_ValidatesPdfContentTypeAndExtractsSafeFileName()
    {
        var pdfBytes = "%PDF-1.7\n%MosnadFoodTest\n%%EOF"u8.ToArray();
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(pdfBytes)
            };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
            response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
            {
                FileNameStar = "../evil-path/restaurant-2026-12-06.pdf"
            };
            return Task.FromResult(response);
        });

        var session = new CircuitAuthSessionAccessor();
        session.SetSession(CreateLoginResponse("admin-jwt"));
        var client = CreateClient(handler, session);

        var result = await client.PostBinaryAsync<object>(
            "daily-sessions/10/export",
            defaultFileName: "fallback.pdf");

        Assert.True(result.IsSuccess);
        Assert.Equal("restaurant-2026-12-06.pdf", result.Value!.FileName);
        Assert.Equal("application/pdf", result.Value.ContentType);
        Assert.Equal(pdfBytes, result.Value.Content);
    }

    [Fact]
    public void IdempotentOperationTracker_ReusesOperationIdAcrossRetriesAndMintsNewAfterCompletion()
    {
        var tracker = new IdempotentOperationTracker();

        var firstAttempt = tracker.BuildCollectRequest(42, 2, "AAAAAAAAF9E=", "تحصيل نقدي");
        var retryAttempt = tracker.BuildCollectRequest(42, 2, "AAAAAAAAF9E=", "تحصيل نقدي");

        Assert.NotEqual(Guid.Empty, firstAttempt.OperationId);
        Assert.Equal(firstAttempt.OperationId, retryAttempt.OperationId);

        tracker.CompleteCollect(42, 2);

        var afterCompletion = tracker.BuildCollectRequest(42, 2, "AAAAAAAAF9E=", "تحصيل جديد");
        Assert.NotEqual(firstAttempt.OperationId, afterCompletion.OperationId);
    }

    [Fact]
    public async Task AsyncSubmitGuard_PreventsConcurrentReentry()
    {
        var guard = new AsyncSubmitGuard();
        var tcs = new TaskCompletionSource();
        var executions = 0;

        var firstTask = guard.TryExecuteAsync(async () =>
        {
            Interlocked.Increment(ref executions);
            await tcs.Task;
        });

        var duplicateAccepted = await guard.TryExecuteAsync(() =>
        {
            Interlocked.Increment(ref executions);
            return Task.CompletedTask;
        });

        Assert.False(duplicateAccepted);
        tcs.SetResult();
        var firstAccepted = await firstTask;

        Assert.True(firstAccepted);
        Assert.Equal(1, executions);
    }

    [Fact]
    public void QueryStringBuilder_FormatsDateOnlyUtcDateTimeOffsetAndEnumsDeterministically()
    {
        var url = new QueryStringBuilder()
            .Add("fromDate", new DateOnly(2026, 12, 6))
            .Add("fromUtc", new DateTimeOffset(2026, 12, 6, 7, 30, 0, TimeSpan.FromHours(3)))
            .AddEnum<OrderStatus>("status", OrderStatus.Confirmed)
            .Add("page", 1)
            .Add("search", "   ")
            .BuildUrl("orders");

        Assert.Equal(
            "orders?fromDate=2026-12-06&fromUtc=2026-12-06T04%3A30%3A00.0000000%2B00%3A00&status=Confirmed&page=1",
            url);
    }

    [Fact]
    public async Task GetAsync_MapsNetworkFailureTimeoutCancellationAndInvalidPayloadCleanly()
    {
        var session = new CircuitAuthSessionAccessor();
        session.SetSession(CreateLoginResponse("valid-jwt-token"));

        var networkClient = CreateClient(
            new StubHttpMessageHandler((_, _) => throw new HttpRequestException("Socket closed")),
            session);
        var networkResult = await networkClient.GetAsync<HealthStatusDto>("health/live", requiresAuthentication: false);
        Assert.True(networkResult.IsFailure);
        Assert.Equal(ApiErrorCategory.NetworkFailure, networkResult.Error!.Category);
        Assert.Equal(ApiErrorCodeCatalog.ClientNetworkError, networkResult.Error.ErrorCode);

        using var userCts = new CancellationTokenSource();
        userCts.Cancel();
        var cancelledClient = CreateClient(
            new StubHttpMessageHandler((_, ct) => Task.FromCanceled<HttpResponseMessage>(ct)),
            session);
        var cancelledResult = await cancelledClient.GetAsync<HealthStatusDto>("health/live", requiresAuthentication: false, userCts.Token);
        Assert.True(cancelledResult.IsFailure);
        Assert.Equal(ApiErrorCategory.Cancelled, cancelledResult.Error!.Category);

        var timeoutClient = CreateClient(
            new StubHttpMessageHandler((_, _) => Task.FromException<HttpResponseMessage>(new TaskCanceledException("Simulated timeout"))),
            session);
        var timeoutResult = await timeoutClient.GetAsync<HealthStatusDto>("health/live", requiresAuthentication: false);
        Assert.True(timeoutResult.IsFailure);
        Assert.Equal(ApiErrorCategory.Timeout, timeoutResult.Error!.Category);

        var badJsonClient = CreateClient(
            new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{ invalid-json", Encoding.UTF8, "application/json")
            })),
            session);
        var badJsonResult = await badJsonClient.GetAsync<HealthStatusDto>("health/live", requiresAuthentication: false);
        Assert.True(badJsonResult.IsFailure);
        Assert.Equal(ApiErrorCategory.InvalidPayload, badJsonResult.Error!.Category);
    }

    [Fact]
    public async Task GetAsync_RoundTripsStrictEnumsDateOnlyTimeOnlyAndDecimalViaContractSerializer()
    {
        var dto = new CurrentDailySessionDto(
            SessionOperationalStatus.Open,
            true,
            15,
            new DateOnly(2026, 12, 6),
            new DateTimeOffset(2026, 12, 6, 6, 30, 0, TimeSpan.Zero),
            DailySessionStatus.Open,
            true,
            true,
            true,
            2400,
            true,
            "مطعم الشرق",
            5000.00m,
            2000.00m,
            new TimeOnly(8, 30),
            new TimeOnly(10, 50),
            "Asia/Aden",
            "YER",
            OrderStatus.Draft,
            99);

        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(dto, ContractJsonSerializerOptions.Default),
                    Encoding.UTF8,
                    "application/json")
            }));

        var session = new CircuitAuthSessionAccessor();
        session.SetSession(CreateLoginResponse("valid-jwt-token"));
        var client = CreateClient(handler, session);

        var result = await client.GetAsync<CurrentDailySessionDto>("daily-sessions/current");

        Assert.True(result.IsSuccess);
        Assert.Equal(dto, result.Value);
    }


    [Theory]
    [InlineData("https://attacker.example/steal")]
    [InlineData("//attacker.example/steal")]
    [InlineData("/health/live")]
    [InlineData("../health/live")]
    [InlineData("orders/../../auth")]
    [InlineData("orders/%2e%2e/auth")]
    [InlineData("orders\\auth")]
    [InlineData("api/v1/health/live")]
    [InlineData("health/live#fragment")]
    public async Task Client_RejectsPathsThatCouldLeakTokenOrEscapeApiBase(string path)
    {
        var attempts = 0;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            attempts++;
            throw new InvalidOperationException("Must never send.");
        });
        var session = new CircuitAuthSessionAccessor();
        session.SetSession(CreateLoginResponse("server-only-secret"));
        await Assert.ThrowsAsync<ArgumentException>(() => CreateClient(handler, session).GetAsync<HealthStatusDto>(path));
        Assert.Equal(0, attempts);
    }

    [Fact]
    public async Task HealthClient_UsesConfiguredVersionPrefixExactlyOnceAndNoBearer()
    {
        var urls = new List<string>();
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            urls.Add(request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"status\":\"Healthy\"}", Encoding.UTF8, "application/json")
            });
        });
        var session = new CircuitAuthSessionAccessor();
        session.SetSession(CreateLoginResponse("must-not-be-sent"));
        var health = new HealthApiClient(CreateClient(handler, session));
        Assert.True((await health.GetLivenessAsync()).IsSuccess);
        Assert.True((await health.GetReadinessAsync()).IsSuccess);
        Assert.Equal(["https://api.example.test/api/v1/health/live", "https://api.example.test/api/v1/health/ready"], urls);
    }

    [Theory]
    [InlineData("{\"errorCode\":\"NEW_UNAUTHORIZED_CODE\"}")]
    [InlineData("<html>Hosting error</html>")]
    public async Task AllUnauthorizedResponses_ClearSession(string responseBody)
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent(responseBody)
        }));
        var session = new CircuitAuthSessionAccessor();
        session.SetSession(CreateLoginResponse("expired-or-revoked"));
        var result = await CreateClient(handler, session).GetAsync<HealthStatusDto>("auth/me");
        Assert.True(result.IsFailure);
        Assert.Null(session.Current.AccessToken);
    }

    [Theory]
    [InlineData("2")]
    [InlineData("\"FutureUnknownStatus\"")]
    public async Task SharedSerializer_RejectsNumericOrUnknownEnumPayload(string value)
    {
        var handler = new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(value, Encoding.UTF8, "application/json")
        }));
        var result = await CreateClient(handler, new CircuitAuthSessionAccessor()).GetAsync<OrderStatus>("orders", false);
        Assert.Equal(ApiErrorCategory.InvalidPayload, result.Error!.Category);
    }

    private static MosnadApiClient CreateClient(
        StubHttpMessageHandler innerHandler,
        IAuthSessionAccessor sessionAccessor)
    {
        var bearerHandler = new BearerTokenHandler { InnerHandler = innerHandler };
        var httpClient = new HttpClient(bearerHandler)
        {
            BaseAddress = new Uri("https://api.example.test/api/v1/")
        };

        return new MosnadApiClient(
            new SingleHttpClientFactory(httpClient),
            sessionAccessor,
            TimeProvider.System,
            Options.Create(new ApiClientOptions
            {
                BaseUrl = "https://api.example.test/api/v1/",
                TimeoutSeconds = 30,
                PdfTimeoutSeconds = 90
            }),
            NullLogger<MosnadApiClient>.Instance);
    }

    private static LoginResponseDto CreateLoginResponse(string token) =>
        new(
            token,
            DateTimeOffset.UtcNow.AddMinutes(30),
            false,
            new CurrentUserDto(
                Guid.NewGuid(),
                "admin1",
                "مدير النظام",
                "777111222",
                null,
                Gender.Male,
                ["Admin", "Employee"],
                true,
                false));

    private sealed class SingleHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }
}
