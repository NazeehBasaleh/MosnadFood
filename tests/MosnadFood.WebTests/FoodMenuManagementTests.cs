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
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.Pages.Administration;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Admin;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;
using MosnadFood.Web.Services.Errors;
using MosnadFood.Web.Services.Navigation;

namespace MosnadFood.WebTests;

public sealed class FoodMenuManagementTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _webFactory;

    public FoodMenuManagementTests(WebApplicationFactory<Program> webFactory)
    {
        _webFactory = webFactory;
    }

    [Fact]
    public void MenuFormModels_ValidateCategoryCreateDetailsPriceAndFilters()
    {
        var cat = FoodCategoryEditorModel.CreateNew();
        cat.Name = "   ";
        Assert.False(Validator.TryValidateObject(cat, new ValidationContext(cat), [], true));
        cat.Name = "  المشويات ";
        Assert.True(Validator.TryValidateObject(cat, new ValidationContext(cat), [], true));
        Assert.Equal("المشويات", cat.ToCreateRequest().Name);

        var create = new FoodItemCreateModel
        {
            FoodCategoryId = 1,
            Name = "كبسة دجاج",
            Unit = "صحن",
            PriceText = "0",
            IsAvailable = true
        };
        Assert.False(Validator.TryValidateObject(create, new ValidationContext(create), [], true));

        create.PriceText = "3200.50";
        Assert.True(Validator.TryValidateObject(create, new ValidationContext(create), [], true));
        Assert.Equal(3200.50m, create.ToRequest().Price);

        var dto = CreateItem(10, "كبسة دجاج", 3200m, isAvailable: true, isArchived: false);
        var details = FoodItemDetailsEditModel.FromDto(dto);
        Assert.Equal(dto.RowVersion, details.ToRequest().RowVersion);

        var price = FoodItemPriceModel.FromDto(dto);
        price.NewPriceText = "-10";
        Assert.False(Validator.TryValidateObject(price, new ValidationContext(price), [], true));
        price.NewPriceText = "3500";
        Assert.True(Validator.TryValidateObject(price, new ValidationContext(price), [], true));
        Assert.Equal(3500m, price.ToRequest().NewPrice);
        Assert.Equal(dto.RowVersion, price.ToRequest().RowVersion);

        var filters = new FoodItemFilterState { CategoryIdFilter = "2", Search = " دجاج ", AvailabilityFilter = "true", IncludeArchived = true };
        var q = filters.ToQueryDto();
        Assert.Equal(2, q.CategoryId);
        Assert.Equal("دجاج", q.Search);
        Assert.True(q.IsAvailable);
        Assert.True(q.IncludeArchived);
    }

    [Fact]
    public async Task MenuClients_CoverAllTwelveEndpointsAndConcurrencyConflicts()
    {
        var category = new FoodCategoryDto(1, "مشويات", true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        var item = CreateItem(5, "نصف شواية", 2500m, isAvailable: true, isArchived: false);
        var activeMenu = new ActiveMenuResponseDto([new(1, "مشويات", [new(5, "نصف شواية", "صحن", 2500m)])], "YER");
        var calls = new List<(HttpMethod Method, string Path)>();

        var handler = new StubHttpMessageHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            calls.Add((request.Method, path));

            if (path.EndsWith("/food-categories", StringComparison.Ordinal))
            {
                return request.Method == HttpMethod.Get
                    ? JsonResponse(HttpStatusCode.OK, (IReadOnlyList<FoodCategoryDto>)[category])
                    : JsonResponse(HttpStatusCode.Created, category);
            }

            if (path.EndsWith("/food-categories/1", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, category with { Name = "مشويات فاخرة" });

            if (path.EndsWith("/food-categories/1/status", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, category with { IsActive = false });

            if (path.EndsWith("/food-items/menu", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, activeMenu);

            if (path.EndsWith("/food-items", StringComparison.Ordinal))
            {
                return request.Method == HttpMethod.Get
                    ? JsonResponse(HttpStatusCode.OK, PagedResponseDto<FoodItemDto>.Create([item], 1, 15, 1))
                    : JsonResponse(HttpStatusCode.Created, item);
            }

            if (path.EndsWith("/food-items/5", StringComparison.Ordinal))
            {
                return request.Method == HttpMethod.Get
                    ? JsonResponse(HttpStatusCode.OK, item)
                    : ProblemResponse(409, ApiErrorCodeCatalog.ConcurrencyConflict);
            }

            if (path.EndsWith("/food-items/5/price", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, item with { Price = 2800m });

            if (path.EndsWith("/food-items/5/availability", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, item with { IsAvailable = false });

            if (path.EndsWith("/food-items/5/archive", StringComparison.Ordinal))
                return JsonResponse(HttpStatusCode.OK, item with { IsArchived = true, IsAvailable = false });

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var (catClient, itemClient) = CreateMenuClients(handler);

        Assert.True((await catClient.GetAllAsync()).IsSuccess);
        Assert.True((await catClient.CreateAsync(new CreateFoodCategoryRequestDto("مشويات"))).IsSuccess);
        Assert.True((await catClient.UpdateAsync(1, new UpdateFoodCategoryRequestDto("مشويات فاخرة"))).IsSuccess);
        Assert.False((await catClient.SetStatusAsync(1, new SetFoodCategoryStatusRequestDto(false))).Value!.IsActive);

        Assert.True((await itemClient.GetPagedAsync(new FoodItemsQueryDto())).IsSuccess);
        Assert.True((await itemClient.GetActiveMenuAsync()).IsSuccess);
        Assert.True((await itemClient.GetByIdAsync(5)).IsSuccess);
        Assert.True((await itemClient.CreateAsync(new CreateFoodItemRequestDto(1, "نصف شواية", "صحن", 2500m, true))).IsSuccess);

        var conflict = await itemClient.UpdateAsync(5, new UpdateFoodItemRequestDto(1, "نصف شواية", "صحن", "AAAAAAAAF9E="));
        Assert.True(conflict.IsFailure);
        Assert.True(conflict.Error!.IsConcurrencyConflict);

        Assert.Equal(2800m, (await itemClient.UpdatePriceAsync(5, new UpdateFoodItemPriceRequestDto(2800m, "AAAAAAAAF9E="))).Value!.Price);
        Assert.False((await itemClient.SetAvailabilityAsync(5, new SetFoodItemAvailabilityRequestDto(false, "AAAAAAAAF9E="))).Value!.IsAvailable);
        Assert.True((await itemClient.ArchiveAsync(5, new ConcurrencyCommandDto("AAAAAAAAF9E="))).Value!.IsArchived);

        Assert.Equal(12, calls.Count);
    }

    [Fact]
    public async Task MenuPage_DistinguishesAvailableUnavailableArchivedAndEnforcesAdminRoute()
    {
        var menuItem = PortalNavigationRegistry.AdminGroups
            .SelectMany(g => g.Items)
            .Single(i => i.Key == "admin-menu");
        Assert.True(menuItem.IsImplemented);

        IReadOnlyList<FoodCategoryDto> categories = [new(1, "مشويات", true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)];
        IReadOnlyList<FoodItemDto> items =
        [
            CreateItem(1, "صنف متاح", 2500m, isAvailable: true, isArchived: false),
            CreateItem(2, "صنف متوقف مؤقتاً", 3000m, isAvailable: false, isArchived: false),
            CreateItem(3, "صنف مؤرشف تاريخي", 2000m, isAvailable: false, isArchived: true)
        ];

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IFoodCategoriesApiClient>(new FakeCategoriesClient(categories));
        services.AddSingleton<IFoodItemsApiClient>(new FakeItemsClient(items));

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        var html = await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await htmlRenderer.RenderComponentAsync<Menu>(ParameterView.Empty);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });

        Assert.Contains("صنف متاح", html, StringComparison.Ordinal);
        Assert.Contains("صنف متوقف مؤقتاً", html, StringComparison.Ordinal);
        Assert.Contains("غير متوفر مؤقتاً", html, StringComparison.Ordinal);
        Assert.Contains("صنف مؤرشف تاريخي", html, StringComparison.Ordinal);
        Assert.Contains("مؤرشف نهائياً", html, StringComparison.Ordinal);
        Assert.Contains("مؤرشف (للقراءة فقط)", html, StringComparison.Ordinal);

        var ticketStore = _webFactory.Services.GetRequiredService<IServerAuthTicketStore>();

        using var adminClient = CreateCookieClient();
        var adminCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser([RoleNames.Admin]), "admin-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/admin/menu");
        await adminClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(adminCode)}");
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/admin/menu")).StatusCode);

        using var empClient = CreateCookieClient();
        var empCode = ticketStore.CreatePendingHandoff(
            new AuthSessionState(CreateUser([RoleNames.Employee]), "emp-jwt", DateTimeOffset.UtcNow.AddMinutes(30)),
            "/employee");
        await empClient.GetAsync($"/auth/session/establish?code={Uri.EscapeDataString(empCode)}");
        var denied = await empClient.GetAsync("/admin/menu");
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
        Assert.Contains("/auth/access-denied", denied.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private HttpClient CreateCookieClient() =>
        _webFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    private static (FoodCategoriesApiClient Categories, FoodItemsApiClient Items) CreateMenuClients(StubHttpMessageHandler handler)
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

        return (new FoodCategoriesApiClient(apiClient), new FoodItemsApiClient(apiClient));
    }

    private static CurrentUserDto CreateUser(IReadOnlyList<string> roles) =>
        new(Guid.NewGuid(), "admin", "مسؤول مسند", "777000111", null, Gender.Male, roles, true, false);

    private static FoodItemDto CreateItem(int id, string name, decimal price, bool isAvailable, bool isArchived) =>
        new(id, 1, "مشويات", true, name, "صحن", price, isAvailable, isArchived, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "AAAAAAAAF9E=");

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
            "/api/v1/food-items",
            errorCode,
            "trace-menu");

        return new HttpResponseMessage((HttpStatusCode)statusCode)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(problem, ContractJsonSerializerOptions.Default),
                Encoding.UTF8,
                "application/problem+json")
        };
    }

    private sealed class FakeCategoriesClient(IReadOnlyList<FoodCategoryDto> categories) : IFoodCategoriesApiClient
    {
        public Task<ApiResult<IReadOnlyList<FoodCategoryDto>>> GetAllAsync(bool includeInactive = true, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<IReadOnlyList<FoodCategoryDto>>.Success(categories));

        public Task<ApiResult<FoodCategoryDto>> CreateAsync(CreateFoodCategoryRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<FoodCategoryDto>> UpdateAsync(int id, UpdateFoodCategoryRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<FoodCategoryDto>> SetStatusAsync(int id, SetFoodCategoryStatusRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<FoodCategoryDto>> UploadImageAsync(int id, MenuImageUploadPayload image, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<FoodCategoryDto>> RemoveImageAsync(int id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    private sealed class FakeItemsClient(IReadOnlyList<FoodItemDto> items) : IFoodItemsApiClient
    {
        public Task<ApiResult<PagedResponseDto<FoodItemDto>>> GetPagedAsync(FoodItemsQueryDto query, CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<PagedResponseDto<FoodItemDto>>.Success(
                PagedResponseDto<FoodItemDto>.Create(items, query.Page, query.PageSize, items.Count)));

        public Task<ApiResult<ActiveMenuResponseDto>> GetActiveMenuAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ApiResult<ActiveMenuResponseDto>.Success(new ActiveMenuResponseDto([], "YER")));

        public Task<ApiResult<FoodItemDto>> GetByIdAsync(int id, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<FoodItemDto>> CreateAsync(CreateFoodItemRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<FoodItemDto>> UpdateAsync(int id, UpdateFoodItemRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<FoodItemDto>> UpdatePriceAsync(int id, UpdateFoodItemPriceRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<FoodItemDto>> SetAvailabilityAsync(int id, SetFoodItemAvailabilityRequestDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<FoodItemDto>> ArchiveAsync(int id, ConcurrencyCommandDto request, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<FoodItemDto>> UploadImageAsync(int id, string rowVersion, MenuImageUploadPayload image, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ApiResult<FoodItemDto>> RemoveImageAsync(int id, string rowVersion, CancellationToken cancellationToken = default) => throw new NotImplementedException();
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
