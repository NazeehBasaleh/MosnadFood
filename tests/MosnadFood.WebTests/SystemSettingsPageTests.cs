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
using Microsoft.JSInterop;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.SystemSettings;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Components.Pages.Administration;
using MosnadFood.Web.Services.Admin;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Errors;
using MosnadFood.Web.Services.Navigation;

namespace MosnadFood.WebTests;

public sealed class SystemSettingsPageTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _webFactory;

    public SystemSettingsPageTests(WebApplicationFactory<Program> webFactory)
    {
        _webFactory = webFactory;
    }

    [Fact]
    public void SystemSettingsFormModel_PreservesNullVsZeroExcessAndDetectsUnsavedChanges()
    {
        var nullExcessDto = CreateDto(allowedExcess: null);
        var modelWithNull = SystemSettingsFormModel.FromDto(nullExcessDto);

        Assert.Null(modelWithNull.AllowedBudgetExcessText);
        Assert.False(modelWithNull.HasUnsavedChanges(nullExcessDto));
        Assert.Null(modelWithNull.ToUpdateRequest().AllowedBudgetExcess);

        modelWithNull.AllowedBudgetExcessText = "0";
        Assert.True(modelWithNull.HasUnsavedChanges(nullExcessDto));
        Assert.Equal(0m, modelWithNull.ToUpdateRequest().AllowedBudgetExcess);

        var zeroExcessDto = CreateDto(allowedExcess: 0m);
        var modelWithZero = SystemSettingsFormModel.FromDto(zeroExcessDto);
        Assert.Equal("0", modelWithZero.AllowedBudgetExcessText);
        Assert.False(modelWithZero.HasUnsavedChanges(zeroExcessDto));
        Assert.Equal(0m, modelWithZero.ToUpdateRequest().AllowedBudgetExcess);

        modelWithZero.AllowedBudgetExcessText = "";
        Assert.True(modelWithZero.HasUnsavedChanges(zeroExcessDto));
        Assert.Null(modelWithZero.ToUpdateRequest().AllowedBudgetExcess);
    }

    [Fact]
    public void SystemSettingsFormModel_ValidatesBudgetExcessAndOpeningClosingOrder()
    {
        var dto = CreateDto(allowedExcess: 1500m);
        var model = SystemSettingsFormModel.FromDto(dto);
        model.DailyBudgetText = "0";
        model.AllowedBudgetExcessText = "-5";
        model.OpeningTimeText = "11:00";
        model.ClosingTimeText = "10:50";

        var results = new List<ValidationResult>();
        var isValid = Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true);

        Assert.False(isValid);
        Assert.Contains(results, r => r.MemberNames.Contains(nameof(SystemSettingsFormModel.DailyBudgetText)));
        Assert.Contains(results, r => r.MemberNames.Contains(nameof(SystemSettingsFormModel.AllowedBudgetExcessText)));
        Assert.Contains(results, r => r.MemberNames.Contains(nameof(SystemSettingsFormModel.OpeningTimeText)));
    }

    [Fact]
    public async Task SystemSettingsApiClient_HandlesGetPutAndRowVersionConflict()
    {
        var initialDto = CreateDto(allowedExcess: 0m, rowVersion: "AAAAAAAAF9E=");
        string? putPayload = null;

        var handler = new StubHttpMessageHandler(async (request, _) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        JsonSerializer.Serialize(initialDto, ContractJsonSerializerOptions.Default),
                        Encoding.UTF8,
                        "application/json")
                };
            }

            putPayload = await request.Content!.ReadAsStringAsync();
            var conflict = new ApiProblemDetails(
                "https://mosnadfood.local/errors/concurrency-conflict",
                "Conflict",
                409,
                "RowVersion stale",
                "/api/v1/system-settings",
                ApiErrorCodeCatalog.ConcurrencyConflict,
                "trace-settings-409");

            return new HttpResponseMessage(HttpStatusCode.Conflict)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(conflict, ContractJsonSerializerOptions.Default),
                    Encoding.UTF8,
                    "application/problem+json")
            };
        });

        var client = CreateSettingsClient(handler);
        var fetched = await client.GetAsync();
        Assert.True(fetched.IsSuccess);
        Assert.Equal(0m, fetched.Value!.AllowedBudgetExcess);

        var model = SystemSettingsFormModel.FromDto(fetched.Value);
        var updateResult = await client.UpdateAsync(model.ToUpdateRequest());

        Assert.NotNull(putPayload);
        Assert.Contains("\"allowedBudgetExcess\":0", putPayload, StringComparison.Ordinal);
        Assert.Contains("\"rowVersion\":\"AAAAAAAAF9E=\"", putPayload, StringComparison.Ordinal);
        Assert.True(updateResult.IsFailure);
        Assert.True(updateResult.Error!.IsConcurrencyConflict);
    }

    [Fact]
    public async Task SettingsPage_RendersThreeSectionsAndEnforcesAdminRouteAccess()
    {
        var settingsItem = PortalNavigationRegistry.AdminGroups
            .SelectMany(g => g.Items)
            .Single(i => i.Key == "admin-settings");
        Assert.True(settingsItem.IsImplemented);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<NavigationManager>(new TestNavigationManager());
        services.AddSingleton<IJSRuntime>(new NoopJsRuntime());
        services.AddSingleton<ISystemSettingsApiClient>(new FakeSettingsClient(CreateDto(allowedExcess: 2000m)));

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        var html = await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await htmlRenderer.RenderComponentAsync<Settings>(ParameterView.Empty);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });

        Assert.Contains("معلومات الشركة والمطعم", html, StringComparison.Ordinal);
        Assert.Contains("الميزانية اليومية والحد المسموح للزيادة", html, StringComparison.Ordinal);
        Assert.Contains("أوقات الفتح والإغلاق", html, StringComparison.Ordinal);
        Assert.Contains("لا تؤثر على أي جلسة مفتوحة حالياً", html, StringComparison.Ordinal);

        // Route authorization verification
        var ticketStore = _webFactory.Services.GetRequiredService<IServerAuthTicketStore>();

        using var adminClient = CreateCookieClient();
        var adminCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser(["Admin"]), "admin-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/admin/settings");
        await adminClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(adminCode)}");
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/admin/settings")).StatusCode);

        using var empClient = CreateCookieClient();
        var empCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser(["Employee"]), "emp-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/employee");
        await empClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(empCode)}");
        var empResp = await empClient.GetAsync("/admin/settings");
        Assert.Equal(HttpStatusCode.Redirect, empResp.StatusCode);
        Assert.Contains("/auth/access-denied", empResp.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private HttpClient CreateCookieClient() =>
        _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    private static SystemSettingsApiClient CreateSettingsClient(StubHttpMessageHandler handler)
    {
        var session = new CircuitAuthSessionAccessor();
        session.SetSession(new LoginResponseDto(
            "admin-jwt",
            DateTimeOffset.UtcNow.AddMinutes(30),
            false,
            CreateUser(["Admin"])));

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

        return new SystemSettingsApiClient(apiClient);
    }

    private static SystemSettingDto CreateDto(decimal? allowedExcess, string rowVersion = "AAAAAAAAF9E=") =>
        new(
            Id: 1,
            CompanyName: "مسند",
            RestaurantName: "مطعم الشرق",
            RestaurantPhone: "777111222",
            DailyBudget: 5000m,
            AllowedBudgetExcess: allowedExcess,
            OpeningTime: new TimeOnly(8, 30),
            ClosingTime: new TimeOnly(10, 50),
            TimeZoneId: "Asia/Aden",
            CurrencyCode: "YER",
            IsConfigured: true,
            UpdatedAtUtc: DateTimeOffset.UtcNow,
            RowVersion: rowVersion);

    private static CurrentUserDto CreateUser(IReadOnlyList<string> roles) =>
        new(Guid.NewGuid(), "admin", "مسؤول مسند", "777000111", null, Gender.Male, roles, true, false);

    private sealed class FakeSettingsClient(SystemSettingDto dto) : ISystemSettingsApiClient
    {
        public Task<ApiResult<SystemSettingDto>> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<SystemSettingDto>.Success(dto));

        public Task<ApiResult<SystemSettingDto>> UpdateAsync(
            UpdateSystemSettingRequestDto request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<SystemSettingDto>.Success(dto));
    }

    private sealed class SingleFactory(HttpClient client) : IHttpClientFactory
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

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager() => Initialize("https://localhost:7076/", "https://localhost:7076/admin/settings");

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
        }
    }

    private sealed class NoopJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            ValueTask.FromResult<TValue>(default!);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            ValueTask.FromResult<TValue>(default!);
    }
}
