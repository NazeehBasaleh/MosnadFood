using System.Globalization;
using SkiaSharp;
using Topten.RichTextKit;
using MasnadFood.Api.Infrastructure.Documents.DesignSystem;

namespace MasnadFood.Api.Infrastructure.Documents.Components;

/// <summary>
/// Corporate Mosnad page header featuring the genuine Mosnad logo mark, document metadata,
/// subtle brand accent bar, main Arabic heading, and continuation-page strips.
/// </summary>
public static class BrandedHeader
{
    public const string DocumentTitleArabic = "طلب تجهيز وجبات الغداء";
    public const string DocumentSubtitleArabic = "كشف الأصناف والكميات المطلوبة للتجهيز والتسليم.";

    private static readonly SKSamplingOptions HighQualitySampling = new(SKCubicResampler.Mitchell);

    public static float MeasureFirstPageHeight()
    {
        var titleBlock = PdfTypography.CreateRtlBlock(
            DocumentTitleArabic,
            PdfLayoutTokens.ContentWidth,
            PdfTypography.TitlePt,
            PdfTypography.WeightBold,
            PdfDesignTokens.TextPrimary);

        var subBlock = PdfTypography.CreateRtlBlock(
            DocumentSubtitleArabic,
            PdfLayoutTokens.ContentWidth,
            PdfTypography.SubtitlePt,
            PdfTypography.WeightMedium,
            PdfDesignTokens.TextSecondary);

        // Accent strip (2.25) + gap (11) + logo row (32) + divider gap (12) + title + gap (4) + subtitle + bottom breathing room (12)
        return PdfLayoutTokens.AccentBarThickness
            + 11f
            + 32f
            + 12f
            + titleBlock.MeasuredHeight
            + 4f
            + subBlock.MeasuredHeight
            + 12f;
    }

    public static float MeasureContinuationHeight() => 34f;

    public static float DrawFirstPage(
        SKCanvas canvas,
        DateOnly businessDate,
        string documentReference)
    {
        var x = PdfLayoutTokens.MarginH;
        var y = PdfLayoutTokens.MarginTop;
        var w = PdfLayoutTokens.ContentWidth;

        // Subtle corporate magenta top accent strip
        using (var accentPaint = new SKPaint { Color = PdfDesignTokens.BrandPrimary, IsAntialias = true })
        {
            canvas.DrawRoundRect(
                new SKRoundRect(new SKRect(x, y, x + w, y + PdfLayoutTokens.AccentBarThickness), 1.5f),
                accentPaint);
        }

        var rowY = y + PdfLayoutTokens.AccentBarThickness + 11f;

        // Genuine official Mosnad logo at top-right (RTL visual anchor), preserving 753:331 aspect ratio
        var logoH = 30f;
        var logoW = logoH * PdfBrandAssets.LogoAspectRatio;
        var logoRect = new SKRect(x + w - logoW, rowY, x + w, rowY + logoH);
        using (var imgPaint = new SKPaint { IsAntialias = true })
        {
            canvas.DrawImage(PdfBrandAssets.OfficialLogo, logoRect, HighQualitySampling, imgPaint);
        }

        // Subtle institutional subtitle opposite the logo mark (avoids repeating date/ref shown in info card & footer)
        var metaW = 190f;
        var deptBlock = PdfTypography.CreateRtlBlock(
            "نظام وجبات الغداء المؤسسي",
            metaW,
            PdfTypography.BodySmPt,
            PdfTypography.WeightSemiBold,
            PdfDesignTokens.TextSecondary,
            TextAlignment.Left);
        deptBlock.Paint(canvas, new SKPoint(x, rowY + 8f));

        // Clean hairline below header masthead
        var divY = rowY + 32f + 5f;
        using (var divPaint = new SKPaint { Color = PdfDesignTokens.BorderDefault, StrokeWidth = PdfLayoutTokens.BorderHairline })
        {
            canvas.DrawLine(x, divY, x + w, divY, divPaint);
        }

        // Main Title & Supporting Subtitle with strong typographic hierarchy
        var titleY = divY + 7f;
        var titleBlock = PdfTypography.CreateRtlBlock(
            DocumentTitleArabic,
            w,
            PdfTypography.TitlePt,
            PdfTypography.WeightBold,
            PdfDesignTokens.TextPrimary,
            TextAlignment.Right);
        titleBlock.Paint(canvas, new SKPoint(x, titleY));

        var subY = titleY + titleBlock.MeasuredHeight + 4f;
        var subBlock = PdfTypography.CreateRtlBlock(
            DocumentSubtitleArabic,
            w,
            PdfTypography.SubtitlePt,
            PdfTypography.WeightMedium,
            PdfDesignTokens.TextSecondary,
            TextAlignment.Right);
        subBlock.Paint(canvas, new SKPoint(x, subY));

        return PdfLayoutTokens.MarginTop + MeasureFirstPageHeight();
    }

    public static float DrawContinuation(
        SKCanvas canvas,
        string restaurantName,
        DateOnly businessDate,
        string documentReference)
    {
        var x = PdfLayoutTokens.MarginH;
        var y = PdfLayoutTokens.MarginTop;
        var w = PdfLayoutTokens.ContentWidth;

        // Compact official logo mark on right
        var miniH = 16f;
        var miniW = miniH * PdfBrandAssets.LogoAspectRatio;
        var logoRect = new SKRect(x + w - miniW, y, x + w, y + miniH);
        using (var imgPaint = new SKPaint { IsAntialias = true })
        {
            canvas.DrawImage(PdfBrandAssets.OfficialLogo, logoRect, HighQualitySampling, imgPaint);
        }

        // Continuation document & restaurant title beside mini logo with 14pt breathing gap
        var gapFromLogo = 14f;
        var titleLeftX = x + 178f;
        var titleMaxW = (x + w - miniW - gapFromLogo) - titleLeftX;
        var contTitle = PdfTypography.CreateRtlBlock(
            $"{DocumentTitleArabic} — {restaurantName}",
            titleMaxW,
            PdfTypography.BodyPt,
            PdfTypography.WeightSemiBold,
            PdfDesignTokens.TextPrimary,
            TextAlignment.Right);
        contTitle.Paint(canvas, new SKPoint(titleLeftX, y + 1f));

        // Left metadata
        var leftMeta = PdfTypography.CreateLtrBlock(
            $"{documentReference}  |  {businessDate:yyyy-MM-dd}",
            175f,
            PdfTypography.CaptionPt,
            PdfTypography.WeightMedium,
            PdfDesignTokens.TextMuted,
            TextAlignment.Left);
        leftMeta.Paint(canvas, new SKPoint(x, y + 3f));

        // Branded subtle divider
        var lineY = y + 23f;
        using (var borderPaint = new SKPaint { Color = PdfDesignTokens.BorderDefault, StrokeWidth = PdfLayoutTokens.BorderThin })
        {
            canvas.DrawLine(x, lineY, x + w, lineY, borderPaint);
        }

        using (var accentPaint = new SKPaint { Color = PdfDesignTokens.BrandPrimary, StrokeWidth = 1.5f })
        {
            canvas.DrawLine(x + w - 72f, lineY, x + w, lineY, accentPaint);
        }

        return y + MeasureContinuationHeight();
    }
}
