using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.Employee;
using MosnadFood.Web.Components.Pages.Administration;
using MosnadFood.Web.Components.UI.DataDisplay;
using MosnadFood.Web.Components.UI.Forms;
using MosnadFood.Web.Configuration;
using MosnadFood.Web.Services.Admin;
using MosnadFood.Web.Services.Api;
using MosnadFood.Web.Services.Auth;

namespace MosnadFood.WebTests;

public sealed class MenuImagesWebTests
{
    [Fact]
    public async Task MenuClients_UploadAndRemoveImagesWithMultipartCropAndRowVersion()
    {
        var catDto = new FoodCategoryDto(1, "مشويات", true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "https://api.example.test/api/v1/media/categories/abc.webp");
        var itemDto = new FoodItemDto(5, 1, "مشويات", true, "نصف شواية", "صحن", 2500m, true, false,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "AAAAAAAAB9E=", "https://api.example.test/api/v1/media/items/xyz.webp");

        var calls = new List<(HttpMethod Method, string PathAndQuery, string? BodyText)>();
        var handler = new StubHttpMessageHandler(async (request, _) =>
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync();
            calls.Add((request.Method, request.RequestUri!.PathAndQuery, body));

            if (request.RequestUri.AbsolutePath.EndsWith("/food-categories/1/image", StringComparison.Ordinal))
            {
                return request.Method == HttpMethod.Put
                    ? JsonResponse(HttpStatusCode.OK, catDto)
                    : JsonResponse(HttpStatusCode.OK, catDto with { ImageUrl = null });
            }

            if (request.RequestUri.AbsolutePath.EndsWith("/food-items/5/image", StringComparison.Ordinal))
            {
                return request.Method == HttpMethod.Put
                    ? JsonResponse(HttpStatusCode.OK, itemDto)
                    : JsonResponse(HttpStatusCode.OK, itemDto with { ImageUrl = null });
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var (catClient, itemClient) = CreateMenuClients(handler);
        var payload = new MenuImageUploadPayload([1, 2, 3], "meal.png", "image/png", 0.1, 0.2, 0.7, 0.6);

        var catUp = await catClient.UploadImageAsync(1, payload);
        Assert.True(catUp.IsSuccess);
        Assert.Equal(catDto.ImageUrl, catUp.Value!.ImageUrl);
        Assert.Contains("cropWidth", calls[0].BodyText, StringComparison.Ordinal);

        var catRm = await catClient.RemoveImageAsync(1);
        Assert.True(catRm.IsSuccess);
        Assert.Null(catRm.Value!.ImageUrl);

        var itemUp = await itemClient.UploadImageAsync(5, "AAAAAAAAF9E=", payload);
        Assert.True(itemUp.IsSuccess);
        Assert.Equal(itemDto.ImageUrl, itemUp.Value!.ImageUrl);
        Assert.Contains("AAAAAAAAF9E=", calls[2].BodyText, StringComparison.Ordinal);

        var itemRm = await itemClient.RemoveImageAsync(5, "AAAAAAAAB9E=");
        Assert.True(itemRm.IsSuccess);
        Assert.Null(itemRm.Value!.ImageUrl);
        Assert.Contains("rowVersion=", calls[3].PathAndQuery, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MenuImageFoodCardImageUploadAndAdminTable_RenderMinimalCardsLazy3x2AndPlaceholder()
    {
        // 1) MenuImage with URL vs placeholder
        var imgWithUrl = await RenderAsync<MenuImage>(new Dictionary<string, object?>
        {
            [nameof(MenuImage.ImageUrl)] = "/api/v1/media/items/sample.webp",
            [nameof(MenuImage.Alt)] = "شواية"
        }, includeApiOptions: true);
        Assert.Contains("mf-media-frame", imgWithUrl, StringComparison.Ordinal);
        Assert.Contains("loading=\"lazy\"", imgWithUrl, StringComparison.Ordinal);
        Assert.Contains("https://api.example.test/api/v1/media/items/sample.webp", imgWithUrl, StringComparison.Ordinal);

        var imgPlaceholder = await RenderAsync<MenuImage>(new Dictionary<string, object?>
        {
            [nameof(MenuImage.ImageUrl)] = null,
            [nameof(MenuImage.Alt)] = "بدون صورة"
        });
        Assert.Contains("mf-media-frame__placeholder", imgPlaceholder, StringComparison.Ordinal);

        // 2) ImageUpload renders 3:2 viewport, progress, replace/remove
        var uploadHtml = await RenderAsync<ImageUpload>(new Dictionary<string, object?>
        {
            [nameof(ImageUpload.Label)] = "صورة الصنف",
            [nameof(ImageUpload.CurrentImageUrl)] = "https://api.example.test/api/v1/media/items/sample.webp",
            [nameof(ImageUpload.ImmediateUpload)] = true,
            [nameof(ImageUpload.IsUploading)] = true,
            [nameof(ImageUpload.UploadProgress)] = 65
        });
        Assert.Contains("استبدال الصورة", uploadHtml, StringComparison.Ordinal);
        Assert.Contains("إزالة الصورة", uploadHtml, StringComparison.Ordinal);
        Assert.Contains("65%", uploadHtml, StringComparison.Ordinal);

        // 3) Minimal FoodCard: image + name + price + quantity controls (no extra unit clutter)
        var cardHtml = await RenderAsync<FoodCard>(new Dictionary<string, object?>
        {
            [nameof(FoodCard.Item)] = new MenuFoodItemDto(5, "نصف شواية", "صحن", 2500m, "https://api.example.test/api/v1/media/items/sample.webp"),
            [nameof(FoodCard.CurrencyCode)] = "YER",
            [nameof(FoodCard.Quantity)] = 0
        });
        Assert.Contains("نصف شواية", cardHtml, StringComparison.Ordinal);
        Assert.Contains("2,500 ر.ي", cardHtml, StringComparison.Ordinal);
        Assert.Contains("إضافة للسلة", cardHtml, StringComparison.Ordinal);
        Assert.Contains("loading=\"lazy\"", cardHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("الوحدة:", cardHtml, StringComparison.Ordinal);

        // 4) Admin Menu renders compact 3:2 thumbnails in DataTable
        var cat = new FoodCategoryDto(1, "مشويات", true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "https://api.example.test/api/v1/media/categories/c.webp");
        var item = new FoodItemDto(5, 1, "مشويات", true, "نصف شواية", "صحن", 2500m, true, false,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "AAAAAAAAF9E=", "https://api.example.test/api/v1/media/items/i.webp");
        var menuPageHtml = await RenderAdminMenuAsync([cat], [item]);
        Assert.Contains("mf-media-frame--sm", menuPageHtml, StringComparison.Ordinal);
        Assert.Contains("https://api.example.test/api/v1/media/items/i.webp", menuPageHtml, StringComparison.Ordinal);
    }

    private static async Task<string> RenderAsync<TComponent>(
        Dictionary<string, object?> parameters,
        bool includeApiOptions = false)
        where TComponent : IComponent
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IJSRuntime>(new NoopJsRuntime());
        if (includeApiOptions)
        {
            services.AddSingleton(Options.Create(new ApiClientOptions
            {
                BaseUrl = "https://api.example.test/api/v1",
                TimeoutSeconds = 30,
                PdfTimeoutSeconds = 90
            }));
        }

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        return await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await htmlRenderer.RenderComponentAsync<TComponent>(ParameterView.FromDictionary(parameters));
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });
    }

    private static async Task<string> RenderAdminMenuAsync(
        IReadOnlyList<FoodCategoryDto> categories,
        IReadOnlyList<FoodItemDto> items)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IJSRuntime>(new NoopJsRuntime());
        services.AddSingleton<IFoodCategoriesApiClient>(new FakeCategoriesClient(categories));
        services.AddSingleton<IFoodItemsApiClient>(new FakeItemsClient(items));

        await using var provider = services.BuildServiceProvider();
        await using var htmlRenderer = new HtmlRenderer(provider, NullLoggerFactory.Instance);

        return await htmlRenderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await htmlRenderer.RenderComponentAsync<Menu>(ParameterView.Empty);
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });
    }

    private static (FoodCategoriesApiClient Categories, FoodItemsApiClient Items) CreateMenuClients(StubHttpMessageHandler handler)
    {
        var session = new CircuitAuthSessionAccessor();
        session.SetSession(new LoginResponseDto(
            "admin-jwt",
            DateTimeOffset.UtcNow.AddMinutes(30),
            false,
            new CurrentUserDto(Guid.NewGuid(), "admin", "مدير", "777000111", null, Gender.Male, [RoleNames.Admin], true, false)));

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

    private static HttpResponseMessage JsonResponse<T>(HttpStatusCode status, T value) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(value, ContractJsonSerializerOptions.Default),
                Encoding.UTF8,
                "application/json")
        };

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
            Task.FromResult(ApiResult<PagedResponseDto<FoodItemDto>>.Success(PagedResponseDto<FoodItemDto>.Create(items, query.Page, query.PageSize, items.Count)));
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
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    private sealed class NoopJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }
}
