using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;
using SkiaSharp;
using Topten.RichTextKit;
using MasnadFood.Api.Infrastructure.Documents.Components;
using MasnadFood.Api.Infrastructure.Documents.DesignSystem;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Contracts.DailySessions;

namespace MasnadFood.Api.Features.DailySessions;

public sealed class RestaurantOrderPdfOptions
{
    public const string SectionName = "RestaurantPdf";

    public int MaxItemsCount { get; set; } = 5000;

    public int MaxPages { get; set; } = 100;

    public int MaxPdfBytes { get; set; } = 10 * 1024 * 1024;
}

public sealed record RestaurantOrderPdfModel(
    string CompanyName,
    string RestaurantName,
    DateOnly BusinessDate,
    int DailySessionId,
    string ExportReference,
    int ConfirmedOrdersCount,
    IReadOnlyList<ExportAggregatedItemDto> AggregatedItems,
    decimal TotalMealCost,
    string CurrencyCode);

public interface IRestaurantOrderPdfRenderer
{
    byte[] Render(RestaurantOrderPdfModel model, CancellationToken cancellationToken = default);
}

/// <summary>
/// Stateless, pure in-memory Arabic RTL A4 corporate PDF renderer backed by SkiaSharp (MIT) and
/// Topten.RichTextKit (Apache-2.0), composing reusable Mosnad PDF Design System tokens and components
/// with embedded Readex Pro fonts and the genuine Mosnad logo.
/// </summary>
public sealed class RestaurantOrderPdfRenderer(IOptions<RestaurantOrderPdfOptions> optionsAccessor)
    : IRestaurantOrderPdfRenderer
{
    private static readonly PdfTableColumn[] TableColumns =
    [
        new("م", 30f, TextAlignment.Center, TextAlignment.Center, IsLtrNumeric: true, CellFontWeight: PdfTypography.WeightRegular, EmphasizeText: false),
        new("الصنف", 179.28f, TextAlignment.Right, TextAlignment.Right, IsLtrNumeric: false, CellFontWeight: PdfTypography.WeightMedium, EmphasizeText: true),
        new("الوحدة", 70f, TextAlignment.Center, TextAlignment.Center, IsLtrNumeric: false, CellFontWeight: PdfTypography.WeightRegular, EmphasizeText: false),
        new("الكمية", 54f, TextAlignment.Center, TextAlignment.Center, IsLtrNumeric: true, CellFontWeight: PdfTypography.WeightBold, EmphasizeText: true),
        new("سعر الوحدة (ر.ي)", 92f, TextAlignment.Center, TextAlignment.Center, IsLtrNumeric: true, CellFontWeight: PdfTypography.WeightMedium, EmphasizeText: false),
        new("الإجمالي (ر.ي)", 98f, TextAlignment.Center, TextAlignment.Center, IsLtrNumeric: true, CellFontWeight: PdfTypography.WeightSemiBold, EmphasizeText: true)
    ];

    private sealed record PageSlice(int StartIndex, int EndIndexExclusive);

    public byte[] Render(RestaurantOrderPdfModel model, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        cancellationToken.ThrowIfCancellationRequested();

        var opts = optionsAccessor.Value;
        if (model.AggregatedItems.Count == 0)
        {
            throw new BusinessRuleException(
                ApiErrorCodes.PdfGenerationFailed,
                "Cannot render restaurant order PDF without confirmed food items.",
                StatusCodes.Status500InternalServerError);
        }

        if (model.AggregatedItems.Count > opts.MaxItemsCount)
        {
            throw new BusinessRuleException(
                ApiErrorCodes.PdfGenerationFailed,
                $"Aggregated restaurant order item count exceeds configured limit ({opts.MaxItemsCount}).",
                StatusCodes.Status500InternalServerError);
        }

        try
        {
            var infoFields = BuildInfoFields(model);
            var infoCardHeight = DocumentInformation.MeasureHeight(infoFields);
            var firstPageIntroHeight = BrandedHeader.MeasureFirstPageHeight() + infoCardHeight + PdfLayoutTokens.Space15;
            var continuationIntroHeight = BrandedHeader.MeasureContinuationHeight() + PdfLayoutTokens.Space6;

            var tableRows = BuildStringRows(model.AggregatedItems);
            var measuredRows = PdfDataTable.MeasureRows(TableColumns, tableRows);
            var rightEdges = PdfDataTable.ComputeRtlRightEdges(TableColumns);

            var usableBottom = PdfLayoutTokens.PageHeight - PdfLayoutTokens.MarginBottom;
            var pageSlices = PlanPages(
                measuredRows,
                firstPageIntroHeight,
                continuationIntroHeight,
                usableBottom,
                cancellationToken,
                out var summaryNeedsOwnPage);

            var totalPages = pageSlices.Count + (summaryNeedsOwnPage ? 1 : 0);
            if (totalPages > opts.MaxPages)
            {
                throw new BusinessRuleException(
                    ApiErrorCodes.PdfGenerationFailed,
                    $"Generated restaurant order PDF page count ({totalPages}) exceeds limit ({opts.MaxPages}).",
                    StatusCodes.Status500InternalServerError);
            }

            using var stream = new MemoryStream(capacity: 64 * 1024);
            var metadata = new SKDocumentPdfMetadata
            {
                Title = BrandedHeader.DocumentTitleArabic,
                Author = PdfDesignTokens.WebsiteDomain,
                Subject = $"{model.RestaurantName} - {model.BusinessDate:yyyy-MM-dd}",
                Creator = "MasnadFood.Api",
                PdfA = false
            };

            using (var doc = SKDocument.CreatePdf(stream, metadata))
            {
                if (doc is null)
                {
                    throw new InvalidOperationException("SKDocument.CreatePdf returned null.");
                }

                for (var pageIdx = 0; pageIdx < pageSlices.Count; pageIdx++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var pageNum = pageIdx + 1;
                    var isFirstPage = pageIdx == 0;
                    var isLastTablePage = pageIdx == pageSlices.Count - 1;

                    using var canvas = doc.BeginPage(PdfLayoutTokens.PageWidth, PdfLayoutTokens.PageHeight);
                    canvas.Clear(PdfDesignTokens.PageBackground);

                    float y;
                    if (isFirstPage)
                    {
                        y = BrandedHeader.DrawFirstPage(canvas, model.BusinessDate, model.ExportReference);
                        y = DocumentInformation.Draw(canvas, y, infoFields);
                        y += PdfLayoutTokens.Space15;
                    }
                    else
                    {
                        y = BrandedHeader.DrawContinuation(canvas, model.RestaurantName, model.BusinessDate, model.ExportReference);
                        y += PdfLayoutTokens.Space6;
                    }

                    y = PdfDataTable.DrawHeaderRow(canvas, y, TableColumns, rightEdges);

                    var slice = pageSlices[pageIdx];
                    for (var r = slice.StartIndex; r < slice.EndIndexExclusive; r++)
                    {
                        y = PdfDataTable.DrawDataRow(canvas, y, measuredRows[r], TableColumns, rightEdges, alternate: (r % 2) == 1);
                    }

                    if (isLastTablePage && !summaryNeedsOwnPage)
                    {
                        FinancialSummary.Draw(
                            canvas,
                            y + PdfLayoutTokens.Space15,
                            "إجمالي قيمة الوجبات",
                            $"{FormatSmartMoney(model.TotalMealCost)} ريال يمني");
                    }

                    BrandedFooter.Draw(canvas, model.ExportReference, pageNum, totalPages);
                    doc.EndPage();
                }

                if (summaryNeedsOwnPage)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var summaryCanvas = doc.BeginPage(PdfLayoutTokens.PageWidth, PdfLayoutTokens.PageHeight);
                    summaryCanvas.Clear(PdfDesignTokens.PageBackground);

                    var y = BrandedHeader.DrawContinuation(summaryCanvas, model.RestaurantName, model.BusinessDate, model.ExportReference);
                    FinancialSummary.Draw(
                        summaryCanvas,
                        y + PdfLayoutTokens.Space12,
                        "إجمالي قيمة الوجبات",
                        $"{FormatSmartMoney(model.TotalMealCost)} ريال يمني");

                    BrandedFooter.Draw(summaryCanvas, model.ExportReference, totalPages, totalPages);
                    doc.EndPage();
                }

                doc.Close();
            }

            var pdfBytes = stream.ToArray();
            if (pdfBytes.Length < 8 || Encoding.ASCII.GetString(pdfBytes, 0, 5) != "%PDF-")
            {
                throw new InvalidOperationException("Generated output does not contain a valid PDF signature.");
            }

            if (pdfBytes.Length > opts.MaxPdfBytes)
            {
                throw new BusinessRuleException(
                    ApiErrorCodes.PdfGenerationFailed,
                    $"Generated PDF size ({pdfBytes.Length} bytes) exceeds configured limit ({opts.MaxPdfBytes} bytes).",
                    StatusCodes.Status500InternalServerError);
            }

            return pdfBytes;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AppException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new BusinessRuleException(
                ApiErrorCodes.PdfGenerationFailed,
                "Failed to render restaurant order PDF document.",
                StatusCodes.Status500InternalServerError);
        }
    }

    private static IReadOnlyList<DocumentInfoField> BuildInfoFields(RestaurantOrderPdfModel model) =>
    [
        new("اسم المطعم", model.RestaurantName, IsLtrValue: false),
        new("تاريخ الطلب", model.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), IsLtrValue: true),
        new("الرقم المرجعي", $"{model.ExportReference} (#{model.DailySessionId.ToString(CultureInfo.InvariantCulture)})", IsLtrValue: true),
        new("عدد الطلبات المؤكدة", model.ConfirmedOrdersCount.ToString("#,##0", CultureInfo.InvariantCulture), IsLtrValue: true),
        new("عدد الأصناف", model.AggregatedItems.Count.ToString("#,##0", CultureInfo.InvariantCulture), IsLtrValue: true)
    ];

    private static IReadOnlyList<IReadOnlyList<string>> BuildStringRows(IReadOnlyList<ExportAggregatedItemDto> items)
    {
        var rows = new List<IReadOnlyList<string>>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            rows.Add(
            [
                (i + 1).ToString(CultureInfo.InvariantCulture),
                IsolateMixedArabicPunctuation(item.FoodItemNameSnapshot),
                IsolateMixedArabicPunctuation(item.UnitSnapshot),
                item.TotalQuantity.ToString("#,##0", CultureInfo.InvariantCulture),
                FormatSmartMoney(item.UnitPriceSnapshot),
                FormatSmartMoney(item.LineTotal)
            ]);
        }

        return rows;
    }

    private static string IsolateMixedArabicPunctuation(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        // Surround parenthesized runs with U+2068..U+2069 (First Strong Isolate) and preserve Arabic punctuation direction
        return text
            .Replace("(", "\u200F(\u2068", StringComparison.Ordinal)
            .Replace(")", "\u2069\u200F)", StringComparison.Ordinal);
    }

    private static List<PageSlice> PlanPages(
        List<PdfMeasuredTableRow> rows,
        float firstPageIntroHeight,
        float continuationIntroHeight,
        float usableBottom,
        CancellationToken cancellationToken,
        out bool summaryNeedsOwnPage)
    {
        var slices = new List<PageSlice>();
        var idx = 0;
        var currentY = PdfLayoutTokens.MarginTop + firstPageIntroHeight + PdfDataTable.HeaderHeight;

        while (idx < rows.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = idx;
            while (idx < rows.Count)
            {
                var row = rows[idx];
                if (currentY + row.Height > usableBottom && idx > start)
                {
                    break;
                }

                currentY += row.Height;
                idx++;
            }

            slices.Add(new PageSlice(start, idx));
            if (idx < rows.Count)
            {
                currentY = PdfLayoutTokens.MarginTop + continuationIntroHeight + PdfDataTable.HeaderHeight;
            }
        }

        summaryNeedsOwnPage = currentY + PdfLayoutTokens.Space15 + FinancialSummary.BoxHeight > usableBottom;
        return slices;
    }

    public static string FormatSmartMoney(decimal amount) =>
        amount % 1m == 0m
            ? amount.ToString("#,##0", CultureInfo.InvariantCulture)
            : amount.ToString("#,##0.00", CultureInfo.InvariantCulture);
}
