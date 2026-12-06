using SkiaSharp;
using Topten.RichTextKit;

namespace MasnadFood.Api.Infrastructure.Documents.DesignSystem;

/// <summary>
/// Unified Readex Pro typography scale and BiDi paragraph factories matching <c>_typography.scss</c>.
/// Supports weights 400 (Regular), 500 (Medium), 600 (SemiBold), and 700 (Bold).
/// </summary>
public static class PdfTypography
{
    public const string FontFamilyName = EmbeddedArabicFontProvider.FontFamilyName;

    // Weights matching --mf-fw-regular..bold
    public const int WeightRegular = 400;
    public const int WeightMedium = 500;
    public const int WeightSemiBold = 600;
    public const int WeightBold = 700;

    // Point Sizes converted from --mf-text-* rem/px scale
    public const float TitlePt = 17.5f;     // Document main heading
    public const float SubtitlePt = 9.75f;  // Supporting description
    public const float SectionTotalPt = 13f;
    public const float SummaryLabelPt = 11.5f;
    public const float TableHeaderPt = 9.5f;
    public const float BodyPt = 9.75f;
    public const float BodySmPt = 9f;
    public const float CaptionPt = 8.25f;

    public static TextBlock CreateRtlBlock(
        string text,
        float maxWidth,
        float fontSizePt,
        int fontWeight,
        SKColor color,
        TextAlignment alignment = TextAlignment.Right,
        float lineHeight = 1.35f)
    {
        var block = new TextBlock
        {
            FontMapper = EmbeddedArabicFontProvider.Mapper,
            BaseDirection = TextDirection.RTL,
            Alignment = alignment,
            MaxWidth = maxWidth
        };
        block.AddText(text, new Style
        {
            FontFamily = FontFamilyName,
            FontSize = fontSizePt,
            FontWeight = fontWeight,
            TextColor = color,
            LineHeight = lineHeight
        });
        return block;
    }

    public static TextBlock CreateLtrBlock(
        string text,
        float maxWidth,
        float fontSizePt,
        int fontWeight,
        SKColor color,
        TextAlignment alignment = TextAlignment.Center,
        float lineHeight = 1.25f)
    {
        var block = new TextBlock
        {
            FontMapper = EmbeddedArabicFontProvider.Mapper,
            BaseDirection = TextDirection.LTR,
            Alignment = alignment,
            MaxWidth = maxWidth
        };
        block.AddText(text, new Style
        {
            FontFamily = FontFamilyName,
            FontSize = fontSizePt,
            FontWeight = fontWeight,
            TextColor = color,
            LineHeight = lineHeight
        });
        return block;
    }
}
