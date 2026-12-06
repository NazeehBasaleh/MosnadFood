using SkiaSharp;
using Topten.RichTextKit;
using MasnadFood.Api.Infrastructure.Documents.DesignSystem;

namespace MasnadFood.Api.Infrastructure.Documents.Components;

public sealed record PdfTableColumn(
    string Header,
    float Width,
    TextAlignment HeaderAlignment = TextAlignment.Center,
    TextAlignment CellAlignment = TextAlignment.Center,
    bool IsLtrNumeric = false,
    int CellFontWeight = PdfTypography.WeightRegular,
    bool EmphasizeText = false);

public sealed record PdfMeasuredTableRow(
    IReadOnlyList<TextBlock> CellBlocks,
    float Height);

/// <summary>
/// Reusable RTL data table component with branded dark header row, subtle zebra rows,
/// ultra-clean horizontal dividers, automatic multi-line wrapping measurement, and page header repetition.
/// </summary>
public static class PdfDataTable
{
    public const float HeaderHeight = 27f;
    private const float CellPadH = 6f;
    private const float CellPadV = 6.75f;
    private const float MinRowHeight = 24f;

    public static float[] ComputeRtlRightEdges(IReadOnlyList<PdfTableColumn> columns)
    {
        var edges = new float[columns.Count];
        var right = PdfLayoutTokens.MarginH + PdfLayoutTokens.ContentWidth;
        for (var i = 0; i < columns.Count; i++)
        {
            edges[i] = right;
            right -= columns[i].Width;
        }

        return edges;
    }

    public static List<PdfMeasuredTableRow> MeasureRows(
        IReadOnlyList<PdfTableColumn> columns,
        IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var measured = new List<PdfMeasuredTableRow>(rows.Count);
        for (var r = 0; r < rows.Count; r++)
        {
            var rowCells = rows[r];
            var blocks = new List<TextBlock>(columns.Count);
            var maxCellHeight = 0f;

            for (var c = 0; c < columns.Count; c++)
            {
                var col = columns[c];
                var availW = col.Width - (CellPadH * 2f);
                var fontSize = col.EmphasizeText ? PdfTypography.BodyPt : PdfTypography.BodySmPt;
                var color = col.EmphasizeText ? PdfDesignTokens.TextPrimary : PdfDesignTokens.TextSecondary;
                var text = c < rowCells.Count ? rowCells[c] : string.Empty;

                var block = col.IsLtrNumeric
                    ? PdfTypography.CreateLtrBlock(text, availW, fontSize, col.CellFontWeight, color, col.CellAlignment)
                    : PdfTypography.CreateRtlBlock(text, availW, fontSize, col.CellFontWeight, color, col.CellAlignment);

                blocks.Add(block);
                if (block.MeasuredHeight > maxCellHeight)
                {
                    maxCellHeight = block.MeasuredHeight;
                }
            }

            var rowHeight = Math.Max(MinRowHeight, maxCellHeight + (CellPadV * 2f));
            measured.Add(new PdfMeasuredTableRow(blocks, rowHeight));
        }

        return measured;
    }

    public static float DrawHeaderRow(
        SKCanvas canvas,
        float y,
        IReadOnlyList<PdfTableColumn> columns,
        IReadOnlyList<float> rightEdges)
    {
        var x = PdfLayoutTokens.MarginH;
        var w = PdfLayoutTokens.ContentWidth;

        // Clean rounded top corporate dark slate header with bottom square edge
        using (var bg = new SKPaint { Color = PdfDesignTokens.TableHeaderBg, IsAntialias = true })
        {
            canvas.DrawRoundRect(new SKRoundRect(new SKRect(x, y, x + w, y + HeaderHeight), PdfLayoutTokens.RadiusSm), bg);
            canvas.DrawRect(new SKRect(x, y + (HeaderHeight / 2f), x + w, y + HeaderHeight), bg);
        }

        for (var c = 0; c < columns.Count; c++)
        {
            var col = columns[c];
            var availW = col.Width - (CellPadH * 2f);
            var cellLeft = rightEdges[c] - col.Width + CellPadH;

            var block = PdfTypography.CreateRtlBlock(
                col.Header,
                availW,
                PdfTypography.TableHeaderPt,
                PdfTypography.WeightBold,
                PdfDesignTokens.TextOnDark,
                col.HeaderAlignment);

            var textY = y + ((HeaderHeight - block.MeasuredHeight) / 2f);
            block.Paint(canvas, new SKPoint(cellLeft, textY));
        }

        return y + HeaderHeight;
    }

    public static float DrawDataRow(
        SKCanvas canvas,
        float y,
        PdfMeasuredTableRow row,
        IReadOnlyList<PdfTableColumn> columns,
        IReadOnlyList<float> rightEdges,
        bool alternate)
    {
        var x = PdfLayoutTokens.MarginH;
        var w = PdfLayoutTokens.ContentWidth;

        if (alternate)
        {
            using var zebra = new SKPaint { Color = PdfDesignTokens.SurfaceSubtle, IsAntialias = false };
            canvas.DrawRect(new SKRect(x, y, x + w, y + row.Height), zebra);
        }

        for (var c = 0; c < columns.Count; c++)
        {
            var col = columns[c];
            var cellLeft = rightEdges[c] - col.Width + CellPadH;
            var block = row.CellBlocks[c];
            var textY = y + ((row.Height - block.MeasuredHeight) / 2f);
            block.Paint(canvas, new SKPoint(cellLeft, textY));
        }

        // Ultra-clean horizontal separator only (no heavy cell boxes)
        using (var line = new SKPaint { Color = PdfDesignTokens.BorderDefault, StrokeWidth = PdfLayoutTokens.BorderHairline })
        {
            canvas.DrawLine(x, y + row.Height, x + w, y + row.Height, line);
        }

        return y + row.Height;
    }
}
