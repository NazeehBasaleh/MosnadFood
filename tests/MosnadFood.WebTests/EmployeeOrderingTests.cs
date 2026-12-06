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
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.Pages.Employee;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Employee;
using MosnadFood.Web.Services.Errors;
using MosnadFood.Web.Services.Navigation;

namespace MosnadFood.WebTests;

public sealed class EmployeeOrderingTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _webFactory;

    public EmployeeOrderingTests(WebApplicationFactory<Program> webFactory)
    {
        _webFactory = webFactory;
    }

    [Fact]
    public void EmployeeCartState_NeverSilentlyAcceptsPriceChangesAndTracksCountdown()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 6, 7, 0, 0, TimeSpan.Zero));
        var state = new EmployeeCartState(clock);
        var session = CreateSession(SessionOperationalStatus.Open, remainingSeconds: 2400, canOrder: true);
        var menu = CreateMenu(price: 3000m);

        state.ApplyServerSnapshot(session, null, menu);
        state.SetItemQuantity(menu.Categories[0].Items[0], 2);

        var est = state.GetEstimate();
        Assert.Equal(6000m, est.EstimatedTotal);
        Assert.Equal(5000m, est.EstimatedCompanyShare);
        Assert.Equal(1000m, est.EstimatedEmployeeExcess);
        Assert.True(est.RequiresApproval);
        Assert.False(est.ExceedsMaxLimit);

        // Advance clock 30 seconds -> countdown syncs to 2370
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(2370, state.GetLiveRemainingSecondsToClose());

        // Menu price updates on server from 3000 -> 3500: NEVER silently overwritten
        var updatedMenu = CreateMenu(price: 3500m);
        state.ApplyServerSnapshot(session, null, updatedMenu, preserveDirtyCart: true);

        Assert.True(state.HasPriceChanges);
        Assert.True(state.RequiresUserConfirmationBeforeSubmit);
        Assert.Equal(3000m, state.Lines[0].ExpectedUnitPrice);
        Assert.Equal(3500m, state.Lines[0].LatestMenuPrice);

        // User explicitly accepts updated prices
        state.AcceptUpdatedMenuPrices();
        Assert.False(state.HasPriceChanges);
        Assert.Equal(3500m, state.Lines[0].ExpectedUnitPrice);
    }

    [Fact]
    public async Task EmployeeOrderingApiClient_CoversAllEndpointsAndPriceConflictError()
    {
        var sessionDto = CreateSession(SessionOperationalStatus.Open, remainingSeconds: 1800, canOrder: true);
        var menuDto = CreateMenu(2500m);
        var orderDto = CreateOrderDetail(OrderStatus.Confirmed, 2500m);
        var todayDto = new MyTodayOrderDto(sessionDto, orderDto, false, false, true, true);
        var calledRoutes = new List<string>();

        var handler = new StubHttpMessageHandler((request, _) =>
        {
            var route = request.RequestUri!.AbsolutePath;
            calledRoutes.Add($"{request.Method}:{route}");

            if (route.EndsWith("/daily-sessions/current", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, sessionDto);
            if (route.EndsWith("/food-items/menu", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, menuDto);
            if (route.EndsWith("/orders/my-today", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, request.Method == HttpMethod.Get ? (object)todayDto : orderDto);
            if (route.EndsWith("/orders/my-today/submit", StringComparison.Ordinal))
                return ProblemResponse(409, ApiErrorCodeCatalog.MenuPriceChanged);
            if (route.EndsWith("/orders/my-today/revise", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, orderDto with { OrderRevision = 2 });
            if (route.EndsWith("/orders/my-today/cancel", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, orderDto with { Status = OrderStatus.Cancelled });
            if (route.EndsWith("/orders/my-history", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, PagedResponseDto<OrderSummaryDto>.Create([], 1, 15, 0));
            if (route.EndsWith("/orders/44", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, orderDto);

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var client = CreateOrderingClient(handler);

        Assert.True((await client.GetCurrentSessionAsync()).IsSuccess);
        Assert.True((await client.GetActiveMenuAsync()).IsSuccess);
        Assert.True((await client.GetMyTodayAsync()).IsSuccess);
        Assert.True((await client.UpsertMyTodayAsync(new UpsertMyTodayOrderRequestDto([new(10, 1, 2500m)], null))).IsSuccess);

        var submitPriceChanged = await client.SubmitMyTodayAsync(new SubmitMyTodayOrderRequestDto("AAAAAAAAF9E="));
        Assert.True(submitPriceChanged.IsFailure);
        Assert.True(submitPriceChanged.Error!.IsMenuPriceChanged);

        Assert.Equal(2, (await client.ReviseMyTodayAsync(new ReviseAndSubmitMyOrderRequestDto([new(10, 1, 2500m)], "AAAAAAAAF9E="))).Value!.OrderRevision);
        Assert.Equal(OrderStatus.Cancelled, (await client.CancelMyTodayAsync(new ConcurrencyCommandDto("AAAAAAAAF9E="))).Value!.Status);
        Assert.True((await client.GetMyHistoryAsync(new MyOrdersQueryDto())).IsSuccess);
        Assert.True((await client.GetOrderByIdAsync(44)).IsSuccess);

        Assert.Equal(9, calledRoutes.Count);
    }

    [Fact]
    public async Task EmployeePages_RenderClosedOpenPriceChangeAndAuthorizeRoutes()
    {
        Assert.True(PortalNavigationRegistry.EmployeeNavItems.Single(i => i.Key == "emp-home").IsImplemented);
        Assert.True(PortalNavigationRegistry.EmployeeNavItems.Single(i => i.Key == "emp-menu").IsImplemented);
        Assert.True(PortalNavigationRegistry.EmployeeNavItems.Single(i => i.Key == "emp-orders").IsImplemented);

        // Render Today with closed session
        var closedSession = CreateSession(SessionOperationalStatus.Closed, remainingSeconds: 0, canOrder: false);
        var closedTodayHtml = await RenderComponentAsync<Today>(
            new FakeOrderingClient(closedSession, CreateMenu(2500m), null),
            new EmployeeCartState(TimeProvider.System));
        Assert.Contains("مغلقة", closedTodayHtml, StringComparison.Ordinal);

        // Render Cart with explicit price-change confirmation alert
        var openSession = CreateSession(SessionOperationalStatus.Open, remainingSeconds: 2400, canOrder: true);
        var cartState = new EmployeeCartState(TimeProvider.System);
        var oldMenu = CreateMenu(2500m);
        cartState.ApplyServerSnapshot(openSession, null, oldMenu);
        cartState.SetItemQuantity(oldMenu.Categories[0].Items[0], 1);
        cartState.ApplyServerSnapshot(openSession, null, CreateMenu(3000m), preserveDirtyCart: true);

        var cartHtml = await RenderComponentAsync<Cart>(
            new FakeOrderingClient(openSession, CreateMenu(3000m), new MyTodayOrderDto(openSession, null, true, false, false, false)),
            cartState);
        Assert.Contains("اعتماد الأسعار المحدثة", cartHtml, StringComparison.Ordinal);

        // Route authorization for Employee across new pages
        var ticketStore = _webFactory.Services.GetRequiredService<IServerAuthTicketStore>();
        using var empClient = _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });
        var empCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser(), "emp-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/employee/menu");
        await empClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(empCode)}");

        Assert.Equal(HttpStatusCode.OK, (await empClient.GetAsync("/employee/menu")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await empClient.GetAsync("/employee/cart")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await empClient.GetAsync("/employee/orders")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await empClient.GetAsync("/employee/orders/1")).StatusCode);
    }

    private static async Task<string> RenderComponentAsync<TComponent>(
        IEmployeeOrderingApiClient apiClient,
        EmployeeCartState cartState)
        where TComponent : IComponent
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<NavigationManager>(new TestNavManager());
        services.AddSingleton(apiClient);
        services.AddSingleton(cartState);

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        return await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await htmlRenderer.RenderComponentAsync<TComponent>(ParameterView.Empty);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });
    }

    private static EmployeeOrderingApiClient CreateOrderingClient(StubHttpMessageHandler handler)
    {
        var session = new CircuitAuthSessionAccessor();
        session.SetSession(new LoginResponseDto("emp-jwt", DateTimeOffset.UtcNow.AddMinutes(30), false, CreateUser()));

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

        return new EmployeeOrderingApiClient(apiClient);
    }

    private static CurrentUserDto CreateUser() =>
        new(Guid.NewGuid(), "emp1", "أحمد علي", "777000111", null, Gender.Male, [RoleNames.Employee], true, false);

    private static CurrentDailySessionDto CreateSession(SessionOperationalStatus status, int remainingSeconds, bool canOrder) =>
        new(status, true, 10, new DateOnly(2026, 12, 6), DateTimeOffset.UtcNow,
            status == SessionOperationalStatus.Closed ? DailySessionStatus.Closed : DailySessionStatus.Open,
            canOrder, true, canOrder, remainingSeconds, true, "مطعم الشرق",
            5000m, 2000m, new TimeOnly(8, 30), new TimeOnly(10, 50), "Asia/Aden", "YER", null, null);

    private static ActiveMenuResponseDto CreateMenu(decimal price) =>
        new([new(1, "مشويات", [new(10, "نصف شواية", "صحن", price)])], "YER");

    private static OrderDetailDto CreateOrderDetail(OrderStatus status, decimal total) =>
        new(44, 10, new DateOnly(2026, 12, 6), DailySessionStatus.Open, Guid.NewGuid(), "أحمد علي",
            status, 1,
            new OrderFinancialSummaryDto(total, 5000m, 2000m, 7000m, Math.Min(total, 5000m),
                Math.Max(0m, total - 5000m), Math.Max(0m, total - 5000m), total > 5000m, false,
                ExcessPaymentStatus.NotRequired, 0m, 0m, null, false, false, "YER"),
            [new OrderItemDto(1, 10, "نصف شواية", "صحن", total, 1, total)],
            [], DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "AAAAAAAAF9E=");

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
            "Error", statusCode, null, "/api/v1/orders", errorCode, "trace-ord");

        return new HttpResponseMessage((HttpStatusCode)statusCode)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(problem, ContractJsonSerializerOptions.Default),
                Encoding.UTF8,
                "application/problem+json")
        };
    }

    private sealed class FakeClock(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _now = utcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class FakeOrderingClient(
        CurrentDailySessionDto session,
        ActiveMenuResponseDto menu,
        MyTodayOrderDto? todayOrder) : IEmployeeOrderingApiClient
    {
        public Task<ApiResult<CurrentDailySessionDto>> GetCurrentSessionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<CurrentDailySessionDto>.Success(session));

        public Task<ApiResult<ActiveMenuResponseDto>> GetActiveMenuAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<ActiveMenuResponseDto>.Success(menu));

        public Task<ApiResult<MyTodayOrderDto>> GetMyTodayAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(todayOrder is not null
                ? ApiResult<MyTodayOrderDto>.Success(todayOrder)
                : ApiResult<MyTodayOrderDto>.Failure(ArabicApiErrorMapper.FromStatusCode(404)));

        public Task<ApiResult<OrderDetailDto>> UpsertMyTodayAsync(UpsertMyTodayOrderRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<OrderDetailDto>> SubmitMyTodayAsync(SubmitMyTodayOrderRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<OrderDetailDto>> ReviseMyTodayAsync(ReviseAndSubmitMyOrderRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<OrderDetailDto>> CancelMyTodayAsync(ConcurrencyCommandDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<PagedResponseDto<OrderSummaryDto>>> GetMyHistoryAsync(MyOrdersQueryDto query, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<OrderDetailDto>> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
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
        public TestNavManager() => Initialize("https://localhost:7076/", "https://localhost:7076/employee/today");
        protected override void NavigateToCore(string uri, NavigationOptions options) { }
    }
}
