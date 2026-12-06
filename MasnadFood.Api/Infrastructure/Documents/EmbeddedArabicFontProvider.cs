using System.Reflection;
using SkiaSharp;
using Topten.RichTextKit;

namespace MasnadFood.Api.Infrastructure.Documents;

/// <summary>
/// Loads embedded SIL OFL 1.1 Readex Pro typefaces (Regular 400, Medium 500, SemiBold 600, Bold 700)
/// directly from assembly resources so Arabic and Latin/numeric PDF shaping never depends on host OS fonts.
/// </summary>
public static class EmbeddedArabicFontProvider
{
    public const string FontFamilyName = "Readex Pro";

    private static readonly Lazy<LoadedFonts> Fonts = new(LoadAll, LazyThreadSafetyMode.ExecutionAndPublication);

    private sealed record LoadedFonts(
        SKTypeface Regular,
        SKTypeface Medium,
        SKTypeface SemiBold,
        SKTypeface Bold,
        FontMapper Mapper);

    private sealed class ReadexProFontMapper(
        SKTypeface regular,
        SKTypeface medium,
        SKTypeface semiBold,
        SKTypeface bold) : FontMapper
    {
        public override SKTypeface TypefaceFromStyle(IStyle style, bool ignoreFontVariants)
        {
            if (style.FontWeight >= 650)
            {
                return bold;
            }

            if (style.FontWeight >= 550)
            {
                return semiBold;
            }

            if (style.FontWeight >= 450)
            {
                return medium;
            }

            return regular;
        }
    }

    public static FontMapper Mapper => Fonts.Value.Mapper;

    public static SKTypeface Regular => Fonts.Value.Regular;

    public static SKTypeface Medium => Fonts.Value.Medium;

    public static SKTypeface SemiBold => Fonts.Value.SemiBold;

    public static SKTypeface Bold => Fonts.Value.Bold;

    private static LoadedFonts LoadAll()
    {
        var assembly = typeof(EmbeddedArabicFontProvider).Assembly;

        var regular = LoadResourceTypeface(assembly, "ReadexPro-Regular.ttf");
        var medium = LoadResourceTypeface(assembly, "ReadexPro-Medium.ttf");
        var semiBold = LoadResourceTypeface(assembly, "ReadexPro-SemiBold.ttf");
        var bold = LoadResourceTypeface(assembly, "ReadexPro-Bold.ttf");

        return new LoadedFonts(
            regular,
            medium,
            semiBold,
            bold,
            new ReadexProFontMapper(regular, medium, semiBold, bold));
    }

    private static SKTypeface LoadResourceTypeface(Assembly assembly, string fileName)
    {
        var resourceName = assembly
            .GetManifestResourceNames()
            .SingleOrDefault(n => n.EndsWith(fileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Embedded font resource '{fileName}' was not found in assembly '{assembly.GetName().Name}'.");

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Failed to open embedded font resource stream '{resourceName}'.");

        return SKTypeface.FromStream(stream)
            ?? throw new InvalidOperationException($"SkiaSharp failed to decode embedded font resource '{fileName}'.");
    }
}
