using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Payments;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.Pages.Administration;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Admin;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Errors;
using MosnadFood.Web.Services.Navigation;

namespace MosnadFood.WebTests;

public sealed class CashCollectionsTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _webFactory;

    public CashCollectionsTests(WebApplicationFactory<Program> webFactory)
    {
        _webFactory = webFactory;
    }

    [Fact]
    public void CollectionModels_PreserveOperationIdAcrossRetriesAndValidateReversalReason()
    {
        var tracker = new IdempotentOperationTracker();
        var item = CreateCollectionItem(orderId: 50, canCollect: true, canReverse: false);

        var collectModel = CollectExcessFormModel.FromItem(item, "YER");
        collectModel.Note = "تحصيل نقدي";
        var req1 = collectModel.BuildIdempotentRequest(tracker);
        var req2 = collectModel.BuildIdempotentRequest(tracker);

        Assert.Equal(req1.OperationId, req2.OperationId);
        Assert.Equal(2, req1.ExpectedOrderRevision);
        Assert.Equal("AAAAAAAAF9E=", req1.OrderRowVersion);

        var paidItem = CreateCollectionItem(orderId: 51, canCollect: false, canReverse: true, activePaymentId: 90);
        var reverseModel = ReversePaymentFormModel.FromItem(paidItem, "YER");
        reverseModel.Reason = "   ";
        Assert.False(Validator.TryValidateObject(reverseModel, new ValidationContext(reverseModel), [], true));

        reverseModel.Reason = "خطأ في إدخال التحصيل";
        Assert.True(Validator.TryValidateObject(reverseModel, new ValidationContext(reverseModel), [], true));
        var revReq1 = reverseModel.BuildIdempotentRequest(tracker);
        var revReq2 = reverseModel.BuildIdempotentRequest(tracker);
        Assert.Equal(revReq1.OperationId, revReq2.OperationId);
    }

    [Fact]
    public async Task CashCollectionsApiClient_CoversAllFourEndpointsAndDomainRestrictions()
    {
        var colDto = CreateCollectionsDto(DailySessionStatus.Closed, orderingWindowEnded: true, canCollect: true, canReverse: false);
        var txSummary = new OrderPaymentSummaryDto(
            90, Guid.NewGuid(), 2, 1500m, PaymentTransactionType.Collection, null,
            Guid.NewGuid(), "مدير مسند", DateTimeOffset.UtcNow, "تحصيل", false, true);
        var opResult = new OrderPaymentOperationResultDto(
            txSummary, 50, 2, ExcessPaymentStatus.Paid, 5000m, 1500m, 1500m, 0m,
            DateTimeOffset.UtcNow, false, true, false);
        var ledgerItem = new OrderPaymentLedgerItemDto(
            90, Guid.NewGuid(), 10, new DateOnly(2026, 12, 6), 50, 2,
            Guid.NewGuid(), "سالم علي", 1500m, PaymentTransactionType.Collection,
            null, false, Guid.NewGuid(), "مدير مسند", DateTimeOffset.UtcNow, "تحصيل");
        var calls = new List<string>();

        var handler = new StubHttpMessageHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            calls.Add($"{request.Method}:{path}");

            if (path.EndsWith("/daily-sessions/10/collections", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, colDto);
            if (path.EndsWith("/orders/50/collection", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, opResult);
            if (path.EndsWith("/order-payments/90/reverse", StringComparison.Ordinal))
                return ProblemResponse(422, ApiErrorCodeCatalog.ReversalBlockedAfterCompletion);
            if (path.EndsWith("/order-payments", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, PagedResponseDto<OrderPaymentLedgerItemDto>.Create([ledgerItem], 1, 20, 1));

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var client = CreateCollectionsClient(handler);

        Assert.True((await client.GetSessionCollectionsAsync(10, new DailySessionCollectionsQueryDto(ExcessPaymentStatus.Unpaid))).IsSuccess);
        Assert.Equal(ExcessPaymentStatus.Paid, (await client.CollectOrderExcessAsync(50, new CollectOrderExcessRequestDto(Guid.NewGuid(), 2, "AAAAAAAAF9E=", null))).Value!.CurrentPaymentStatus);

        var revBlocked = await client.ReverseOrderPaymentAsync(90, new ReverseOrderPaymentRequestDto(Guid.NewGuid(), "تصحيح"));
        Assert.True(revBlocked.IsFailure);
        Assert.Equal(ApiErrorCodeCatalog.ReversalBlockedAfterCompletion, revBlocked.Error!.ErrorCode);

        Assert.Single((await client.GetLedgerHistoryAsync(new OrderPaymentsQueryDto(TransactionType: PaymentTransactionType.Collection))).Value!.Items);
        Assert.Equal(4, calls.Count);
    }

    [Fact]
    public async Task CollectionsPage_EnforcesWindowAndCompletionRulesAndAdminAuth()
    {
        var navItem = PortalNavigationRegistry.AdminGroups
            .SelectMany(g => g.Items)
            .Single(i => i.Key == "admin-collections");
        Assert.True(navItem.IsImplemented);

        // Open window disables collection
        var openWindowHtml = await RenderCollectionsAsync(
            CreateCollectionsDto(DailySessionStatus.Open, orderingWindowEnded: false, canCollect: false, canReverse: false));
        Assert.Contains("التحصيل متاح بعد إغلاق الطلبات فقط", openWindowHtml, StringComparison.Ordinal);

        // Completed session blocks reversal
        var completedHtml = await RenderCollectionsAsync(
            CreateCollectionsDto(DailySessionStatus.Completed, orderingWindowEnded: true, canCollect: false, canReverse: false));
        Assert.Contains("جلسة مكتملة ومقفلة", completedHtml, StringComparison.Ordinal);

        // Route auth
        var ticketStore = _webFactory.Services.GetRequiredService<IServerAuthTicketStore>();

        using var adminClient = CreateCookieClient();
        var adminCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser([RoleNames.Admin]), "admin-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/admin/collections");
        await adminClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(adminCode)}");
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/admin/collections")).StatusCode);

        using var empClient = CreateCookieClient();
        var empCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser([RoleNames.Employee]), "emp-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/employee");
        await empClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(empCode)}");
        var denied = await empClient.GetAsync("/admin/collections");
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
        Assert.Contains("/auth/access-denied", denied.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> RenderCollectionsAsync(DailySessionCollectionsDto collectionsDto)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IdempotentOperationTracker>();
        services.AddSingleton<IAdminDailyOrdersApiClient>(new FakeOrdersClient(collectionsDto.SessionStatus));
        services.AddSingleton<ICashCollectionsApiClient>(new FakeCollectionsClient(collectionsDto));

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        return await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await htmlRenderer.RenderComponentAsync<Collections>(ParameterView.Empty);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });
    }

    private HttpClient CreateCookieClient() =>
        _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    private static CashCollectionsApiClient CreateCollectionsClient(StubHttpMessageHandler handler)
    {
        var session = new CircuitAuthSessionAccessor();
        session.SetSession(new LoginResponseDto("admin-jwt", DateTimeOffset.UtcNow.AddMinutes(30), false, CreateUser([RoleNames.Admin])));

        var httpClient = new HttpClient(new BearerTokenHandler { InnerHandler = handler })
        {
            BaseAddress = new Uri("https://api.example.test/api/v1/")
        };

        var apiClient = new MosnadApiClient(
            new SingleFactory(httpClient),
            session,
            TimeProvider.System,
            Options.Create(new ApiClientOptions
            {
                BaseUrl = "https://api.example.test/api/v1",
                TimeoutSeconds = 30,
                PdfTimeoutSeconds = 90
            }),
            NullLogger<MosnadApiClient>.Instance);

        return new CashCollectionsApiClient(apiClient);
    }

    private static CurrentUserDto CreateUser(IReadOnlyList<string> roles) =>
        new(Guid.NewGuid(), "admin", "مسؤول مسند", "777000111", null, Gender.Male, roles, true, false);

    private static DailySessionCollectionItemDto CreateCollectionItem(
        int orderId, bool canCollect, bool canReverse, int? activePaymentId = null) =>
        new(orderId, 2, Guid.NewGuid(), "سالم علي", 6500m, 5000m, 1500m,
            canReverse ? ExcessPaymentStatus.Paid : ExcessPaymentStatus.Unpaid,
            canReverse ? 1500m : 0m, canReverse ? 0m : 1500m,
            canReverse ? DateTimeOffset.UtcNow : null, activePaymentId, canCollect, canReverse, "AAAAAAAAF9E=");

    private static DailySessionCollectionsDto CreateCollectionsDto(
        DailySessionStatus status, bool orderingWindowEnded, bool canCollect, bool canReverse) =>
        new(10, new DateOnly(2026, 12, 6), status, orderingWindowEnded,
            6500m, 5000m, 1500m, canReverse ? 1500m : 0m, canReverse ? 0m : 1500m,
            canReverse ? 0 : 1, "YER",
            PagedResponseDto<DailySessionCollectionItemDto>.Create(
                [CreateCollectionItem(50, canCollect, canReverse, canReverse ? 90 : null)], 1, 20, 1));

    private static HttpResponseMessage JsonResponse<T>(HttpStatusCode status, T value) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(value, ContractJsonSerializerOptions.Default),
                Encoding.UTF8,
                "application/json")
        };

    private static HttpResponseMessage ProblemResponse(int statusCode, string errorCode)
    {
        var problem = new ApiProblemDetails(
            $"https://mosnadfood.local/errors/{errorCode.ToLowerInvariant()}",
            "Error", statusCode, null, "/api/v1/order-payments", errorCode, "trace-pay");

        return new HttpResponseMessage((HttpStatusCode)statusCode)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(problem, ContractJsonSerializerOptions.Default),
                Encoding.UTF8,
                "application/problem+json")
        };
    }

    private sealed class FakeOrdersClient(DailySessionStatus status) : IAdminDailyOrdersApiClient
    {
        public Task<ApiResult<CurrentDailySessionDto>> GetCurrentSessionAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<ApiResult<PagedResponseDto<DailySessionSummaryDto>>> GetSessionsAsync(DailySessionsQueryDto query, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<PagedResponseDto<DailySessionSummaryDto>>.Success(
                PagedResponseDto<DailySessionSummaryDto>.Create([
                    new DailySessionSummaryDto(10, new DateOnly(2026, 12, 6), status, "مطعم الشرق",
                        5000m, 2000m, new TimeOnly(8, 30), new TimeOnly(10, 50), null, 5, 4, 0, 6500m, 1500m, 0m, 1500m, "AAAAAAAAF9E=")
                ], 1, 20, 1)));

        public Task<ApiResult<DailySessionDetailDto>> GetSessionByIdAsync(int dailySessionId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<PagedResponseDto<OrderSummaryDto>>> GetOrdersAsync(AdminOrdersQueryDto query, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<OrderDetailDto>> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class FakeCollectionsClient(DailySessionCollectionsDto dto) : ICashCollectionsApiClient
    {
        public Task<ApiResult<DailySessionCollectionsDto>> GetSessionCollectionsAsync(int dailySessionId, DailySessionCollectionsQueryDto query, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<DailySessionCollectionsDto>.Success(dto));

        public Task<ApiResult<OrderPaymentOperationResultDto>> CollectOrderExcessAsync(int orderId, CollectOrderExcessRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<OrderPaymentOperationResultDto>> ReverseOrderPaymentAsync(int paymentId, ReverseOrderPaymentRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<PagedResponseDto<OrderPaymentLedgerItemDto>>> GetLedgerHistoryAsync(OrderPaymentsQueryDto query, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<PagedResponseDto<OrderPaymentLedgerItemDto>>.Success(
                PagedResponseDto<OrderPaymentLedgerItemDto>.Create([], 1, 20, 0)));
    }

    private sealed class SingleFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request, cancellationToken));
    }
}
