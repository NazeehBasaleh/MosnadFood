using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Reports;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.Pages.Administration;
using MosnadFood.Web.Components.Pages.Employee;
using MosnadFood.Web.Services.Admin;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Employee;
using MosnadFood.Web.Services.Errors;
using MosnadFood.Web.Services.Navigation;
using MosnadFood.Web.Services.Notifications;

namespace MosnadFood.WebTests;

public sealed class DashboardAndPwaTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _webFactory;

    public DashboardAndPwaTests(WebApplicationFactory<Program> webFactory)
    {
        _webFactory = webFactory;
    }

    [Fact]
    public async Task AllNavigationDestinationsAreImplemented_AndDashboardRendersLiveMetricsAndShortcuts()
    {
        Assert.All(PortalNavigationRegistry.AdminGroups.SelectMany(g => g.Items), item => Assert.True(item.IsImplemented));
        Assert.All(PortalNavigationRegistry.EmployeeNavItems, item => Assert.True(item.IsImplemented));
        Assert.Equal("حسابي", PortalNavigationRegistry.ResolveEmployeePageTitle("/employee/account"));

        var openSession = new CurrentDailySessionDto(
            SessionOperationalStatus.Open, true, 10, new DateOnly(2026, 12, 6),
            DateTimeOffset.UtcNow, DailySessionStatus.Open, true, true, true,
            3725, true, "مطعم الشرق", 5000m, 2000m,
            new TimeOnly(8, 30), new TimeOnly(10, 50), "Asia/Aden", "YER", null, null);

        var detail = new DailySessionDetailDto(
            10, new DateOnly(2026, 12, 6), DailySessionStatus.Closed, "مطعم الشرق",
            5000m, 2000m, new TimeOnly(8, 30), new TimeOnly(10, 50), null,
            6, 5, 1, 1, 0, 0, 1, 0, 28000m, 25000m, 3000m, 1500m, 1500m,
            null, null, true, false, false,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null, null, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "AAAAAAAAF9E=");

        var report = new DailyFinancialReportDto(
            new DateOnly(2026, 12, 6), true, 10, DailySessionStatus.Closed, "مطعم الشرق",
            12, 5, 7, 28000m, 25000m, 3000m, 1500m, 1500m, null, null, null,
            1, 1, 1500m, FinancialCompletenessStatus.PendingApprovals, 6500m, 1500m, "YER", []);

        var pending = new PendingApprovalOrderDto(
            25, 10, new DateOnly(2026, 12, 6), DailySessionStatus.Closed,
            Guid.NewGuid(), "مدير مسند", 2, 6500m, 5000m, 2000m, 5000m, 1500m, true,
            DateTimeOffset.UtcNow, [new OrderItemDto(1, 5, "نصف شواية", "صحن", 6500m, 1, 6500m)], "AAAAAAAAF9E=");

        var dashboardHtml = await RenderDashboardAsync(openSession, detail, report, pending);

        Assert.Contains("لوحة التحكم", dashboardHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("لوحة التحكم التشغيلية", dashboardHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("Asia/Aden", dashboardHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("mf-alert", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("مطعم الشرق", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("01:02:05", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("مراجعة الاعتمادات (1)", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("28,000 ر.ي", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("مدير مسند", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("موافقة ذاتية", dashboardHtml, StringComparison.Ordinal);
        Assert.Contains("role=\"progressbar\"", dashboardHtml, StringComparison.Ordinal);

        // Before opening: displays opening countdown, hides empty financial blocks and zero closing countdowns
        var notStarted = openSession with
        {
            OperationalStatus = SessionOperationalStatus.NotStarted,
            SessionExists = false,
            DailySessionId = null,
            Status = null,
            IsOrderingOpenNow = false,
            CanOrder = false,
            RemainingSecondsToClose = 0,
            ServerUtcNow = new DateTimeOffset(2026, 12, 6, 4, 30, 0, TimeSpan.Zero), // 07:30 Asia/Aden (1h before 08:30)
            OpeningTime = new TimeOnly(8, 30),
            ClosingTime = new TimeOnly(10, 50)
        };
        var beforeOpenHtml = await RenderDashboardAsync(notStarted, detail, report, pending);
        Assert.Contains("يفتح خلال", beforeOpenHtml, StringComparison.Ordinal);
        Assert.Contains("01:00:00", beforeOpenHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("00:00:00", beforeOpenHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("الطلبات المؤكدة", beforeOpenHtml, StringComparison.Ordinal);

        // Exported stage prioritizes outstanding collection and settlement
        var exportedCurrent = openSession with
        {
            OperationalStatus = SessionOperationalStatus.Exported,
            Status = DailySessionStatus.Exported,
            RemainingSecondsToClose = 0
        };
        var exportedDetail = detail with
        {
            Status = DailySessionStatus.Exported,
            PendingApprovalOrdersCount = 0,
            CanExport = false,
            TotalOutstandingExcess = 1500m
        };
        var exportedHtml = await RenderDashboardAsync(exportedCurrent, exportedDetail, report, pending);
        Assert.Contains("تحصيل الزيادات (1,500 ر.ي)", exportedHtml, StringComparison.Ordinal);
        Assert.Contains("التحصيل النقدي", exportedHtml, StringComparison.Ordinal);

        // Completed stage presents final financial summary cleanly
        var completedDetail = detail with
        {
            Status = DailySessionStatus.Completed,
            PendingApprovalOrdersCount = 0,
            CanExport = false,
            TotalOutstandingExcess = 0m,
            DeliveryFee = 1000m,
            CompanyTotalCost = 26000m,
            GrandTotal = 29000m
        };
        var completedHtml = await RenderDashboardAsync(
            openSession with { OperationalStatus = SessionOperationalStatus.Completed, Status = DailySessionStatus.Completed, RemainingSecondsToClose = 0 },
            completedDetail,
            report,
            pending);
        Assert.Contains("الملخص المالي الختامي", completedHtml, StringComparison.Ordinal);
        Assert.Contains("26,000 ر.ي", completedHtml, StringComparison.Ordinal);
        Assert.Contains("29,000 ر.ي", completedHtml, StringComparison.Ordinal);

        // Failure state emits Snackbar error and displays compact retry state without embedded alert banners
        using var snackbar = new SnackbarService();
        var errorServices = new ServiceCollection();
        errorServices.AddLogging();
        errorServices.AddSingleton(TimeProvider.System);
        errorServices.AddSingleton<ISnackbarService>(snackbar);
        errorServices.AddSingleton<NavigationManager>(new TestNavManager("https://localhost:7076/admin/dashboard"));
        errorServices.AddSingleton<IAdminDailyOrdersApiClient>(new FailingOrdersClient());
        errorServices.AddSingleton<IReportsApiClient>(new FakeReportsClient(report));
        errorServices.AddSingleton<IApprovalsApiClient>(new FakeApprovalsClient(pending));

        await using var errProvider = errorServices.BuildServiceProvider();
        await using var errRenderer = new HtmlRenderer(errProvider, NullLoggerFactory.Instance);
        var errHtml = await errRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await errRenderer.RenderComponentAsync<Dashboard>(ParameterView.Empty);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });

        Assert.Contains("mf-dash__retry", errHtml, StringComparison.Ordinal);
        Assert.Contains("إعادة المحاولة", errHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("mf-alert", errHtml, StringComparison.Ordinal);
        Assert.Single(snackbar.Items);
        Assert.Equal(SnackbarSeverity.Error, snackbar.Items[0].Severity);
    }

    [Fact]
    public async Task EmployeeAccountPage_RendersProfileSecurityOnlineNoticeAndAuth()
    {
        var user = CreateUser("أحمد سالم", [RoleNames.Employee]);
        var sessionDto = new CurrentDailySessionDto(
            SessionOperationalStatus.Open, true, 10, new DateOnly(2026, 12, 6),
            DateTimeOffset.UtcNow, DailySessionStatus.Open, true, true, true,
            1200, true, "مطعم الشرق", 5000m, 2000m,
            new TimeOnly(8, 30), new TimeOnly(10, 50), "Asia/Aden", "YER", null, null);

        var accountHtml = await RenderEmployeeAccountAsync(user, sessionDto);

        Assert.Contains("أحمد سالم", accountHtml, StringComparison.Ordinal);
        Assert.Contains("777000111", accountHtml, StringComparison.Ordinal);
        Assert.Contains("مؤهل للغداء اليومي", accountHtml, StringComparison.Ordinal);
        Assert.Contains("تغيير كلمة المرور", accountHtml, StringComparison.Ordinal);
        Assert.Contains("يتطلب الطلب اتصالاً نشطاً بالإنترنت", accountHtml, StringComparison.Ordinal);

        var ticketStore = _webFactory.Services.GetRequiredService<IServerAuthTicketStore>();
        using var empClient = CreateCookieClient();
        var empCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(user, "emp-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/employee/account");
        await empClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(empCode)}");
        Assert.Equal(HttpStatusCode.OK, (await empClient.GetAsync("/employee/account")).StatusCode);

        using var anonClient = CreateCookieClient();
        var anonResp = await anonClient.GetAsync("/employee/account");
        Assert.Equal(HttpStatusCode.Redirect, anonResp.StatusCode);
        Assert.Contains("/auth/login", anonResp.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PwaManifestIconsAndSafeOfflineServiceWorker_AreServedWithoutCachingSensitiveRoutes()
    {
        using var client = _webFactory.CreateClient();

        var manifestResp = await client.GetAsync("/manifest.webmanifest");
        Assert.Equal(HttpStatusCode.OK, manifestResp.StatusCode);
        var manifestJson = await manifestResp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(manifestJson);
        Assert.Equal("standalone", doc.RootElement.GetProperty("display").GetString());
        Assert.Equal("rtl", doc.RootElement.GetProperty("dir").GetString());
        Assert.Equal("ar", doc.RootElement.GetProperty("lang").GetString());
        Assert.Equal("#E71467", doc.RootElement.GetProperty("theme_color").GetString());
        Assert.Equal("#F9FAFB", doc.RootElement.GetProperty("background_color").GetString());
        Assert.Contains("192x192", manifestJson, StringComparison.Ordinal);
        Assert.Contains("512x512", manifestJson, StringComparison.Ordinal);

        foreach (var iconPath in new[] { "/icons/icon-192.png", "/icons/icon-512.png", "/icons/icon-maskable-512.png", "/icons/apple-touch-icon.png", "/icons/icon.svg" })
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(iconPath)).StatusCode);
        }

        var offlineResp = await client.GetAsync("/offline.html");
        Assert.Equal(HttpStatusCode.OK, offlineResp.StatusCode);
        var offlineHtml = await offlineResp.Content.ReadAsStringAsync();
        Assert.Contains("لا يوجد اتصال بالإنترنت", offlineHtml, StringComparison.Ordinal);
        Assert.Contains("اتصالاً نشطاً بالإنترنت", offlineHtml, StringComparison.Ordinal);

        var swResp = await client.GetAsync("/service-worker.js");
        Assert.Equal(HttpStatusCode.OK, swResp.StatusCode);
        var swText = await swResp.Content.ReadAsStringAsync();
        Assert.Contains("/_blazor", swText, StringComparison.Ordinal);
        Assert.Contains("/auth", swText, StringComparison.Ordinal);
        Assert.Contains("/api", swText, StringComparison.Ordinal);
        Assert.DoesNotContain("cache.put(", swText, StringComparison.Ordinal);

        var loginHtml = await (await client.GetAsync("/auth/login")).Content.ReadAsStringAsync();
        Assert.Contains("manifest.webmanifest", loginHtml, StringComparison.Ordinal);
        Assert.Contains("#E71467", loginHtml, StringComparison.Ordinal);
        Assert.Contains("pwa-register.js", loginHtml, StringComparison.Ordinal);
    }

    private static async Task<string> RenderDashboardAsync(
        CurrentDailySessionDto current,
        DailySessionDetailDto detail,
        DailyFinancialReportDto report,
        PendingApprovalOrderDto pending)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<NavigationManager>(new TestNavManager("https://localhost:7076/admin/dashboard"));
        services.AddSingleton<IAdminDailyOrdersApiClient>(new FakeOrdersClient(current, detail));
        services.AddSingleton<IReportsApiClient>(new FakeReportsClient(report));
        services.AddSingleton<IApprovalsApiClient>(new FakeApprovalsClient(pending));

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        return await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await htmlRenderer.RenderComponentAsync<Dashboard>(ParameterView.Empty);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });
    }

    private static async Task<string> RenderEmployeeAccountAsync(CurrentUserDto user, CurrentDailySessionDto current)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddAuthorization(PortalPolicies.Configure);
        services.AddSingleton<NavigationManager>(new TestNavManager("https://localhost:7076/employee/account"));
        services.AddSingleton<IJSRuntime>(new NoopJsRuntime());

        var session = new CircuitAuthSessionAccessor();
        session.SetSession(new LoginResponseDto("emp-jwt", DateTimeOffset.UtcNow.AddMinutes(30), false, user));
        services.AddSingleton<IAuthSessionAccessor>(session);
        services.AddScoped<AuthenticationStateProvider, CircuitAuthenticationStateProvider>();
        services.AddSingleton<IAuthWorkflowService>(new NoopAuthWorkflow());
        services.AddSingleton<IEmployeeOrderingApiClient>(new FakeEmployeeOrderingClient(current));

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        return await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingAuthenticationState.ChildContent)] = (RenderFragment)(builder =>
                {
                    builder.OpenComponent<Account>(0);
                    builder.CloseComponent();
                })
            });

            var output = await htmlRenderer.RenderComponentAsync<CascadingAuthenticationState>(parameters);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });
    }

    private HttpClient CreateCookieClient() =>
        _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    private static CurrentUserDto CreateUser(string fullName, IReadOnlyList<string> roles) =>
        new(Guid.NewGuid(), "emp1", fullName, "777000111", "emp@masnad.local", Gender.Male, roles, true, false);

    private sealed class FailingOrdersClient : IAdminDailyOrdersApiClient
    {
        public Task<ApiResult<CurrentDailySessionDto>> GetCurrentSessionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<CurrentDailySessionDto>.Failure(
                ArabicApiErrorMapper.FromStatusCode(503, ApiErrorCodeCatalog.ServiceUnavailable)));

        public Task<ApiResult<PagedResponseDto<DailySessionSummaryDto>>> GetSessionsAsync(DailySessionsQueryDto query, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<DailySessionDetailDto>> GetSessionByIdAsync(int dailySessionId, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<PagedResponseDto<OrderSummaryDto>>> GetOrdersAsync(AdminOrdersQueryDto query, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<OrderDetailDto>> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeOrdersClient(CurrentDailySessionDto current, DailySessionDetailDto detail) : IAdminDailyOrdersApiClient
    {
        public Task<ApiResult<CurrentDailySessionDto>> GetCurrentSessionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<CurrentDailySessionDto>.Success(current));

        public Task<ApiResult<PagedResponseDto<DailySessionSummaryDto>>> GetSessionsAsync(DailySessionsQueryDto query, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<DailySessionDetailDto>> GetSessionByIdAsync(int dailySessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<DailySessionDetailDto>.Success(detail));

        public Task<ApiResult<PagedResponseDto<OrderSummaryDto>>> GetOrdersAsync(AdminOrdersQueryDto query, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<OrderDetailDto>> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeReportsClient(DailyFinancialReportDto report) : IReportsApiClient
    {
        public Task<ApiResult<DailyFinancialReportDto>> GetDailyFinancialAsync(DateOnly businessDate, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<DailyFinancialReportDto>.Success(report));

        public Task<ApiResult<PeriodFinancialReportDto>> GetPeriodFinancialAsync(PeriodFinancialReportQueryDto query, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<PagedResponseDto<EmployeeParticipationReportItemDto>>> GetEmployeeParticipationAsync(EmployeeParticipationQueryDto query, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeApprovalsClient(PendingApprovalOrderDto pending) : IApprovalsApiClient
    {
        public Task<ApiResult<PagedResponseDto<PendingApprovalOrderDto>>> GetPendingAsync(PendingApprovalsQueryDto query, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<PagedResponseDto<PendingApprovalOrderDto>>.Success(
                PagedResponseDto<PendingApprovalOrderDto>.Create([pending], 1, 5, 1)));

        public Task<ApiResult<OrderDetailDto>> ApproveAsync(int orderId, OrderApprovalDecisionRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<OrderDetailDto>> RejectAsync(int orderId, OrderApprovalDecisionRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<PagedResponseDto<OrderApprovalHistoryDto>>> GetHistoryAsync(ApprovalHistoryQueryDto query, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class FakeEmployeeOrderingClient(CurrentDailySessionDto current) : IEmployeeOrderingApiClient
    {
        public Task<ApiResult<CurrentDailySessionDto>> GetCurrentSessionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<CurrentDailySessionDto>.Success(current));

        public Task<ApiResult<MasnadFood.Core.Contracts.Menu.ActiveMenuResponseDto>> GetActiveMenuAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<MyTodayOrderDto>> GetMyTodayAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<OrderDetailDto>> UpsertMyTodayAsync(UpsertMyTodayOrderRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<OrderDetailDto>> SubmitMyTodayAsync(SubmitMyTodayOrderRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<OrderDetailDto>> ReviseMyTodayAsync(ReviseAndSubmitMyOrderRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<OrderDetailDto>> CancelMyTodayAsync(ConcurrencyCommandDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<PagedResponseDto<OrderSummaryDto>>> GetMyHistoryAsync(MyOrdersQueryDto query, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<OrderDetailDto>> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class NoopAuthWorkflow : IAuthWorkflowService
    {
        public Task<AuthActionOutcome> LoginAsync(LoginRequestDto request, string? returnUrl, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<AuthActionOutcome> ChangePasswordAsync(ChangePasswordRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<string> LogoutAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<bool> EnsureCircuitInitializedAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class NoopJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }

    private sealed class TestNavManager : NavigationManager
    {
        public TestNavManager(string currentUri) => Initialize("https://localhost:7076/", currentUri);
        protected override void NavigateToCore(string uri, NavigationOptions options) { }
    }
}
