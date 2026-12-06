using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MasnadFood.Api.Features.Menu;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Menu;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Manages menu items, pricing, availability, archiving (AD-05), and employee-facing active menu reads.
/// </summary>
[ApiController]
[Route("api/v1/food-items")]
public sealed class FoodItemsController(
    IFoodItemsService itemsService,
    ICurrentUserService currentUserService) : ControllerBase
{
    /// <summary>
    /// Lists food items with pagination, filtering, and sorting scoped by caller role.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = SecurityPolicies.AuthenticatedActiveUser)]
    [ProducesResponseType(typeof(PagedResponseDto<FoodItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResponseDto<FoodItemDto>>> GetPaged(
        [FromQuery] FoodItemsQueryDto query,
        CancellationToken cancellationToken)
    {
        var result = await itemsService.GetPagedAsync(query, currentUserService.IsAdmin, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Returns the employee-facing grouped active menu (active categories + available non-archived items only).
    /// </summary>
    [HttpGet("menu")]
    [Authorize(Policy = SecurityPolicies.AuthenticatedActiveUser)]
    [ProducesResponseType(typeof(ActiveMenuResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<ActiveMenuResponseDto>> GetActiveMenu(CancellationToken cancellationToken)
    {
        var menu = await itemsService.GetActiveMenuAsync(cancellationToken);
        return Ok(menu);
    }

    /// <summary>
    /// Returns food item details. Unavailable, archived, or inactive-category items are hidden from non-administrators.
    /// </summary>
    [HttpGet("{id:int}")]
    [Authorize(Policy = SecurityPolicies.AuthenticatedActiveUser)]
    [ProducesResponseType(typeof(FoodItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<FoodItemDto>> GetById(int id, CancellationToken cancellationToken)
    {
        var item = await itemsService.GetByIdAsync(id, currentUserService.IsAdmin, cancellationToken);
        return Ok(item);
    }

    /// <summary>
    /// Creates a new food item under an existing category.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(FoodItemDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<FoodItemDto>> Create(
        [FromBody] CreateFoodItemRequestDto request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.GetRequiredUserId();
        var created = await itemsService.CreateAsync(actorId, request, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    /// <summary>
    /// Updates FoodCategoryId, Name, and Unit for a non-archived food item (AD-05). Price and status remain unchanged.
    /// </summary>
    [HttpPut("{id:int}")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(FoodItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<FoodItemDto>> Update(
        int id,
        [FromBody] UpdateFoodItemRequestDto request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.GetRequiredUserId();
        var updated = await itemsService.UpdateAsync(actorId, id, request, cancellationToken);
        return Ok(updated);
    }

    /// <summary>
    /// Updates the unit price of a non-archived food item without altering historical order snapshots.
    /// </summary>
    [HttpPatch("{id:int}/price")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(FoodItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<FoodItemDto>> UpdatePrice(
        int id,
        [FromBody] UpdateFoodItemPriceRequestDto request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.GetRequiredUserId();
        var updated = await itemsService.UpdatePriceAsync(actorId, id, request, cancellationToken);
        return Ok(updated);
    }

    /// <summary>
    /// Toggles temporary availability of a non-archived food item.
    /// </summary>
    [HttpPatch("{id:int}/availability")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(FoodItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<FoodItemDto>> SetAvailability(
        int id,
        [FromBody] SetFoodItemAvailabilityRequestDto request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.GetRequiredUserId();
        var updated = await itemsService.SetAvailabilityAsync(actorId, id, request, cancellationToken);
        return Ok(updated);
    }

    /// <summary>
    /// Permanently archives a food item (IsArchived = true, IsAvailable = false) while preserving historical references.
    /// </summary>
    [HttpPost("{id:int}/archive")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(FoodItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<FoodItemDto>> Archive(
        int id,
        [FromBody] ConcurrencyCommandDto request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.GetRequiredUserId();
        var archived = await itemsService.ArchiveAsync(actorId, id, request, cancellationToken);
        return Ok(archived);
    }
}
