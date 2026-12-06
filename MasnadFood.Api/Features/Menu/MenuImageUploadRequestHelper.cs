using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Media;
using MasnadFood.Core.Constants;

namespace MasnadFood.Api.Features.Menu;

internal static class MenuImageUploadRequestHelper
{
    public const long MaxMultipartRequestBytes = ImageUploadDefaults.MaxFileSizeBytes + (1024 * 1024);

    public static IFormFile ValidateRequiredFile(IFormFile? file, long configuredMaxBytes)
    {
        if (file is null || file.Length == 0)
        {
            throw new BusinessRuleException(
                ApiErrorCodes.ImageInvalidFormat,
                "Please select an image file to upload.",
                StatusCodes.Status400BadRequest);
        }

        if (file.Length > configuredMaxBytes)
        {
            throw new BusinessRuleException(
                ApiErrorCodes.ImageTooLarge,
                $"Image file exceeds maximum allowed size of {configuredMaxBytes} bytes.",
                StatusCodes.Status400BadRequest);
        }

        return file;
    }

    public static ImageCropRegion? BuildCropRegion(
        double? cropX,
        double? cropY,
        double? cropWidth,
        double? cropHeight)
    {
        if (!cropX.HasValue || !cropY.HasValue || !cropWidth.HasValue || !cropHeight.HasValue)
        {
            return null;
        }

        if (double.IsNaN(cropX.Value) || double.IsInfinity(cropX.Value) ||
            double.IsNaN(cropY.Value) || double.IsInfinity(cropY.Value) ||
            double.IsNaN(cropWidth.Value) || double.IsInfinity(cropWidth.Value) ||
            double.IsNaN(cropHeight.Value) || double.IsInfinity(cropHeight.Value))
        {
            throw new AppValidationException("Invalid crop coordinates.");
        }

        return new ImageCropRegion(cropX.Value, cropY.Value, cropWidth.Value, cropHeight.Value);
    }
}
