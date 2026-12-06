namespace MasnadFood.Core.Constants;

/// <summary>
/// Shared constants governing menu category and food item image uploads and processing.
/// </summary>
public static class ImageUploadDefaults
{
    public const long MaxFileSizeBytes = 5L * 1024 * 1024;
    public const int TargetWidth = 900;
    public const int TargetHeight = 600;
    public const int MaxSourceDimensionPixels = 8192;
    public const long MaxSourcePixelCount = 32_000_000;
    public const int DefaultWebpQuality = 82;

    public const string CategoriesFolder = "categories";
    public const string ItemsFolder = "items";

    public static readonly IReadOnlyList<string> AllowedContentTypes =
    [
        "image/jpeg",
        "image/png",
        "image/webp"
    ];

    public const string AcceptHtmlAttribute = "image/jpeg,image/png,image/webp";
}
