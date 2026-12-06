using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Menu;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

public sealed class FoodItemsApiClient(IApiClient apiClient) : IFoodItemsApiClient
{
    public Task<ApiResult<PagedResponseDto<FoodItemDto>>> GetPagedAsync(
        FoodItemsQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var url = new QueryStringBuilder()
            .Add("categoryId", query.CategoryId)
            .Add("search", query.Search)
            .Add("isAvailable", query.IsAvailable)
            .Add("includeArchived", query.IncludeArchived)
            .Add("page", query.Page)
            .Add("pageSize", query.PageSize)
            .Add("sortBy", query.SortBy)
            .AddEnum("sortDirection", (SortDirection?)query.SortDirection)
            .BuildUrl("food-items");

        return apiClient.GetAsync<PagedResponseDto<FoodItemDto>>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<ActiveMenuResponseDto>> GetActiveMenuAsync(
        CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<ActiveMenuResponseDto>(
            "food-items/menu",
            requiresAuthentication: true,
            cancellationToken);

    public Task<ApiResult<FoodItemDto>> GetByIdAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<FoodItemDto>(
            $"food-items/{id}",
            requiresAuthentication: true,
            cancellationToken);

    public Task<ApiResult<FoodItemDto>> CreateAsync(
        CreateFoodItemRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostAsync<CreateFoodItemRequestDto, FoodItemDto>(
            "food-items",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<FoodItemDto>> UpdateAsync(
        int id,
        UpdateFoodItemRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PutAsync<UpdateFoodItemRequestDto, FoodItemDto>(
            $"food-items/{id}",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<FoodItemDto>> UpdatePriceAsync(
        int id,
        UpdateFoodItemPriceRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PatchAsync<UpdateFoodItemPriceRequestDto, FoodItemDto>(
            $"food-items/{id}/price",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<FoodItemDto>> SetAvailabilityAsync(
        int id,
        SetFoodItemAvailabilityRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PatchAsync<SetFoodItemAvailabilityRequestDto, FoodItemDto>(
            $"food-items/{id}/availability",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<FoodItemDto>> ArchiveAsync(
        int id,
        ConcurrencyCommandDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostAsync<ConcurrencyCommandDto, FoodItemDto>(
            $"food-items/{id}/archive",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public async Task<ApiResult<FoodItemDto>> UploadImageAsync(
        int id,
        string rowVersion,
        MenuImageUploadPayload image,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rowVersion);
        using var multipart = MenuImageMultipartFactory.Build(image, rowVersion);
        return await apiClient.PutMultipartAsync<FoodItemDto>(
            $"food-items/{id}/image",
            multipart,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<FoodItemDto>> RemoveImageAsync(
        int id,
        string rowVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rowVersion);
        var url = new QueryStringBuilder()
            .Add("rowVersion", rowVersion)
            .BuildUrl($"food-items/{id}/image");

        return apiClient.DeleteAsync<FoodItemDto>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }
}
