using MasnadFood.Core.Contracts.Menu;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

/// <summary>
/// Typed API client covering all four <c>api/v1/food-categories</c> endpoints.
/// </summary>
public interface IFoodCategoriesApiClient
{
    Task<ApiResult<IReadOnlyList<FoodCategoryDto>>> GetAllAsync(
        bool includeInactive = true,
        CancellationToken cancellationToken = default);

    Task<ApiResult<FoodCategoryDto>> CreateAsync(
        CreateFoodCategoryRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<FoodCategoryDto>> UpdateAsync(
        int id,
        UpdateFoodCategoryRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<FoodCategoryDto>> SetStatusAsync(
        int id,
        SetFoodCategoryStatusRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<FoodCategoryDto>> UploadImageAsync(
        int id,
        MenuImageUploadPayload image,
        CancellationToken cancellationToken = default);

    Task<ApiResult<FoodCategoryDto>> RemoveImageAsync(
        int id,
        CancellationToken cancellationToken = default);
}
