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
using MasnadFood.Core.Contracts.Employees;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.Pages.Administration;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Admin;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Errors;
using MosnadFood.Web.Services.Navigation;

namespace MosnadFood.WebTests;

public sealed class EmployeesManagementTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _webFactory;

    public EmployeesManagementTests(WebApplicationFactory<Program> webFactory)
    {
        _webFactory = webFactory;
    }

    [Fact]
    public void EmployeeModels_ValidateCreateEditResetAndFilters()
    {
        var create = EmployeeEditorModel.CreateNew();
        create.FullName = " سارة خالد ";
        create.UserName = " sara.khalid ";
        create.PhoneNumber = " 777222333 ";
        create.Role = RoleNames.Employee;
        create.TemporaryPassword = "short";

        var results = new List<ValidationResult>();
        Assert.False(Validator.TryValidateObject(create, new ValidationContext(create), results, true));
        Assert.Contains(results, r => r.MemberNames.Contains(nameof(EmployeeEditorModel.TemporaryPassword)));

        create.TemporaryPassword = "123456";
        Assert.False(Validator.TryValidateObject(create, new ValidationContext(create), [], true));

        create.TemporaryPassword = "١٢٣٤٥٦٧";
        Assert.False(Validator.TryValidateObject(create, new ValidationContext(create), [], true));

        create.TemporaryPassword = "1234567";
        Assert.True(Validator.TryValidateObject(create, new ValidationContext(create), [], true));
        var createDto = create.ToCreateRequest();
        Assert.Equal("سارة خالد", createDto.FullName);
        Assert.Null(createDto.Email);

        var edit = EmployeeEditorModel.FromDetail(CreateDetail(Guid.NewGuid(), "ahmad", "أحمد علي", RoleNames.Admin, true));
        Assert.True(edit.IsEdit);
        Assert.True(Validator.TryValidateObject(edit, new ValidationContext(edit), [], true));

        var reset = new ResetEmployeePasswordModel { NewTemporaryPassword = "كلمة١٢٣٤" };
        Assert.False(Validator.TryValidateObject(reset, new ValidationContext(reset), [], true));

        reset.NewTemporaryPassword = "7777777";
        Assert.True(Validator.TryValidateObject(reset, new ValidationContext(reset), [], true));

        var filters = new EmployeeFilterState { Search = "  ali ", Role = RoleNames.Admin, IsActiveFilter = "true" };
        var query = filters.ToQueryDto();
        Assert.Equal("ali", query.Search);
        Assert.True(query.IsActive);
        Assert.Equal(RoleNames.Admin, query.Role);
    }

    [Fact]
    public async Task EmployeesApiClient_CoversAllSixEndpointsAndDomainErrors()
    {
        var targetId = Guid.NewGuid();
        var summary = new EmployeeSummaryDto(targetId, "ali", "علي حسن", "777111222", null, Gender.Male, RoleNames.Employee, true, true, DateTimeOffset.UtcNow);
        var detail = CreateDetail(targetId, "ali", "علي حسن", RoleNames.Employee, true);
        var capturedRequests = new List<(HttpMethod Method, string PathAndQuery)>();

        var handler = new StubHttpMessageHandler((request, _) =>
        {
            capturedRequests.Add((request.Method, request.RequestUri!.PathAndQuery));

            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith("/employees", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.OK, PagedResponseDto<EmployeeSummaryDto>.Create([summary], 1, 15, 1));
            }

            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith($"/employees/{targetId:D}", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.OK, detail);
            }

            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith("/employees", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.Created, detail);
            }

            if (request.Method == HttpMethod.Put && request.RequestUri.AbsolutePath.EndsWith($"/employees/{targetId:D}", StringComparison.Ordinal))
            {
                return ProblemResponse(409, ApiErrorCodeCatalog.LastAdminProtection);
            }

            if (request.Method == HttpMethod.Patch && request.RequestUri.AbsolutePath.EndsWith($"/employees/{targetId:D}/status", StringComparison.Ordinal))
            {
                return JsonResponse(HttpStatusCode.OK, detail with { IsActive = false });
            }

            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith($"/employees/{targetId:D}/reset-password", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var client = CreateEmployeesClient(handler, Guid.NewGuid());

        var paged = await client.GetPagedAsync(new EmployeesQueryDto(Search: "علي", IsActive: true, Role: RoleNames.Employee, Page: 1, PageSize: 15));
        Assert.True(paged.IsSuccess);
        Assert.Single(paged.Value!.Items);

        var fetched = await client.GetByIdAsync(targetId);
        Assert.True(fetched.IsSuccess);

        var created = await client.CreateAsync(new CreateEmployeeRequestDto("علي حسن", "ali", "777111222", null, Gender.Male, RoleNames.Employee, "TempPass1!"));
        Assert.True(created.IsSuccess);

        var lastAdminBlocked = await client.UpdateAsync(targetId, new UpdateEmployeeRequestDto("علي حسن", "ali", "777111222", null, Gender.Male, RoleNames.Employee));
        Assert.True(lastAdminBlocked.IsFailure);
        Assert.Equal(ApiErrorCodeCatalog.LastAdminProtection, lastAdminBlocked.Error!.ErrorCode);

        var statusChanged = await client.SetStatusAsync(targetId, new SetEmployeeStatusRequestDto(false));
        Assert.True(statusChanged.IsSuccess);
        Assert.False(statusChanged.Value!.IsActive);

        var resetResult = await client.ResetPasswordAsync(targetId, new ResetEmployeePasswordRequestDto("TempPass2!"));
        Assert.True(resetResult.IsSuccess);

        Assert.Equal(6, capturedRequests.Count);
        Assert.Contains(capturedRequests, r => r.Method == HttpMethod.Get && r.PathAndQuery.Contains("isActive=true"));
    }

    [Fact]
    public async Task EmployeesPage_RendersDirectoryDisablesSelfRestrictionsAndEnforcesRouteAuth()
    {
        var empNav = PortalNavigationRegistry.AdminGroups
            .SelectMany(g => g.Items)
            .Single(i => i.Key == "admin-employees");
        Assert.True(empNav.IsImplemented);

        var currentAdminId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var items = new List<EmployeeSummaryDto>
        {
            new(currentAdminId, "admin.me", "المسؤول الحالي", "777000111", "admin@mosnad.test", Gender.Male, RoleNames.Admin, true, false, DateTimeOffset.UtcNow),
            new(otherUserId, "sara.m", "سارة محمد", "777000222", null, Gender.Female, RoleNames.Employee, true, true, DateTimeOffset.UtcNow)
        };

        var services = new ServiceCollection();
        services.AddLogging();
        var session = new CircuitAuthSessionAccessor();
        session.SetSession(new LoginResponseDto("admin-jwt", DateTimeOffset.UtcNow.AddMinutes(30), false, CreateUser(currentAdminId, [RoleNames.Admin])));
        services.AddSingleton<IAuthSessionAccessor>(session);
        services.AddSingleton<IEmployeesApiClient>(new FakeEmployeesClient(items));

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        var html = await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await htmlRenderer.RenderComponentAsync<Employees>(ParameterView.Empty);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });

        Assert.Contains("المسؤول الحالي", html, StringComparison.Ordinal);
        Assert.Contains("أنت", html, StringComparison.Ordinal);
        Assert.Contains("سارة محمد", html, StringComparison.Ordinal);
        Assert.Contains("مؤقتة", html, StringComparison.Ordinal);

        // Route authorization verification
        var ticketStore = _webFactory.Services.GetRequiredService<IServerAuthTicketStore>();

        using var adminClient = CreateCookieClient();
        var adminCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser(currentAdminId, [RoleNames.Admin]), "admin-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/admin/employees");
        await adminClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(adminCode)}");
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/admin/employees")).StatusCode);

        using var empClient = CreateCookieClient();
        var empCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser(otherUserId, [RoleNames.Employee]), "emp-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/employee");
        await empClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(empCode)}");
        var empResp = await empClient.GetAsync("/admin/employees");
        Assert.Equal(HttpStatusCode.Redirect, empResp.StatusCode);
        Assert.Contains("/auth/access-denied", empResp.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private HttpClient CreateCookieClient() =>
        _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    private static EmployeesApiClient CreateEmployeesClient(StubHttpMessageHandler handler, Guid currentUserId)
    {
        var session = new CircuitAuthSessionAccessor();
        session.SetSession(new LoginResponseDto("admin-jwt", DateTimeOffset.UtcNow.AddMinutes(30), false, CreateUser(currentUserId, [RoleNames.Admin])));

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

        return new EmployeesApiClient(apiClient);
    }

    private static CurrentUserDto CreateUser(Guid id, IReadOnlyList<string> roles) =>
        new(id, "user", "مستخدم اختبار", "777000111", null, Gender.Male, roles, true, false);

    private static EmployeeDetailDto CreateDetail(Guid id, string userName, string fullName, string role, bool isActive) =>
        new(id, userName, fullName, "777111222", null, Gender.Male, role, isActive, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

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
            "Error",
            statusCode,
            null,
            "/api/v1/employees",
            errorCode,
            "trace-emp");

        return new HttpResponseMessage((HttpStatusCode)statusCode)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(problem, ContractJsonSerializerOptions.Default),
                Encoding.UTF8,
                "application/problem+json")
        };
    }

    private sealed class FakeEmployeesClient(IReadOnlyList<EmployeeSummaryDto> items) : IEmployeesApiClient
    {
        public Task<ApiResult<PagedResponseDto<EmployeeSummaryDto>>> GetPagedAsync(EmployeesQueryDto query, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<PagedResponseDto<EmployeeSummaryDto>>.Success(
                PagedResponseDto<EmployeeSummaryDto>.Create(items, query.Page, query.PageSize, items.Count)));

        public Task<ApiResult<EmployeeDetailDto>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<EmployeeDetailDto>> CreateAsync(CreateEmployeeRequestDto request, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<EmployeeDetailDto>> UpdateAsync(Guid id, UpdateEmployeeRequestDto request, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult<EmployeeDetailDto>> SetStatusAsync(Guid id, SetEmployeeStatusRequestDto request, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();

        public Task<ApiResult> ResetPasswordAsync(Guid id, ResetEmployeePasswordRequestDto request, CancellationToken cancellationToken = default) =>
            throw new NotImplementedException();
    }

    private sealed class SingleFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responder(request, cancellationToken));
    }
}
