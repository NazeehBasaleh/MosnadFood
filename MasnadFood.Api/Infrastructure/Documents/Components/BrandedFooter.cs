using System.Globalization;
using SkiaSharp;
using Topten.RichTextKit;
using MasnadFood.Api.Infrastructure.Documents.DesignSystem;

namespace MasnadFood.Api.Infrastructure.Documents.Components;

/// <summary>
/// Reusable consistently positioned corporate footer showing page numbering,
/// document reference, and mosnad.net domain above a subtle branded divider.
/// </summary>
public static class BrandedFooter
{
    public static void Draw(
        SKCanvas canvas,
        string documentReference,
        int pageNumber,
        int totalPages)
    {
        var x = PdfLayoutTokens.MarginH;
        var w = PdfLayoutTokens.ContentWidth;
        var lineY = PdfLayoutTokens.PageHeight - PdfLayoutTokens.FooterDividerBottomOffset;

        using (var border = new SKPaint { Color = PdfDesignTokens.BorderStrong, StrokeWidth = PdfLayoutTokens.BorderHairline })
        {
            canvas.DrawLine(x, lineY, x + w, lineY, border);
        }

        // Subtle brand right accent tick matching RTL reading origin
        using (var tick = new SKPaint { Color = PdfDesignTokens.BrandPrimary, StrokeWidth = 1.5f })
        {
            canvas.DrawLine(x + w - 42f, lineY, x + w, lineY, tick);
        }

        var textY = lineY + 7f;

        // Left: Official brand website
        var domainBlock = PdfTypography.CreateLtrBlock(
            PdfDesignTokens.WebsiteDomain,
            130f,
            PdfTypography.CaptionPt,
            PdfTypography.WeightSemiBold,
            PdfDesignTokens.BrandAccent,
            TextAlignment.Left);
        domainBlock.Paint(canvas, new SKPoint(x, textY));

        // Center: Document reference
        var refBlock = PdfTypography.CreateLtrBlock(
            documentReference,
            200f,
            PdfTypography.CaptionPt,
            PdfTypography.WeightRegular,
            PdfDesignTokens.TextMuted,
            TextAlignment.Center);
        refBlock.Paint(canvas, new SKPoint(x + ((w - 200f) / 2f), textY));

        // Right: Page numbering
        var pageText = $"صفحة {pageNumber.ToString(CultureInfo.InvariantCulture)} من {totalPages.ToString(CultureInfo.InvariantCulture)}";
        var pageBlock = PdfTypography.CreateRtlBlock(
            pageText,
            140f,
            PdfTypography.CaptionPt,
            PdfTypography.WeightMedium,
            PdfDesignTokens.TextSecondary,
            TextAlignment.Right);
        pageBlock.Paint(canvas, new SKPoint(x + w - 140f, textY - 0.5f));
    }
}
