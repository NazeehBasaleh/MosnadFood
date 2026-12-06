using SkiaSharp;
using Topten.RichTextKit;
using MasnadFood.Api.Infrastructure.Documents.DesignSystem;

namespace MasnadFood.Api.Infrastructure.Documents.Components;

/// <summary>
/// Reusable prominent financial total card styled with Mosnad's brand tint surface,
/// RTL magenta accent stripe, and bold high-contrast total typography.
/// </summary>
public static class FinancialSummary
{
    public const float BoxHeight = 52f;

    public static float Draw(
        SKCanvas canvas,
        float startY,
        string label,
        string formattedAmountWithCurrency)
    {
        var x = PdfLayoutTokens.MarginH;
        var w = PdfLayoutTokens.ContentWidth;
        var rect = new SKRect(x, startY, x + w, startY + BoxHeight);

        using (var bg = new SKPaint { Color = PdfDesignTokens.BrandTintBg, IsAntialias = true })
        using (var border = new SKPaint { Color = PdfDesignTokens.BrandTintBorder, Style = SKPaintStyle.Stroke, StrokeWidth = PdfLayoutTokens.BorderThin, IsAntialias = true })
        {
            var rr = new SKRoundRect(rect, PdfLayoutTokens.RadiusMd);
            canvas.DrawRoundRect(rr, bg);
            canvas.DrawRoundRect(rr, border);
        }

        // Subtle right-side vertical brand accent stripe (RTL visual anchor)
        using (var stripe = new SKPaint { Color = PdfDesignTokens.BrandPrimary, IsAntialias = true })
        {
            canvas.DrawRoundRect(
                new SKRoundRect(new SKRect(x + w - 4f, startY + 8f, x + w - 1f, startY + BoxHeight - 8f), 1.5f),
                stripe);
        }

        // Label (Right)
        var labelBlock = PdfTypography.CreateRtlBlock(
            label,
            240f,
            PdfTypography.SummaryLabelPt,
            PdfTypography.WeightBold,
            PdfDesignTokens.TextPrimary,
            TextAlignment.Right);
        labelBlock.Paint(
            canvas,
            new SKPoint(x + w - 18f - 240f, startY + ((BoxHeight - labelBlock.MeasuredHeight) / 2f)));

        // Most prominent financial value on the document (Left)
        var valueBlock = PdfTypography.CreateRtlBlock(
            formattedAmountWithCurrency,
            240f,
            PdfTypography.SectionTotalPt,
            PdfTypography.WeightBold,
            PdfDesignTokens.BrandPrimary,
            TextAlignment.Left);
        valueBlock.Paint(
            canvas,
            new SKPoint(x + 16f, startY + ((BoxHeight - valueBlock.MeasuredHeight) / 2f)));

        return startY + BoxHeight;
    }
}
