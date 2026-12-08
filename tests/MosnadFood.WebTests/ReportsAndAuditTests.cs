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
using MasnadFood.Core.Contracts.AuditLogs;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Reports;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.Pages.Administration;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Admin;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Navigation;

namespace MosnadFood.WebTests;

public sealed class ReportsAndAuditTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _webFactory;

    public ReportsAndAuditTests(WebApplicationFactory<Program> webFactory)
    {
        _webFactory = webFactory;
    }

    [Fact]
    public void FormattingHelpers_ValidateRangesDistinguishUnknownFromZeroAndParseAuditDiffs()
    {
        var anchor = new DateOnly(2026, 12, 6);
        Assert.Equal((anchor, anchor), ReportsAndAuditFormatting.ResolvePresetRange(ReportPeriodPreset.Daily, anchor));
        Assert.Equal((new DateOnly(2026, 11, 30), anchor), ReportsAndAuditFormatting.ResolvePresetRange(ReportPeriodPreset.Weekly, anchor));
        Assert.Equal((new DateOnly(2026, 12, 1), anchor), ReportsAndAuditFormatting.ResolvePresetRange(ReportPeriodPreset.Monthly, anchor));

        Assert.NotNull(ReportsAndAuditFormatting.ValidateDateRange(new DateOnly(2026, 12, 7), anchor));
        Assert.NotNull(ReportsAndAuditFormatting.ValidateDateRange(new DateOnly(2025, 12, 1), anchor));
        Assert.Null(ReportsAndAuditFormatting.ValidateDateRange(new DateOnly(2026, 12, 1), anchor));

        Assert.Equal("غير محدد بعد", ReportsAndAuditFormatting.FormatNullableMoney(null, "YER"));
        Assert.Equal("0 ر.ي", ReportsAndAuditFormatting.FormatNullableMoney(0m, "YER"));

        Assert.Equal("جلسة مفقودة", ReportsAndAuditFormatting.DescribeCompletenessStatus(FinancialCompletenessStatus.MissingSession).LabelAr);
        Assert.Equal("مكتملة بلا طلبات", ReportsAndAuditFormatting.DescribeCompletenessStatus(FinancialCompletenessStatus.ZeroOrderCompleted).LabelAr);

        var diffs = AuditChangeFormatter.BuildDiffRows(
            "{\"deliveryFee\":null,\"status\":\"Exported\"}",
            "{\"deliveryFee\":1000,\"status\":\"Completed\"}");

        Assert.Equal(2, diffs.Count);
        Assert.Contains(diffs, d => d.LabelAr == "رسوم التوصيل" && d.OldValue == "—" && d.NewValue == "1000");
        Assert.Contains(diffs, d => d.LabelAr == "الحالة" && d.OldValue == "Exported" && d.NewValue == "Completed");
        Assert.Contains("رسوم التوصيل: 1000", AuditChangeFormatter.BuildChangeSummary(null, "{\"deliveryFee\":1000}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsAndAuditClients_CoverAllFourEndpointsWithExactQueries()
    {
        var dailyDto = CreateDailyReport(sessionExists: true, FinancialCompletenessStatus.Complete);
        var periodDto = new PeriodFinancialReportDto(
            new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 6),
            5, 1, 2, 18, 90000m, 78000m, 12000m, 10000m, 2000m, 4000m, 1,
            null, null, 1, 2, 2500m, FinancialCompletenessStatus.AwaitingCollectionAndDelivery, "YER", []);
        var participationDto = new EmployeeParticipationReportItemDto(
            Guid.NewGuid(), "سالم علي", true, 5, 5, 0, 0, 1, 30000m, 25000m, 5000m, 3500m, 1500m);
        var auditDto = new AuditLogDto(
            44, Guid.NewGuid(), "مدير مسند", AuditActorType.User,
            "DailySessionCompleted", "DailySession", "10",
            "{\"status\":\"Exported\"}", "{\"status\":\"Completed\",\"deliveryFee\":1000}",
            DateTimeOffset.UtcNow);

        var requests = new List<string>();
        var handler = new StubHttpMessageHandler((request, _) =>
        {
            var pathAndQuery = request.RequestUri!.PathAndQuery;
            requests.Add(pathAndQuery);

            if (pathAndQuery.Contains("/reports/daily-financial", StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, dailyDto));
            if (pathAndQuery.Contains("/reports/period-financial", StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, periodDto));
            if (pathAndQuery.Contains("/reports/employee-participation", StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, PagedResponseDto<EmployeeParticipationReportItemDto>.Create([participationDto], 1, 20, 1)));
            if (pathAndQuery.Contains("/audit-logs", StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, PagedResponseDto<AuditLogDto>.Create([auditDto], 1, 20, 1)));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var (reportsClient, auditClient) = CreateClients(handler);

        var dailyRes = await reportsClient.GetDailyFinancialAsync(new DateOnly(2026, 12, 6));
        Assert.True(dailyRes.IsSuccess);
        Assert.Contains("businessDate=2026-12-06", requests[0], StringComparison.Ordinal);

        var periodRes = await reportsClient.GetPeriodFinancialAsync(new PeriodFinancialReportQueryDto(new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 6)));
        Assert.True(periodRes.IsSuccess);
        Assert.Null(periodRes.Value!.GrandTotal);
        Assert.Equal(1, periodRes.Value.SessionsWithUnknownDeliveryFeeCount);

        var partRes = await reportsClient.GetEmployeeParticipationAsync(new EmployeeParticipationQueryDto(
            new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 6), HasOutstandingExcessOnly: true, Page: 1, PageSize: 20));
        Assert.True(partRes.IsSuccess);
        Assert.Single(partRes.Value!.Items);
        Assert.Contains("hasOutstandingExcessOnly=true", requests[2], StringComparison.Ordinal);

        var auditRes = await auditClient.GetAuditLogsAsync(new AuditLogsQueryDto(
            ActorType: AuditActorType.User, Action: "DailySessionCompleted", EntityType: "DailySession", Page: 1, PageSize: 20));
        Assert.True(auditRes.IsSuccess);
        Assert.Single(auditRes.Value!.Items);
        Assert.Contains("actorType=User", requests[3], StringComparison.Ordinal);
        Assert.Contains("action=DailySessionCompleted", requests[3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsAndAuditPages_DistinguishMissingAndZeroOrderRenderAuditDetailsAndEnforceAuth()
    {
        var adminItems = PortalNavigationRegistry.AdminGroups.SelectMany(g => g.Items).ToList();
        Assert.True(adminItems.Single(i => i.Key == "admin-reports").IsImplemented);
        Assert.True(adminItems.Single(i => i.Key == "admin-audit").IsImplemented);

        // 1) Daily complete report
        var completeHtml = await RenderReportsAsync(CreateDailyReport(sessionExists: true, FinancialCompletenessStatus.Complete));
        Assert.Contains("23,000 ر.ي", completeHtml, StringComparison.Ordinal);
        Assert.Contains("21,000 ر.ي", completeHtml, StringComparison.Ordinal);
        Assert.Contains("سالم علي", completeHtml, StringComparison.Ordinal);
        Assert.Contains("موافقة ذاتية", completeHtml, StringComparison.Ordinal);

        // 2) Missing session is distinct from zero-order completed
        var missingHtml = await RenderReportsAsync(CreateDailyReport(sessionExists: false, FinancialCompletenessStatus.MissingSession));
        Assert.Contains("لا توجد جلسة يومية لهذا التاريخ", missingHtml, StringComparison.Ordinal);
        Assert.Contains("جلسة مفقودة وليست جلسة مكتملة بلا طلبات", missingHtml, StringComparison.Ordinal);

        // 3) Zero-order completed session
        var zeroOrderHtml = await RenderReportsAsync(CreateDailyReport(sessionExists: true, FinancialCompletenessStatus.ZeroOrderCompleted));
        Assert.Contains("مكتملة بلا طلبات", zeroOrderHtml, StringComparison.Ordinal);

        // 4) Audit logs readable diff rendering
        var auditHtml = await RenderAuditLogsAsync(new AuditLogDto(
            44, Guid.NewGuid(), "مدير مسند", AuditActorType.User,
            "DailySessionCompleted", "DailySession", "10",
            "{\"status\":\"Exported\"}", "{\"status\":\"Completed\",\"deliveryFee\":1000}",
            DateTimeOffset.UtcNow));
        Assert.Contains("إتمام جلسة يومية", auditHtml, StringComparison.Ordinal);
        Assert.Contains("جلسة يومية", auditHtml, StringComparison.Ordinal);
        Assert.Contains("رسوم التوصيل: 1000", auditHtml, StringComparison.Ordinal);

        // 5) Route authorization
        var ticketStore = _webFactory.Services.GetRequiredService<IServerAuthTicketStore>();

        using var adminClient = CreateCookieClient();
        var adminCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser([RoleNames.Admin]), "admin-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/admin/reports");
        await adminClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(adminCode)}");
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/admin/reports")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/admin/audit-logs")).StatusCode);

        using var empClient = CreateCookieClient();
        var empCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser([RoleNames.Employee]), "emp-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/employee");
        await empClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(empCode)}");

        foreach (var route in new[] { "/admin/reports", "/admin/audit-logs" })
        {
            var denied = await empClient.GetAsync(route);
            Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
            Assert.Contains("/auth/access-denied", denied.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static async Task<string> RenderReportsAsync(DailyFinancialReportDto dailyReport)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<NavigationManager>(new TestNavManager("https://localhost:7076/admin/reports"));
        services.AddSingleton<IReportsApiClient>(new FakeReportsClient(dailyReport));

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        return await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await htmlRenderer.RenderComponentAsync<Reports>(ParameterView.Empty);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });
    }

    private static async Task<string> RenderAuditLogsAsync(AuditLogDto entry)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IAuditLogsApiClient>(new FakeAuditLogsClient(entry));

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        return await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await htmlRenderer.RenderComponentAsync<AuditLogs>(ParameterView.Empty);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });
    }

    private HttpClient CreateCookieClient() =>
        _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    private static (ReportsApiClient Reports, AuditLogsApiClient Audit) CreateClients(StubHttpMessageHandler handler)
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

        return (new ReportsApiClient(apiClient), new AuditLogsApiClient(apiClient));
    }

    private static CurrentUserDto CreateUser(IReadOnlyList<string> roles) =>
        new(Guid.NewGuid(), "admin", "مسؤول مسند", "777000111", null, Gender.Male, roles, true, false);

    private static DailyFinancialReportDto CreateDailyReport(bool sessionExists, FinancialCompletenessStatus completeness)
    {
        if (!sessionExists)
        {
            return new DailyFinancialReportDto(
                new DateOnly(2026, 12, 6), false, null, null, null,
                0, 0, 0, 0m, 0m, 0m, 0m, 0m, null, null, null, 0, 0, 0m,
                completeness, 0m, 0m, "YER", []);
        }

        if (completeness == FinancialCompletenessStatus.ZeroOrderCompleted)
        {
            return new DailyFinancialReportDto(
                new DateOnly(2026, 12, 6), true, 11, DailySessionStatus.Completed, "مطعم الشرق",
                10, 0, 10, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0, 0, 0m,
                completeness, 0m, 0m, "YER", []);
        }

        return new DailyFinancialReportDto(
            new DateOnly(2026, 12, 6), true, 10, DailySessionStatus.Completed, "مطعم الشرق",
            10, 4, 6, 22000m, 20000m, 2000m, 2000m, 0m, 1000m, 21000m, 23000m, 0, 1, 1500m,
            completeness, 0m, 0m, "YER",
            [new DailyFinancialOrderLineDto(25, Guid.NewGuid(), "سالم علي", 2, true, 6500m, 5000m, 1500m, ExcessPaymentStatus.Paid, 1500m, 0m)]);
    }

    private static HttpResponseMessage JsonResponse<T>(HttpStatusCode status, T value) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(value, ContractJsonSerializerOptions.Default),
                Encoding.UTF8,
                "application/json")
        };

    private sealed class FakeReportsClient(DailyFinancialReportDto dailyReport) : IReportsApiClient
    {
        public Task<ApiResult<DailyFinancialReportDto>> GetDailyFinancialAsync(DateOnly businessDate, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<DailyFinancialReportDto>.Success(dailyReport));

        public Task<ApiResult<PeriodFinancialReportDto>> GetPeriodFinancialAsync(PeriodFinancialReportQueryDto query, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<PagedResponseDto<EmployeeParticipationReportItemDto>>> GetEmployeeParticipationAsync(EmployeeParticipationQueryDto query, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();
    }

    private sealed class FakeAuditLogsClient(AuditLogDto entry) : IAuditLogsApiClient
    {
        public Task<ApiResult<PagedResponseDto<AuditLogDto>>> GetAuditLogsAsync(AuditLogsQueryDto query, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<PagedResponseDto<AuditLogDto>>.Success(
                PagedResponseDto<AuditLogDto>.Create([entry], 1, 20, 1)));
    }

    private sealed class SingleFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    private sealed class TestNavManager : NavigationManager
    {
        public TestNavManager(string currentUri) => Initialize("https://localhost:7076/", currentUri);
        protected override void NavigateToCore(string uri, NavigationOptions options) { }
    }
}
