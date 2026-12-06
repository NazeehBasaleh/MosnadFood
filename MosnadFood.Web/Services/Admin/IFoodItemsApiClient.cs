using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Menu;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

/// <summary>
/// Typed API client covering all eight <c>api/v1/food-items</c> endpoints.
/// </summary>
public interface IFoodItemsApiClient
{
    Task<ApiResult<PagedResponseDto<FoodItemDto>>> GetPagedAsync(
        FoodItemsQueryDto query,
        CancellationToken cancellationToken = default);

    Task<ApiResult<ActiveMenuResponseDto>> GetActiveMenuAsync(
        CancellationToken cancellationToken = default);

    Task<ApiResult<FoodItemDto>> GetByIdAsync(
        int id,
        CancellationToken cancellationToken = default);

    Task<ApiResult<FoodItemDto>> CreateAsync(
        CreateFoodItemRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<FoodItemDto>> UpdateAsync(
        int id,
        UpdateFoodItemRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<FoodItemDto>> UpdatePriceAsync(
        int id,
        UpdateFoodItemPriceRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<FoodItemDto>> SetAvailabilityAsync(
        int id,
        SetFoodItemAvailabilityRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<FoodItemDto>> ArchiveAsync(
        int id,
        ConcurrencyCommandDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<FoodItemDto>> UploadImageAsync(
        int id,
        string rowVersion,
        MenuImageUploadPayload image,
        CancellationToken cancellationToken = default);

    Task<ApiResult<FoodItemDto>> RemoveImageAsync(
        int id,
        string rowVersion,
        CancellationToken cancellationToken = default);
}
