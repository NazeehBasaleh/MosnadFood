using MasnadFood.Core.Contracts.Menu;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

public sealed class FoodCategoriesApiClient(IApiClient apiClient) : IFoodCategoriesApiClient
{
    public Task<ApiResult<IReadOnlyList<FoodCategoryDto>>> GetAllAsync(
        bool includeInactive = true,
        CancellationToken cancellationToken = default)
    {
        var url = new QueryStringBuilder()
            .Add("includeInactive", includeInactive)
            .BuildUrl("food-categories");

        return apiClient.GetAsync<IReadOnlyList<FoodCategoryDto>>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<FoodCategoryDto>> CreateAsync(
        CreateFoodCategoryRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostAsync<CreateFoodCategoryRequestDto, FoodCategoryDto>(
            "food-categories",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<FoodCategoryDto>> UpdateAsync(
        int id,
        UpdateFoodCategoryRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PutAsync<UpdateFoodCategoryRequestDto, FoodCategoryDto>(
            $"food-categories/{id}",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<FoodCategoryDto>> SetStatusAsync(
        int id,
        SetFoodCategoryStatusRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PatchAsync<SetFoodCategoryStatusRequestDto, FoodCategoryDto>(
            $"food-categories/{id}/status",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public async Task<ApiResult<FoodCategoryDto>> UploadImageAsync(
        int id,
        MenuImageUploadPayload image,
        CancellationToken cancellationToken = default)
    {
        using var multipart = MenuImageMultipartFactory.Build(image);
        return await apiClient.PutMultipartAsync<FoodCategoryDto>(
            $"food-categories/{id}/image",
            multipart,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<FoodCategoryDto>> RemoveImageAsync(
        int id,
        CancellationToken cancellationToken = default) =>
        apiClient.DeleteAsync<FoodCategoryDto>(
            $"food-categories/{id}/image",
            requiresAuthentication: true,
            cancellationToken);
}
