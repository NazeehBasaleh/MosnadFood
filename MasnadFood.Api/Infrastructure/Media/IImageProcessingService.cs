namespace MasnadFood.Api.Infrastructure.Media;

/// <summary>
/// Normalized 0..1 crop rectangle relative to the EXIF-oriented source image.
/// </summary>
public sealed record ImageCropRegion(
    double X,
    double Y,
    double Width,
    double Height);

public sealed record ProcessedImageResult(
    byte[] Content,
    string ContentType,
    string FileExtension,
    int Width,
    int Height);

/// <summary>
/// Validates real image content, prevents decompression bombs, normalizes orientation,
/// crops to the target 3:2 frame, and optimizes output to WebP.
/// </summary>
public interface IImageProcessingService
{
    Task<ProcessedImageResult> ValidateAndProcessAsync(
        Stream imageStream,
        string? claimedContentType,
        ImageCropRegion? cropRegion,
        CancellationToken cancellationToken);
}
