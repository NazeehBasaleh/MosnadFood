using System.ComponentModel.DataAnnotations;
using MasnadFood.Core.Constants;

namespace MasnadFood.Api.Infrastructure.Media;

/// <summary>
/// Configurable persistent storage, public URL origin, and optimization settings
/// for menu category and food item images.
/// </summary>
public sealed class ImageStorageOptions
{
    public const string SectionName = "ImageStorage";

    [Required(AllowEmptyStrings = false)]
    public string RootPath { get; set; } = Path.Combine("App_Data", "uploads");

    /// <summary>
    /// Optional explicit public API origin (e.g. https://mosnadfoodapi.runasp.net) used when
    /// generating absolute image URLs. When omitted, the current request origin is used.
    /// </summary>
    public string? PublicBaseUrl { get; set; }

    [Range(1, ImageUploadDefaults.MaxFileSizeBytes)]
    public long MaxFileSizeBytes { get; set; } = ImageUploadDefaults.MaxFileSizeBytes;

    [Range(100, 4096)]
    public int TargetWidth { get; set; } = ImageUploadDefaults.TargetWidth;

    [Range(100, 4096)]
    public int TargetHeight { get; set; } = ImageUploadDefaults.TargetHeight;

    [Range(1, 100)]
    public int WebpQuality { get; set; } = ImageUploadDefaults.DefaultWebpQuality;
}
