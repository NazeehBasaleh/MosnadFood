using Microsoft.Extensions.Options;

namespace MasnadFood.Api.Infrastructure.Media;

public interface IImageUrlResolver
{
    string? Resolve(string? relativeImagePath);
}

public sealed class MenuImageUrlResolver(
    IOptions<ImageStorageOptions> optionsAccessor,
    IHttpContextAccessor httpContextAccessor) : IImageUrlResolver
{
    public string? Resolve(string? relativeImagePath)
    {
        if (string.IsNullOrWhiteSpace(relativeImagePath) ||
            !LocalDiskImageStorageService.IsSafeRelativeImagePath(relativeImagePath))
        {
            return null;
        }

        var publicBase = optionsAccessor.Value.PublicBaseUrl?.Trim().TrimEnd('/');
        if (!string.IsNullOrWhiteSpace(publicBase))
        {
            return $"{publicBase}/api/v1/media/{relativeImagePath}";
        }

        var request = httpContextAccessor.HttpContext?.Request;
        if (request is not null && request.Host.HasValue)
        {
            var pathBase = request.PathBase.HasValue ? request.PathBase.Value!.TrimEnd('/') : string.Empty;
            return $"{request.Scheme}://{request.Host.Value}{pathBase}/api/v1/media/{relativeImagePath}";
        }

        return $"/api/v1/media/{relativeImagePath}";
    }
}
