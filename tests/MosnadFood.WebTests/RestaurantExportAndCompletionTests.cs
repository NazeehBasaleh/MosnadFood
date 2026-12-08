using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Headers;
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
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.Pages.Administration;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Admin;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Errors;
using MosnadFood.Web.Services.Navigation;

namespace MosnadFood.WebTests;

public sealed class RestaurantExportAndCompletionTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _webFactory;

    public RestaurantExportAndCompletionTests(WebApplicationFactory<Program> webFactory)
    {
        _webFactory = webFactory;
    }

    [Fact]
    public void CompletionModels_ValidateDeliveryFeeConfirmationsRowVersionAndZeroOrderInvariants()
    {
        var session = CreateSessionDetail(
            DailySessionStatus.Exported,
            confirmedOrdersCount: 4,
            pendingApprovalsCount: 0,
            unpaidExcessCount: 0,
            totalMealCost: 22000m,
            totalCompanyFoodShare: 20000m);

        var form = NormalSessionCompletionFormModel.FromSession(session, "YER");
        form.DeliveryFeeText = "-10";
        form.ReceiptConfirmed = false;
        form.RestaurantSettlementConfirmed = false;

        var invalidResults = new List<ValidationResult>();
        Assert.False(Validator.TryValidateObject(form, new ValidationContext(form), invalidResults, true));
        Assert.Equal(3, invalidResults.Count);

        form.DeliveryFeeText = "500.123";
        form.ReceiptConfirmed = true;
        form.RestaurantSettlementConfirmed = true;
        Assert.False(Validator.TryValidateObject(form, new ValidationContext(form), [], true));

        form.DeliveryFeeText = "500.50";
        Assert.True(Validator.TryValidateObject(form, new ValidationContext(form), [], true));
        Assert.Equal(20500.50m, form.PreviewCompanyTotalCost);
        Assert.Equal(22500.50m, form.PreviewGrandTotal);

        var normalReq = form.ToRequest();
        Assert.Equal(DailySessionCompletionMode.Normal, normalReq.CompletionMode);
        Assert.Equal(500.50m, normalReq.DeliveryFee);
        Assert.True(normalReq.ReceiptConfirmed);
        Assert.True(normalReq.RestaurantSettlementConfirmed);
        Assert.Equal("AAAAAAAAF9E=", normalReq.RowVersion);

        var zeroOrderReq = DailySessionSettlementRules.CreateZeroOrderRequest("AAAAAAAAF9E=");
        Assert.Equal(DailySessionCompletionMode.ZeroOrder, zeroOrderReq.CompletionMode);
        Assert.Equal(0m, zeroOrderReq.DeliveryFee);
        Assert.Null(zeroOrderReq.ReceiptConfirmed);
        Assert.Null(zeroOrderReq.RestaurantSettlementConfirmed);
        Assert.Equal("AAAAAAAAF9E=", zeroOrderReq.RowVersion);
        Assert.True(Validator.TryValidateObject(zeroOrderReq, new ValidationContext(zeroOrderReq), [], true));
    }

    [Fact]
    public async Task SettlementApiClient_CoversAllFourEndpointsAndDomainBlocks()
    {
        var previewDto = CreatePreviewDto(DailySessionStatus.Closed, canExport: true, pendingApprovals: 0, confirmedOrders: 4);
        var completedDto = CreateSessionDetail(
            DailySessionStatus.Completed,
            confirmedOrdersCount: 4,
            pendingApprovalsCount: 0,
            unpaidExcessCount: 0,
            deliveryFee: 1000m,
            companyTotalCost: 21000m,
            grandTotal: 23000m);

        var pdfBytes = "%PDF-1.7\n%MosnadFood\n%%EOF"u8.ToArray();
        var calls = new List<string>();
        string? capturedExportBody = null;

        var handler = new StubHttpMessageHandler(async (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            calls.Add($"{request.Method}:{path}");

            if (path.EndsWith("/daily-sessions/10/export/preview", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.OK, previewDto);
            }

            if (path.EndsWith("/daily-sessions/10/export", StringComparison.Ordinal))
            {
                capturedExportBody = await request.Content!.ReadAsStringAsync();
                return PdfResponse(pdfBytes, "mosnad-food-restaurant-order-2026-12-06.pdf");
            }

            if (path.EndsWith("/daily-sessions/11/export", StringComparison.Ordinal))
            {
                return ProblemResponse(409, ApiErrorCodeCatalog.SessionExportBlockedPendingApprovals);
            }

            if (path.EndsWith("/daily-sessions/10/export/pdf", StringComparison.Ordinal))
            {
                return PdfResponse(pdfBytes, "mosnad-food-restaurant-order-2026-12-06.pdf");
            }

            if (path.EndsWith("/daily-sessions/10/complete", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.OK, completedDto);
            }

            if (path.EndsWith("/daily-sessions/12/complete", StringComparison.Ordinal))
            {
                return ProblemResponse(409, ApiErrorCodeCatalog.SessionCompletionBlockedUnpaidExcess);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var client = CreateSettlementClient(handler);

        var preview = await client.GetExportPreviewAsync(10);
        Assert.True(preview.IsSuccess);
        Assert.Single(preview.Value!.AggregatedItems);

        var exported = await client.ExportSessionPdfAsync(10, new ConcurrencyCommandDto("AAAAAAAAF9E="));
        Assert.True(exported.IsSuccess);
        Assert.Equal("mosnad-food-restaurant-order-2026-12-06.pdf", exported.Value!.FileName);
        Assert.Equal(pdfBytes, exported.Value.Content);
        Assert.Contains("\"rowVersion\":\"AAAAAAAAF9E=\"", capturedExportBody, StringComparison.Ordinal);

        var exportBlocked = await client.ExportSessionPdfAsync(11, new ConcurrencyCommandDto("AAAAAAAAF9E="));
        Assert.True(exportBlocked.IsFailure);
        Assert.Equal(ApiErrorCodeCatalog.SessionExportBlockedPendingApprovals, exportBlocked.Error!.ErrorCode);

        var historical = await client.DownloadExportedPdfAsync(10);
        Assert.True(historical.IsSuccess);
        Assert.Equal(pdfBytes, historical.Value!.Content);

        var completed = await client.CompleteSessionAsync(
            10,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 1000m, "AAAAAAAAF9E="));
        Assert.True(completed.IsSuccess);
        Assert.Equal(DailySessionStatus.Completed, completed.Value!.Status);
        Assert.Equal(23000m, completed.Value.GrandTotal);

        var completionBlocked = await client.CompleteSessionAsync(
            12,
            new CompleteDailySessionRequestDto(DailySessionCompletionMode.Normal, true, true, 0m, "AAAAAAAAF9E="));
        Assert.True(completionBlocked.IsFailure);
        Assert.Equal(ApiErrorCodeCatalog.SessionCompletionBlockedUnpaidExcess, completionBlocked.Error!.ErrorCode);

        Assert.Equal(6, calls.Count);
    }

    [Fact]
    public async Task SettlementUi_EnforcesPendingApprovalsUnpaidExcessZeroOrderAndAdminAuth()
    {
        // Navigation active resolution for /admin/sessions/{id}/settlement
        var (title, group) = PortalNavigationRegistry.ResolveAdminPageMeta("/admin/sessions/10/settlement");
        Assert.Equal("الجلسات والطلبات", title);
        Assert.Equal("التشغيل اليومي", group);

        // 1) Pending approvals block export
        var pendingApprovalSession = CreateSessionDetail(
            DailySessionStatus.Closed, confirmedOrdersCount: 4, pendingApprovalsCount: 2, unpaidExcessCount: 0, canExport: false);
        var pendingApprovalPreview = CreatePreviewDto(DailySessionStatus.Closed, canExport: false, pendingApprovals: 2, confirmedOrders: 4);
        var pendingHtml = await RenderPanelAsync(pendingApprovalSession, pendingApprovalPreview);
        Assert.Contains("التصدير محظور بانتظار الاعتمادات", pendingHtml, StringComparison.Ordinal);
        Assert.Contains("نصف شواية", pendingHtml, StringComparison.Ordinal);

        // 2) Unpaid excess blocks normal completion
        var unpaidSession = CreateSessionDetail(
            DailySessionStatus.Exported, confirmedOrdersCount: 4, pendingApprovalsCount: 0, unpaidExcessCount: 1,
            totalOutstandingExcess: 1500m, canCompleteNormal: false, exportedAtUtc: DateTimeOffset.UtcNow);
        var exportedPreview = CreatePreviewDto(DailySessionStatus.Exported, canExport: false, pendingApprovals: 0, confirmedOrders: 4);
        var unpaidHtml = await RenderPanelAsync(unpaidSession, exportedPreview);
        Assert.Contains("إتمام الجلسة محظور لوجود زيادات غير محصّلة", unpaidHtml, StringComparison.Ordinal);
        Assert.Contains("تنزيل ملف PDF التاريخي", unpaidHtml, StringComparison.Ordinal);

        // 3) Zero-order closed session supports zero-order completion without historical PDF download
        var zeroOrderSession = CreateSessionDetail(
            DailySessionStatus.Closed, confirmedOrdersCount: 0, pendingApprovalsCount: 0, unpaidExcessCount: 0,
            totalMealCost: 0m, totalCompanyFoodShare: 0m, canExport: false, canCompleteZeroOrder: true);
        var zeroPreview = CreatePreviewDto(DailySessionStatus.Closed, canExport: false, pendingApprovals: 0, confirmedOrders: 0, items: []);
        var zeroHtml = await RenderPanelAsync(zeroOrderSession, zeroPreview);
        Assert.Contains("إتمام جلسة بلا طلبات", zeroHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("تنزيل ملف PDF التاريخي", zeroHtml, StringComparison.Ordinal);

        // 4) Completed normal session shows server-authoritative totals and historical PDF download
        var completedSession = CreateSessionDetail(
            DailySessionStatus.Completed, confirmedOrdersCount: 4, pendingApprovalsCount: 0, unpaidExcessCount: 0,
            deliveryFee: 1000m, companyTotalCost: 21000m, grandTotal: 23000m,
            exportedAtUtc: DateTimeOffset.UtcNow, completedAtUtc: DateTimeOffset.UtcNow);
        var completedHtml = await RenderPanelAsync(completedSession, exportedPreview);
        Assert.Contains("23,000 ر.ي", completedHtml, StringComparison.Ordinal);
        Assert.Contains("21,000 ر.ي", completedHtml, StringComparison.Ordinal);
        Assert.Contains("تنزيل ملف PDF التاريخي", completedHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("mf-alert", completedHtml, StringComparison.Ordinal);

        // 5) Route authorization
        var ticketStore = _webFactory.Services.GetRequiredService<IServerAuthTicketStore>();

        using var adminClient = CreateCookieClient();
        var adminCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser([RoleNames.Admin]), "admin-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/admin/sessions/10/settlement");
        await adminClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(adminCode)}");
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/admin/sessions/10/settlement")).StatusCode);

        using var empClient = CreateCookieClient();
        var empCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser([RoleNames.Employee]), "emp-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/employee");
        await empClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(empCode)}");
        var denied = await empClient.GetAsync("/admin/sessions/10/settlement");
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
        Assert.Contains("/auth/access-denied", denied.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string> RenderPanelAsync(
        DailySessionDetailDto session,
        DailySessionExportPreviewDto preview)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<NavigationManager>(new TestNavManager());
        services.AddSingleton<IAdminDailyOrdersApiClient>(new FakeOrdersClient(session));
        services.AddSingleton<IDailySessionSettlementApiClient>(new FakeSettlementClient(preview, session));
        services.AddSingleton<IBrowserFileDownloader>(new NoopDownloader());

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        return await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(SessionSettlementPanel.Session)] = session
            });

            var output = await htmlRenderer.RenderComponentAsync<SessionSettlementPanel>(parameters);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });
    }

    private HttpClient CreateCookieClient() =>
        _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    private static DailySessionSettlementApiClient CreateSettlementClient(StubHttpMessageHandler handler)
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

        return new DailySessionSettlementApiClient(apiClient);
    }

    private static CurrentUserDto CreateUser(IReadOnlyList<string> roles) =>
        new(Guid.NewGuid(), "admin", "مسؤول مسند", "777000111", null, Gender.Male, roles, true, false);

    private static DailySessionDetailDto CreateSessionDetail(
        DailySessionStatus status,
        int confirmedOrdersCount,
        int pendingApprovalsCount,
        int unpaidExcessCount,
        decimal totalMealCost = 22000m,
        decimal totalCompanyFoodShare = 20000m,
        decimal totalOutstandingExcess = 0m,
        decimal? deliveryFee = null,
        decimal? companyTotalCost = null,
        decimal? grandTotal = null,
        bool canExport = false,
        bool canCompleteNormal = false,
        bool canCompleteZeroOrder = false,
        DateTimeOffset? exportedAtUtc = null,
        DateTimeOffset? completedAtUtc = null) =>
        new(10, new DateOnly(2026, 12, 6), status, "مطعم الشرق",
            5000m, 2000m, new TimeOnly(8, 30), new TimeOnly(10, 50), deliveryFee,
            confirmedOrdersCount, confirmedOrdersCount, pendingApprovalsCount,
            1, 0, 0, unpaidExcessCount, 0,
            totalMealCost, totalCompanyFoodShare, totalOutstandingExcess, 0m, totalOutstandingExcess,
            companyTotalCost, grandTotal,
            canExport, canCompleteNormal, canCompleteZeroOrder,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            exportedAtUtc, exportedAtUtc.HasValue ? Guid.NewGuid() : null,
            completedAtUtc, completedAtUtc.HasValue ? Guid.NewGuid() : null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "AAAAAAAAF9E=");

    private static DailySessionExportPreviewDto CreatePreviewDto(
        DailySessionStatus status,
        bool canExport,
        int pendingApprovals,
        int confirmedOrders,
        IReadOnlyList<ExportAggregatedItemDto>? items = null) =>
        new(10, new DateOnly(2026, 12, 6), status, "مطعم الشرق",
            confirmedOrders, pendingApprovals, confirmedOrders > 0 ? 22000m : 0m,
            canExport, null, "YER",
            items ?? [new ExportAggregatedItemDto(5, "نصف شواية", "صحن", 5500m, 4, 22000m)]);

    private static HttpResponseMessage JsonResponse<T>(HttpStatusCode status, T value) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(value, ContractJsonSerializerOptions.Default),
                Encoding.UTF8,
                "application/json")
        };

    private static HttpResponseMessage PdfResponse(byte[] bytes, string fileName)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(bytes)
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
        {
            FileName = fileName
        };
        return response;
    }

    private static HttpResponseMessage ProblemResponse(int statusCode, string errorCode)
    {
        var problem = new ApiProblemDetails(
            $"https://mosnadfood.local/errors/{errorCode.ToLowerInvariant()}",
            "Error", statusCode, null, "/api/v1/daily-sessions", errorCode, "trace-settle");

        return new HttpResponseMessage((HttpStatusCode)statusCode)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(problem, ContractJsonSerializerOptions.Default),
                Encoding.UTF8,
                "application/problem+json")
        };
    }

    private sealed class FakeOrdersClient(DailySessionDetailDto detail) : IAdminDailyOrdersApiClient
    {
        public Task<ApiResult<CurrentDailySessionDto>> GetCurrentSessionAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<PagedResponseDto<DailySessionSummaryDto>>> GetSessionsAsync(DailySessionsQueryDto query, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<DailySessionDetailDto>> GetSessionByIdAsync(int dailySessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<DailySessionDetailDto>.Success(detail));
        public Task<ApiResult<PagedResponseDto<OrderSummaryDto>>> GetOrdersAsync(AdminOrdersQueryDto query, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<OrderDetailDto>> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class FakeSettlementClient(
        DailySessionExportPreviewDto preview,
        DailySessionDetailDto detail) : IDailySessionSettlementApiClient
    {
        public Task<ApiResult<DailySessionExportPreviewDto>> GetExportPreviewAsync(int dailySessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<DailySessionExportPreviewDto>.Success(preview));

        public Task<ApiResult<BinaryFileResponse>> ExportSessionPdfAsync(int dailySessionId, ConcurrencyCommandDto request, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<BinaryFileResponse>> DownloadExportedPdfAsync(int dailySessionId, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<DailySessionDetailDto>> CompleteSessionAsync(int dailySessionId, CompleteDailySessionRequestDto request, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<DailySessionDetailDto>.Success(detail));
    }

    private sealed class NoopDownloader : IBrowserFileDownloader
    {
        public Task DownloadAsync(BinaryFileResponse file, CancellationToken cancellationToken = default) => Task.CompletedTask;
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
        public TestNavManager() => Initialize("https://localhost:7076/", "https://localhost:7076/admin/sessions/10/settlement");
        protected override void NavigateToCore(string uri, NavigationOptions options) { }
    }
}
