using System.Reflection;
using SkiaSharp;

namespace MasnadFood.Api.Infrastructure.Documents.DesignSystem;

/// <summary>
/// Loads and validates embedded official Mosnad corporate raster logo assets
/// retrieved from <c>https://mosnad.net/images/mosnad-logo.png</c> (753x331 px),
/// preserving original proportions without distorting or text-recreating the logo.
/// </summary>
public static class PdfBrandAssets
{
    public const string OfficialLogoFileName = "mosnad-logo.png";

    private static readonly Lazy<SKImage> OfficialLogoLazy = new(LoadOfficialLogo, LazyThreadSafetyMode.ExecutionAndPublication);

    public static SKImage OfficialLogo => OfficialLogoLazy.Value;

    public static float LogoAspectRatio
    {
        get
        {
            var img = OfficialLogo;
            return (float)img.Width / img.Height;
        }
    }

    private static SKImage LoadOfficialLogo()
    {
        var assembly = typeof(PdfBrandAssets).Assembly;
        var resourceName = assembly
            .GetManifestResourceNames()
            .SingleOrDefault(n => n.EndsWith(OfficialLogoFileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Embedded official brand logo '{OfficialLogoFileName}' was not found in assembly '{assembly.GetName().Name}'.");

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Failed to open embedded logo stream '{resourceName}'.");

        using var data = SKData.Create(stream)
            ?? throw new InvalidOperationException($"Failed to read embedded logo data '{resourceName}'.");

        return SKImage.FromEncodedData(data)
            ?? throw new InvalidOperationException($"SkiaSharp failed to decode embedded logo image '{OfficialLogoFileName}'.");
    }
}
