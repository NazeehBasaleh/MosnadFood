using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using MasnadFood.Api.Features.Menu;
using MasnadFood.Api.Infrastructure.Media;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Menu;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Manages restaurant food categories and employee-facing category visibility.
/// </summary>
[ApiController]
[Route("api/v1/food-categories")]
public sealed class FoodCategoriesController(
    IFoodCategoriesService categoriesService,
    ICurrentUserService currentUserService,
    IOptions<ImageStorageOptions> imageStorageOptions) : ControllerBase
{
    /// <summary>
    /// Lists food categories. Inactive categories are returned only when requested by an administrator.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = SecurityPolicies.AuthenticatedActiveUser)]
    [ProducesResponseType(typeof(IReadOnlyList<FoodCategoryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<FoodCategoryDto>>> GetAll(
        [FromQuery] bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        var result = await categoriesService.GetAllAsync(includeInactive, currentUserService.IsAdmin, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Creates a new active food category.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(FoodCategoryDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<FoodCategoryDto>> Create(
        [FromBody] CreateFoodCategoryRequestDto request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.GetRequiredUserId();
        var created = await categoriesService.CreateAsync(actorId, request, cancellationToken);
        return Created($"/api/v1/food-categories/{created.Id}", created);
    }

    /// <summary>
    /// Renames an existing food category.
    /// </summary>
    [HttpPut("{id:int}")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(FoodCategoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<FoodCategoryDto>> Update(
        int id,
        [FromBody] UpdateFoodCategoryRequestDto request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.GetRequiredUserId();
        var updated = await categoriesService.UpdateAsync(actorId, id, request, cancellationToken);
        return Ok(updated);
    }

    /// <summary>
    /// Activates or deactivates a food category without physical deletion or modifying historical orders.
    /// </summary>
    [HttpPatch("{id:int}/status")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(FoodCategoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FoodCategoryDto>> SetStatus(
        int id,
        [FromBody] SetFoodCategoryStatusRequestDto request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.GetRequiredUserId();
        var updated = await categoriesService.SetStatusAsync(actorId, id, request, cancellationToken);
        return Ok(updated);
    }

    /// <summary>
    /// Uploads or replaces the category image (JPEG, PNG, or WebP, max 5 MB), cropped and optimized to 900x600 WebP.
    /// </summary>
    [HttpPut("{id:int}/image")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MenuImageUploadRequestHelper.MaxMultipartRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MenuImageUploadRequestHelper.MaxMultipartRequestBytes)]
    [ProducesResponseType(typeof(FoodCategoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    public async Task<ActionResult<FoodCategoryDto>> UploadImage(
        int id,
        [FromForm] IFormFile? file,
        [FromForm] double? cropX = null,
        [FromForm] double? cropY = null,
        [FromForm] double? cropWidth = null,
        [FromForm] double? cropHeight = null,
        CancellationToken cancellationToken = default)
    {
        var validated = MenuImageUploadRequestHelper.ValidateRequiredFile(file, imageStorageOptions.Value.MaxFileSizeBytes);
        var crop = MenuImageUploadRequestHelper.BuildCropRegion(cropX, cropY, cropWidth, cropHeight);
        var actorId = currentUserService.GetRequiredUserId();

        await using var stream = validated.OpenReadStream();
        var updated = await categoriesService.SetImageAsync(actorId, id, stream, validated.ContentType, crop, cancellationToken);
        return Ok(updated);
    }

    /// <summary>
    /// Removes the category image and deletes the stored file after transaction commit.
    /// </summary>
    [HttpDelete("{id:int}/image")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(FoodCategoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FoodCategoryDto>> RemoveImage(
        int id,
        CancellationToken cancellationToken = default)
    {
        var actorId = currentUserService.GetRequiredUserId();
        var updated = await categoriesService.RemoveImageAsync(actorId, id, cancellationToken);
        return Ok(updated);
    }
}
