using Microsoft.Extensions.Options;
using SkiaSharp;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Constants;

namespace MasnadFood.Api.Infrastructure.Media;

public sealed class SkiaImageProcessingService(IOptions<ImageStorageOptions> optionsAccessor) : IImageProcessingService
{
    private readonly ImageStorageOptions _options = optionsAccessor.Value;

    public async Task<ProcessedImageResult> ValidateAndProcessAsync(
        Stream imageStream,
        string? claimedContentType,
        ImageCropRegion? cropRegion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(imageStream);

        if (!string.IsNullOrWhiteSpace(claimedContentType) &&
            !ImageUploadDefaults.AllowedContentTypes.Contains(claimedContentType.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException(
                ApiErrorCodes.ImageInvalidFormat,
                "Unsupported image content type. Only JPEG, PNG, and WebP are allowed.",
                StatusCodes.Status400BadRequest);
        }

        var rawBytes = await ReadBoundedBytesAsync(imageStream, _options.MaxFileSizeBytes, cancellationToken);
        if (rawBytes.Length == 0)
        {
            throw new BusinessRuleException(
                ApiErrorCodes.ImageInvalidFormat,
                "Uploaded image file is empty.",
                StatusCodes.Status400BadRequest);
        }

        using var skData = SKData.CreateCopy(rawBytes);
        using var codec = SKCodec.Create(skData)
            ?? throw new BusinessRuleException(
                ApiErrorCodes.ImageInvalidFormat,
                "The uploaded file is not a valid image.",
                StatusCodes.Status400BadRequest);

        if (codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp))
        {
            throw new BusinessRuleException(
                ApiErrorCodes.ImageInvalidFormat,
                $"Image format '{codec.EncodedFormat}' is not permitted. Only JPEG, PNG, and WebP are accepted.",
                StatusCodes.Status400BadRequest);
        }

        var info = codec.Info;
        if (info.Width <= 0 ||
            info.Height <= 0 ||
            info.Width > ImageUploadDefaults.MaxSourceDimensionPixels ||
            info.Height > ImageUploadDefaults.MaxSourceDimensionPixels ||
            (long)info.Width * info.Height > ImageUploadDefaults.MaxSourcePixelCount)
        {
            throw new BusinessRuleException(
                ApiErrorCodes.ImageInvalidFormat,
                "Image dimensions are invalid or exceed safe processing limits.",
                StatusCodes.Status400BadRequest);
        }

        using var decoded = SKBitmap.Decode(codec)
            ?? throw new BusinessRuleException(
                ApiErrorCodes.ImageInvalidFormat,
                "Unable to decode image pixels.",
                StatusCodes.Status400BadRequest);

        using var oriented = NormalizeOrientation(decoded, codec.EncodedOrigin);
        var sourceRect = ComputeTargetAspectCropRect(oriented.Width, oriented.Height, cropRegion, _options.TargetWidth, _options.TargetHeight);

        var targetInfo = new SKImageInfo(_options.TargetWidth, _options.TargetHeight, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(targetInfo)
            ?? throw new InvalidOperationException("Failed to create Skia surface for image optimization.");

        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);

        using var sourceImage = SKImage.FromBitmap(oriented);
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
        using var paint = new SKPaint { IsAntialias = true };
        var destRect = new SKRect(0, 0, _options.TargetWidth, _options.TargetHeight);

        canvas.DrawImage(sourceImage, sourceRect, destRect, sampling, paint);
        canvas.Flush();

        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(SKEncodedImageFormat.Webp, _options.WebpQuality)
            ?? throw new InvalidOperationException("Failed to encode optimized WebP image.");

        return new ProcessedImageResult(
            Content: encoded.ToArray(),
            ContentType: "image/webp",
            FileExtension: ".webp",
            Width: _options.TargetWidth,
            Height: _options.TargetHeight);
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(
        Stream stream,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long total = 0;

        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new BusinessRuleException(
                    ApiErrorCodes.ImageTooLarge,
                    $"Image file exceeds maximum allowed size of {maxBytes} bytes.",
                    StatusCodes.Status400BadRequest);
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static SKRect ComputeTargetAspectCropRect(
        int sourceWidth,
        int sourceHeight,
        ImageCropRegion? crop,
        int targetWidth,
        int targetHeight)
    {
        var regionLeft = 0d;
        var regionTop = 0d;
        var regionWidth = (double)sourceWidth;
        var regionHeight = (double)sourceHeight;

        if (crop is not null && crop.Width > 0.01d && crop.Height > 0.01d)
        {
            var normX = Math.Clamp(crop.X, 0d, 1d);
            var normY = Math.Clamp(crop.Y, 0d, 1d);
            var normW = Math.Clamp(crop.Width, 0.01d, 1d - normX);
            var normH = Math.Clamp(crop.Height, 0.01d, 1d - normY);

            regionLeft = normX * sourceWidth;
            regionTop = normY * sourceHeight;
            regionWidth = Math.Max(1d, normW * sourceWidth);
            regionHeight = Math.Max(1d, normH * sourceHeight);
        }

        // Enforce exact 3:2 aspect ratio inside the selected crop region without distortion.
        var targetAspect = (double)targetWidth / targetHeight;
        var regionAspect = regionWidth / regionHeight;

        double finalLeft = regionLeft;
        double finalTop = regionTop;
        double finalWidth = regionWidth;
        double finalHeight = regionHeight;

        if (regionAspect > targetAspect)
        {
            finalWidth = regionHeight * targetAspect;
            finalLeft = regionLeft + (regionWidth - finalWidth) / 2d;
        }
        else if (regionAspect < targetAspect)
        {
            finalHeight = regionWidth / targetAspect;
            finalTop = regionTop + (regionHeight - finalHeight) / 2d;
        }

        return new SKRect(
            (float)Math.Max(0d, finalLeft),
            (float)Math.Max(0d, finalTop),
            (float)Math.Min(sourceWidth, finalLeft + finalWidth),
            (float)Math.Min(sourceHeight, finalTop + finalHeight));
    }

    private static SKBitmap NormalizeOrientation(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.Default or SKEncodedOrigin.TopLeft)
        {
            var copy = new SKBitmap(source.Width, source.Height, source.ColorType, source.AlphaType);
            source.CopyTo(copy);
            return copy;
        }

        var rotatedDimensions = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
            or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

        var width = rotatedDimensions ? source.Height : source.Width;
        var height = rotatedDimensions ? source.Width : source.Height;
        var oriented = new SKBitmap(width, height, source.ColorType, source.AlphaType);

        using var canvas = new SKCanvas(oriented);
        switch (origin)
        {
            case SKEncodedOrigin.TopRight:
                canvas.Scale(-1, 1, width / 2f, height / 2f);
                break;
            case SKEncodedOrigin.BottomRight:
                canvas.RotateDegrees(180, width / 2f, height / 2f);
                break;
            case SKEncodedOrigin.BottomLeft:
                canvas.Scale(1, -1, width / 2f, height / 2f);
                break;
            case SKEncodedOrigin.LeftTop:
                canvas.Translate(width, 0);
                canvas.RotateDegrees(90);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.RightTop:
                canvas.Translate(width, 0);
                canvas.RotateDegrees(90);
                break;
            case SKEncodedOrigin.RightBottom:
                canvas.Translate(0, height);
                canvas.RotateDegrees(270);
                canvas.Scale(1, -1);
                break;
            case SKEncodedOrigin.LeftBottom:
                canvas.Translate(0, height);
                canvas.RotateDegrees(270);
                break;
        }

        using var image = SKImage.FromBitmap(source);
        var bounds = SKRect.Create(0, 0, source.Width, source.Height);
        canvas.DrawImage(image, bounds, bounds, new SKSamplingOptions(SKFilterMode.Linear));
        return oriented;
    }
}
