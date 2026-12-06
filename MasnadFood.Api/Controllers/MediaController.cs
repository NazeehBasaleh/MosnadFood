using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MasnadFood.Api.Infrastructure.Media;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Serves processed, immutable WebP menu category and food item images from persistent storage
/// without exposing filesystem layout or directory browsing.
/// </summary>
[ApiController]
[Route("api/v1/media")]
public sealed class MediaController(IImageStorageService imageStorageService) : ControllerBase
{
    [HttpGet("{folder}/{fileName}")]
    [AllowAnonymous]
    [DisableRateLimiting]
    [ResponseCache(Duration = 31536000, Location = ResponseCacheLocation.Any, NoStore = false)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetImage(
        string folder,
        string fileName,
        CancellationToken cancellationToken)
    {
        var relativePath = $"{folder}/{fileName}";
        if (!LocalDiskImageStorageService.IsSafeRelativeImagePath(relativePath))
        {
            return NotFound();
        }

        var stream = await imageStorageService.TryOpenReadAsync(relativePath, cancellationToken);
        if (stream is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        return File(stream, "image/webp");
    }
}
