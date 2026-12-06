using SkiaSharp;
using Topten.RichTextKit;
using MasnadFood.Api.Infrastructure.Documents.DesignSystem;

namespace MasnadFood.Api.Infrastructure.Documents.Components;

public sealed record DocumentInfoField(
    string Label,
    string Value,
    bool IsLtrValue = false);

/// <summary>
/// Reusable two-column RTL metadata card displaying supported document summary fields
/// with clear typographic distinction between muted labels and emphasized values.
/// </summary>
public static class DocumentInformation
{
    private const float PadH = 14f;
    private const float PadV = 11f;
    private const float RowGap = 8f;
    private const float ColGap = 20f;
    private const float LabelColWidth = 98f;

    public static float MeasureHeight(IReadOnlyList<DocumentInfoField> fields)
    {
        if (fields.Count == 0)
        {
            return 0f;
        }

        var rowCount = (fields.Count + 1) / 2;
        var singleColW = (PdfLayoutTokens.ContentWidth - (PadH * 2f) - ColGap) / 2f;
        var valW = singleColW - LabelColWidth - 6f;

        var totalHeight = PadV * 2f;
        for (var r = 0; r < rowCount; r++)
        {
            var leftIdx = (r * 2) + 1;
            var rightH = MeasureFieldHeight(fields[r * 2], valW);
            var leftH = leftIdx < fields.Count ? MeasureFieldHeight(fields[leftIdx], valW) : 0f;
            totalHeight += Math.Max(rightH, leftH);
            if (r < rowCount - 1)
            {
                totalHeight += RowGap;
            }
        }

        return totalHeight;
    }

    public static float Draw(SKCanvas canvas, float startY, IReadOnlyList<DocumentInfoField> fields)
    {
        if (fields.Count == 0)
        {
            return startY;
        }

        var totalHeight = MeasureHeight(fields);
        var x = PdfLayoutTokens.MarginH;
        var w = PdfLayoutTokens.ContentWidth;
        var cardRect = new SKRect(x, startY, x + w, startY + totalHeight);

        using (var fill = new SKPaint { Color = PdfDesignTokens.SurfaceSubtle, IsAntialias = true })
        using (var border = new SKPaint { Color = PdfDesignTokens.BorderDefault, Style = SKPaintStyle.Stroke, StrokeWidth = PdfLayoutTokens.BorderThin, IsAntialias = true })
        {
            var rr = new SKRoundRect(cardRect, PdfLayoutTokens.RadiusSm);
            canvas.DrawRoundRect(rr, fill);
            canvas.DrawRoundRect(rr, border);
        }

        var singleColW = (w - (PadH * 2f) - ColGap) / 2f;
        var valW = singleColW - LabelColWidth - 6f;
        var rightColX = x + w - PadH - singleColW;
        var leftColX = x + PadH;

        var rowY = startY + PadV;
        var rowCount = (fields.Count + 1) / 2;

        for (var r = 0; r < rowCount; r++)
        {
            var rightField = fields[r * 2];
            var rightH = DrawField(canvas, rightColX, rowY, singleColW, valW, rightField);

            var leftH = 0f;
            var leftIdx = (r * 2) + 1;
            if (leftIdx < fields.Count)
            {
                leftH = DrawField(canvas, leftColX, rowY, singleColW, valW, fields[leftIdx]);
            }

            rowY += Math.Max(rightH, leftH);
            if (r < rowCount - 1)
            {
                var sepY = rowY + (RowGap / 2f);
                using var sep = new SKPaint { Color = PdfDesignTokens.BorderDefault, StrokeWidth = 0.45f };
                canvas.DrawLine(x + PadH, sepY, x + w - PadH, sepY, sep);
                rowY += RowGap;
            }
        }

        return startY + totalHeight;
    }

    private static float MeasureFieldHeight(DocumentInfoField field, float valW)
    {
        var label = CreateLabelBlock(field.Label);
        var value = CreateValueBlock(field, valW);
        return Math.Max(15f, Math.Max(label.MeasuredHeight, value.MeasuredHeight));
    }

    private static float DrawField(
        SKCanvas canvas,
        float colX,
        float y,
        float colW,
        float valW,
        DocumentInfoField field)
    {
        var label = CreateLabelBlock(field.Label);
        var value = CreateValueBlock(field, valW);

        label.Paint(canvas, new SKPoint(colX + colW - LabelColWidth, y));
        value.Paint(canvas, new SKPoint(colX, y));

        return Math.Max(15f, Math.Max(label.MeasuredHeight, value.MeasuredHeight));
    }

    private static TextBlock CreateLabelBlock(string label) =>
        PdfTypography.CreateRtlBlock(
            $"{label}:",
            LabelColWidth,
            PdfTypography.BodySmPt,
            PdfTypography.WeightRegular,
            PdfDesignTokens.TextSecondary,
            TextAlignment.Right);

    private static TextBlock CreateValueBlock(DocumentInfoField field, float valW) =>
        field.IsLtrValue
            ? PdfTypography.CreateLtrBlock(
                field.Value,
                valW,
                PdfTypography.BodySmPt,
                PdfTypography.WeightSemiBold,
                PdfDesignTokens.TextPrimary,
                TextAlignment.Right)
            : PdfTypography.CreateRtlBlock(
                field.Value,
                valW,
                PdfTypography.BodySmPt,
                PdfTypography.WeightSemiBold,
                PdfDesignTokens.TextPrimary,
                TextAlignment.Right);
}
