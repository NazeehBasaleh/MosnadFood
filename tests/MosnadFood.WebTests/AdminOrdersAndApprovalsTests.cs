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
using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.Pages.Administration;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Admin;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Errors;
using MosnadFood.Web.Services.Navigation;

namespace MosnadFood.WebTests;

public sealed class AdminOrdersAndApprovalsTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _webFactory;

    public AdminOrdersAndApprovalsTests(WebApplicationFactory<Program> webFactory)
    {
        _webFactory = webFactory;
    }

    [Fact]
    public void ApprovalDecisionFormModel_PreservesRevisionRowVersionAndValidatesNoteLength()
    {
        var pending = CreatePendingOrder(orderId: 25, isSelfApproval: true, DailySessionStatus.Closed);
        var model = ApprovalDecisionFormModel.FromPending(pending, isApprove: true);

        Assert.Equal(25, model.OrderId);
        Assert.Equal(pending.OrderRevision, model.OrderRevision);
        Assert.Equal(pending.RowVersion, model.RowVersion);
        Assert.True(model.IsSelfApproval);

        model.DecisionNote = new string('x', 501);
        Assert.False(Validator.TryValidateObject(model, new ValidationContext(model), [], true));

        model.DecisionNote = "  ";
        Assert.True(Validator.TryValidateObject(model, new ValidationContext(model), [], true));
        Assert.Null(model.ToRequest().DecisionNote);
    }

    [Fact]
    public async Task AdminOrdersAndApprovalsClients_CoverAllEndpointsAndRevisionConflict()
    {
        var sessionSummary = new DailySessionSummaryDto(
            10, new DateOnly(2026, 12, 6), DailySessionStatus.Closed, "مطعم الشرق",
            5000m, 2000m, new TimeOnly(8, 30), new TimeOnly(10, 50), null,
            5, 4, 1, 22000m, 2000m, 0m, 2000m, "AAAAAAAAF9E=");
        var sessionDetail = CreateSessionDetail();
        var orderSummary = CreateOrderSummary();
        var orderDetail = CreateOrderDetail();
        var pending = CreatePendingOrder(25, isSelfApproval: true, DailySessionStatus.Closed);
        var history = new OrderApprovalHistoryDto(
            1, 25, 10, new DateOnly(2026, 12, 6), 1, Guid.NewGuid(), "مدير مسند",
            Guid.NewGuid(), "مدير مسند", true, ApprovalDecision.Approved, "موافق", 6500m, 1500m, DateTimeOffset.UtcNow);
        var called = new List<string>();

        var handler = new StubHttpMessageHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            called.Add($"{request.Method}:{path}");

            if (path.EndsWith("/daily-sessions", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, PagedResponseDto<DailySessionSummaryDto>.Create([sessionSummary], 1, 20, 1));
            if (path.EndsWith("/daily-sessions/10", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, sessionDetail);
            if (path.EndsWith("/orders", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, PagedResponseDto<OrderSummaryDto>.Create([orderSummary], 1, 20, 1));
            if (path.EndsWith("/orders/25", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, orderDetail);
            if (path.EndsWith("/approvals/pending", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, PagedResponseDto<PendingApprovalOrderDto>.Create([pending], 1, 15, 1));
            if (path.EndsWith("/approvals/25/approve", StringComparison.Ordinal))
                return ProblemResponse(409, ApiErrorCodeCatalog.OrderRevisionConflict);
            if (path.EndsWith("/approvals/25/reject", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, orderDetail with { Status = OrderStatus.Rejected });
            if (path.EndsWith("/approvals/history", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, PagedResponseDto<OrderApprovalHistoryDto>.Create([history], 1, 15, 1));

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var (ordersClient, approvalsClient) = CreateClients(handler);

        Assert.True((await ordersClient.GetSessionsAsync(new DailySessionsQueryDto())).IsSuccess);
        Assert.True((await ordersClient.GetSessionByIdAsync(10)).IsSuccess);
        Assert.True((await ordersClient.GetOrdersAsync(new AdminOrdersQueryDto(DailySessionId: 10, RequiresApprovalOnly: true))).IsSuccess);
        Assert.True((await ordersClient.GetOrderByIdAsync(25)).IsSuccess);

        Assert.True((await approvalsClient.GetPendingAsync(new PendingApprovalsQueryDto(IsSelfApprovalOnly: true))).IsSuccess);
        var approveConflict = await approvalsClient.ApproveAsync(25, new OrderApprovalDecisionRequestDto(2, null, "AAAAAAAAF9E="));
        Assert.True(approveConflict.IsFailure);
        Assert.True(approveConflict.Error!.IsConcurrencyConflict);

        var rejectRes = await approvalsClient.RejectAsync(25, new OrderApprovalDecisionRequestDto(2, "تجاوز غير مبرر", "AAAAAAAAF9E="));
        Assert.True(rejectRes.IsSuccess);
        Assert.Equal(OrderStatus.Rejected, rejectRes.Value!.Status);

        Assert.True((await approvalsClient.GetHistoryAsync(new ApprovalHistoryQueryDto())).IsSuccess);
        Assert.Equal(8, called.Count);
    }

    [Fact]
    public async Task Pages_RenderSelfApprovalAfterCutoffAndEnforceAdminRouteAuth()
    {
        Assert.True(PortalNavigationRegistry.AdminGroups.SelectMany(g => g.Items).Single(i => i.Key == "admin-sessions").IsImplemented);
        Assert.True(PortalNavigationRegistry.AdminGroups.SelectMany(g => g.Items).Single(i => i.Key == "admin-approvals").IsImplemented);

        var fakeOrdersClient = new FakeDailyOrdersClient(CreateSessionDetail(), CreateOrderSummary(), CreateOrderDetail());
        var fakeApprovalsClient = new FakeApprovalsClient(CreatePendingOrder(25, isSelfApproval: true, DailySessionStatus.Closed));

        var sessionsHtml = await RenderAsync<Sessions>(fakeOrdersClient, fakeApprovalsClient);
        Assert.Contains("الجلسات والطلبات", sessionsHtml, StringComparison.Ordinal);
        Assert.Contains("مطعم الشرق", sessionsHtml, StringComparison.Ordinal);
        Assert.Contains("22,000 ر.ي", sessionsHtml, StringComparison.Ordinal);
        Assert.Contains("طلبات الموظفين", sessionsHtml, StringComparison.Ordinal);
        Assert.Contains("التصدير والتسوية", sessionsHtml, StringComparison.Ordinal);
        Assert.Contains("طلبات الموافقة", sessionsHtml, StringComparison.Ordinal);
        Assert.Contains("المبالغ المستحقة", sessionsHtml, StringComparison.Ordinal);
        Assert.Contains("mf-tabs", sessionsHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("YER", sessionsHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("mf-alert", sessionsHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("#1", sessionsHtml, StringComparison.Ordinal);

        var approvalsHtml = await RenderAsync<Approvals>(fakeOrdersClient, fakeApprovalsClient);
        Assert.Contains("موافقة ذاتية", approvalsHtml, StringComparison.Ordinal);
        Assert.Contains("جلسة مغلقة (بعد وقت الإغلاق)", approvalsHtml, StringComparison.Ordinal);
        Assert.Contains("الموافقة على الطلب", approvalsHtml, StringComparison.Ordinal);

        var ticketStore = _webFactory.Services.GetRequiredService<IServerAuthTicketStore>();

        using var adminClient = CreateCookieClient();
        var adminCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser([RoleNames.Admin]), "admin-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/admin/sessions");
        await adminClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(adminCode)}");

        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/admin/sessions")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/admin/orders")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/admin/orders/25")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/admin/approvals")).StatusCode);

        using var empClient = CreateCookieClient();
        var empCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser([RoleNames.Employee]), "emp-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/employee");
        await empClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(empCode)}");

        var denied = await empClient.GetAsync("/admin/approvals");
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
        Assert.Contains("/auth/access-denied", denied.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> RenderAsync<TComponent>(
        IAdminDailyOrdersApiClient ordersClient,
        IApprovalsApiClient approvalsClient)
        where TComponent : IComponent
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<NavigationManager>(new TestNavManager());
        services.AddSingleton(ordersClient);
        services.AddSingleton(approvalsClient);

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        return await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await htmlRenderer.RenderComponentAsync<TComponent>(ParameterView.Empty);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });
    }

    private HttpClient CreateCookieClient() =>
        _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    private static (AdminDailyOrdersApiClient Orders, ApprovalsApiClient Approvals) CreateClients(StubHttpMessageHandler handler)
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

        return (new AdminDailyOrdersApiClient(apiClient), new ApprovalsApiClient(apiClient));
    }

    private static CurrentUserDto CreateUser(IReadOnlyList<string> roles) =>
        new(Guid.NewGuid(), "admin", "مسؤول مسند", "777000111", null, Gender.Male, roles, true, false);

    private static DailySessionDetailDto CreateSessionDetail() =>
        new(10, new DateOnly(2026, 12, 6), DailySessionStatus.Closed, "مطعم الشرق",
            5000m, 2000m, new TimeOnly(8, 30), new TimeOnly(10, 50), null,
            5, 4, 1, 0, 0, 0, 1, 0, 22000m, 20000m, 2000m, 0m, 2000m,
            null, null, false, false, false,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null, null, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "AAAAAAAAF9E=");

    private static OrderSummaryDto CreateOrderSummary() =>
        new(25, 10, new DateOnly(2026, 12, 6), Guid.NewGuid(), "سالم علي",
            OrderStatus.PendingApproval, 2, 1, 6500m, 5000m, 1500m,
            ExcessPaymentStatus.Unpaid, 0m, 1500m, DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, "AAAAAAAAF9E=");

    private static OrderDetailDto CreateOrderDetail() =>
        new(25, 10, new DateOnly(2026, 12, 6), DailySessionStatus.Closed, Guid.NewGuid(), "سالم علي",
            OrderStatus.PendingApproval, 2,
            new OrderFinancialSummaryDto(6500m, 5000m, 2000m, 7000m, 5000m, 1500m, 1500m,
                true, false, ExcessPaymentStatus.Unpaid, 0m, 1500m, null, false, false, "YER"),
            [new OrderItemDto(1, 5, "نصف شواية", "صحن", 6500m, 1, 6500m)],
            [], DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "AAAAAAAAF9E=");

    private static PendingApprovalOrderDto CreatePendingOrder(int orderId, bool isSelfApproval, DailySessionStatus status) =>
        new(orderId, 10, new DateOnly(2026, 12, 6), status, Guid.NewGuid(), "مدير مسند",
            2, 6500m, 5000m, 2000m, 5000m, 1500m, isSelfApproval, DateTimeOffset.UtcNow,
            [new OrderItemDto(1, 5, "نصف شواية", "صحن", 6500m, 1, 6500m)], "AAAAAAAAF9E=");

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
            "Error", statusCode, null, "/api/v1/approvals", errorCode, "trace-app");

        return new HttpResponseMessage((HttpStatusCode)statusCode)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(problem, ContractJsonSerializerOptions.Default),
                Encoding.UTF8,
                "application/problem+json")
        };
    }

    private sealed class FakeDailyOrdersClient(
        DailySessionDetailDto sessionDetail,
        OrderSummaryDto orderSummary,
        OrderDetailDto orderDetail) : IAdminDailyOrdersApiClient
    {
        public Task<ApiResult<CurrentDailySessionDto>> GetCurrentSessionAsync(CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<PagedResponseDto<DailySessionSummaryDto>>> GetSessionsAsync(DailySessionsQueryDto query, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<PagedResponseDto<DailySessionSummaryDto>>.Success(
                PagedResponseDto<DailySessionSummaryDto>.Create([
                    new DailySessionSummaryDto(10, new DateOnly(2026, 12, 6), DailySessionStatus.Closed, "مطعم الشرق",
                        5000m, 2000m, new TimeOnly(8, 30), new TimeOnly(10, 50), null, 5, 4, 1, 22000m, 2000m, 0m, 2000m, "AAAAAAAAF9E=")
                ], 1, 20, 1)));

        public Task<ApiResult<DailySessionDetailDto>> GetSessionByIdAsync(int dailySessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<DailySessionDetailDto>.Success(sessionDetail));

        public Task<ApiResult<PagedResponseDto<OrderSummaryDto>>> GetOrdersAsync(AdminOrdersQueryDto query, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<PagedResponseDto<OrderSummaryDto>>.Success(
                PagedResponseDto<OrderSummaryDto>.Create([orderSummary], 1, 20, 1)));

        public Task<ApiResult<OrderDetailDto>> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<OrderDetailDto>.Success(orderDetail));
    }

    private sealed class FakeApprovalsClient(PendingApprovalOrderDto pending) : IApprovalsApiClient
    {
        public Task<ApiResult<PagedResponseDto<PendingApprovalOrderDto>>> GetPendingAsync(PendingApprovalsQueryDto query, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<PagedResponseDto<PendingApprovalOrderDto>>.Success(
                PagedResponseDto<PendingApprovalOrderDto>.Create([pending], 1, 15, 1)));

        public Task<ApiResult<OrderDetailDto>> ApproveAsync(int orderId, OrderApprovalDecisionRequestDto request, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<OrderDetailDto>> RejectAsync(int orderId, OrderApprovalDecisionRequestDto request, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<PagedResponseDto<OrderApprovalHistoryDto>>> GetHistoryAsync(ApprovalHistoryQueryDto query, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<PagedResponseDto<OrderApprovalHistoryDto>>.Success(
                PagedResponseDto<OrderApprovalHistoryDto>.Create([], 1, 15, 0)));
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

    private sealed class TestNavManager : NavigationManager
    {
        public TestNavManager() => Initialize("https://localhost:7076/", "https://localhost:7076/admin/approvals");
        protected override void NavigateToCore(string uri, NavigationOptions options) { }
    }
}
