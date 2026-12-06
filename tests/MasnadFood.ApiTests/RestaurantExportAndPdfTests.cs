using System.Text;
using Microsoft.Extensions.Options;
using SkiaSharp;
using UglyToad.PdfPig;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Infrastructure.Documents;
using MasnadFood.Api.Infrastructure.Documents.DesignSystem;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.ApiTests;

public sealed class RestaurantExportAndPdfTests
{
    private static RestaurantOrderPdfRenderer CreateRenderer(RestaurantOrderPdfOptions? options = null) =>
        new(Options.Create(options ?? new RestaurantOrderPdfOptions()));

    [Fact]
    public void BrandAssetsAndFonts_LoadCleanlyFromEmbeddedResources()
    {
        var logo = PdfBrandAssets.OfficialLogo;
        Assert.Equal(753, logo.Width);
        Assert.Equal(331, logo.Height);
        Assert.True(PdfBrandAssets.LogoAspectRatio > 2.2f);

        Assert.NotNull(EmbeddedArabicFontProvider.Regular);
        Assert.NotNull(EmbeddedArabicFontProvider.Medium);
        Assert.NotNull(EmbeddedArabicFontProvider.SemiBold);
        Assert.NotNull(EmbeddedArabicFontProvider.Bold);
    }

    [Fact]
    public void Aggregate_IdenticalHistoricalSnapshots_SumsQuantitiesAndComputesExactLineTotal()
    {
        var result = RestaurantOrderAggregator.Aggregate(
        [
            new ConfirmedOrderItemAggregationInput(1, 1, 10, "مندي دجاج", "نفر", 2500m, 2),
            new ConfirmedOrderItemAggregationInput(2, 1, 10, "مندي دجاج", "نفر", 2500m, 3),
            new ConfirmedOrderItemAggregationInput(3, 1, 20, "عصير مانجو", "كوب", 750.50m, 2)
        ]);

        Assert.Equal(2, result.Items.Count);
        var juice = Assert.Single(result.Items, i => i.FoodItemId == 20);
        var mandi = Assert.Single(result.Items, i => i.FoodItemId == 10);

        Assert.Equal(5, mandi.TotalQuantity);
        Assert.Equal(12500m, mandi.LineTotal);
        Assert.Equal(2, juice.TotalQuantity);
        Assert.Equal(1501m, juice.LineTotal);
        Assert.Equal(14001m, result.TotalMealCost);
        Assert.Equal(result.Items.Sum(x => x.LineTotal), result.TotalMealCost);
    }

    [Fact]
    public void Aggregate_SameFoodItemIdWithDifferentPricesOrNames_ProducesSeparateLines()
    {
        var result = RestaurantOrderAggregator.Aggregate(
        [
            new ConfirmedOrderItemAggregationInput(1, 1, 10, "شاورما عربي", "وجبة", 2000m, 1),
            new ConfirmedOrderItemAggregationInput(2, 2, 10, "شاورما عربي", "وجبة", 2200m, 2),
            new ConfirmedOrderItemAggregationInput(3, 1, 10, "شاورما عربي خاص", "وجبة", 2200m, 1)
        ]);

        Assert.Equal(3, result.Items.Count);
        Assert.Equal(8600m, result.TotalMealCost);
        Assert.Equal(1, result.Items.Single(i => i.UnitPriceSnapshot == 2000m).TotalQuantity);
        Assert.Equal(2, result.Items.Single(i => i.UnitPriceSnapshot == 2200m && i.FoodItemNameSnapshot == "شاورما عربي").TotalQuantity);
        Assert.Equal(1, result.Items.Single(i => i.FoodItemNameSnapshot == "شاورما عربي خاص").TotalQuantity);
    }

    [Fact]
    public void Aggregate_SameFoodItemIdWithDifferentUnits_ProducesSeparateLines()
    {
        var result = RestaurantOrderAggregator.Aggregate(
        [
            new ConfirmedOrderItemAggregationInput(1, 1, 15, "سمبوسة لحم", "حبة", 300m, 4),
            new ConfirmedOrderItemAggregationInput(2, 1, 15, "سمبوسة لحم", "صحن", 300m, 2)
        ]);

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(1800m, result.TotalMealCost);
    }

    [Fact]
    public void Aggregate_EmptyInput_ReturnsEmptyAndZeroTotal()
    {
        var result = RestaurantOrderAggregator.Aggregate([]);
        Assert.Empty(result.Items);
        Assert.Equal(0m, result.TotalMealCost);
    }

    [Fact]
    public void Aggregate_QuantityOverflow_ThrowsValidationException()
    {
        Assert.Throws<AppValidationException>(() =>
            RestaurantOrderAggregator.Aggregate(
            [
                new ConfirmedOrderItemAggregationInput(1, 1, 1, "كبسة", "صحن", 1000m, long.MaxValue),
                new ConfirmedOrderItemAggregationInput(2, 1, 1, "كبسة", "صحن", 1000m, 1L)
            ]));
    }

    [Fact]
    public void Aggregate_DecimalOverflowAndInvalidPrecision_RejectedWithoutSilentRounding()
    {
        Assert.Throws<AppValidationException>(() =>
            RestaurantOrderAggregator.Aggregate(
            [
                new ConfirmedOrderItemAggregationInput(1, 1, 1, "وليـمة", "صينية", MonetaryAmountAttribute.MaxSupportedDecimal18Scale2, 2)
            ]));

        var ex = Assert.Throws<ConflictException>(() =>
            RestaurantOrderAggregator.Aggregate(
            [
                new ConfirmedOrderItemAggregationInput(1, 1, 1, "سلطة", "صحن", 500.005m, 1)
            ]));
        Assert.Equal(ApiErrorCodes.FinancialLedgerInconsistent, ex.ErrorCode);
    }

    [Fact]
    public void ExportFingerprint_StableAcrossIdenticalAndVolatileData_ChangesOnExportRelevantMutations()
    {
        var itemsA = RestaurantOrderAggregator.Aggregate(
        [
            new ConfirmedOrderItemAggregationInput(1, 1, 10, "مندي", "نفر", 2500m, 2),
            new ConfirmedOrderItemAggregationInput(2, 1, 11, "زربيان", "نفر", 5400m, 1)
        ]);
        var ordersA = new ConfirmedOrderFingerprintInput[]
        {
            new(1, 1, null),
            new(2, 1, 77)
        };

        var fpBase = RestaurantOrderAggregator.ComputeExportFingerprint(
            dailySessionId: 12,
            businessDate: new DateOnly(2026, 12, 6),
            restaurantName: "مطعم الشيباني",
            confirmedOrders: ordersA,
            aggregation: itemsA);

        var fpReordered = RestaurantOrderAggregator.ComputeExportFingerprint(
            dailySessionId: 12,
            businessDate: new DateOnly(2026, 12, 6),
            restaurantName: "  مطعم الشيباني  ",
            confirmedOrders: [ordersA[1], ordersA[0]],
            aggregation: itemsA);

        Assert.Equal(fpBase, fpReordered);

        var fpRestaurantChanged = RestaurantOrderAggregator.ComputeExportFingerprint(
            12, new DateOnly(2026, 12, 6), "مطعم آخر", ordersA, itemsA);
        Assert.NotEqual(fpBase, fpRestaurantChanged);

        var fpRevisionChanged = RestaurantOrderAggregator.ComputeExportFingerprint(
            12, new DateOnly(2026, 12, 6), "مطعم الشيباني", [ordersA[0], new(2, 2, 78)], itemsA);
        Assert.NotEqual(fpBase, fpRevisionChanged);

        var itemsB = RestaurantOrderAggregator.Aggregate(
        [
            new ConfirmedOrderItemAggregationInput(1, 1, 10, "مندي", "نفر", 2500m, 3),
            new ConfirmedOrderItemAggregationInput(2, 1, 11, "زربيان", "نفر", 5400m, 1)
        ]);
        var fpItemsChanged = RestaurantOrderAggregator.ComputeExportFingerprint(
            12, new DateOnly(2026, 12, 6), "مطعم الشيباني", ordersA, itemsB);
        Assert.NotEqual(fpBase, fpItemsChanged);
    }

    [Fact]
    public void CompletionValidation_NormalAndZeroOrderRules_EnforcedInContracts()
    {
        var validRv = Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

        var normalValid = new CompleteDailySessionRequestDto(
            DailySessionCompletionMode.Normal,
            ReceiptConfirmed: true,
            RestaurantSettlementConfirmed: true,
            DeliveryFee: 1500m,
            RowVersion: validRv);
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(normalValid));

        var normalMissingConfirm = new CompleteDailySessionRequestDto(
            DailySessionCompletionMode.Normal,
            ReceiptConfirmed: true,
            RestaurantSettlementConfirmed: false,
            DeliveryFee: 0m,
            RowVersion: validRv);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(normalMissingConfirm));

        var zeroValid = new CompleteDailySessionRequestDto(
            DailySessionCompletionMode.ZeroOrder,
            ReceiptConfirmed: null,
            RestaurantSettlementConfirmed: null,
            DeliveryFee: 0m,
            RowVersion: validRv);
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(zeroValid));

        var zeroPositiveFee = new CompleteDailySessionRequestDto(
            DailySessionCompletionMode.ZeroOrder,
            ReceiptConfirmed: null,
            RestaurantSettlementConfirmed: null,
            DeliveryFee: 100m,
            RowVersion: validRv);
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(zeroPositiveFee));
    }

    [Fact]
    public void PdfRenderer_ThrowsControlledErrorOnEmptyItemsOrResourceLimits()
    {
        var emptyRenderer = CreateRenderer();
        var emptyModel = new RestaurantOrderPdfModel(
            SystemDefaults.CompanyName,
            "مطعم الحمراء",
            new DateOnly(2026, 12, 6),
            1,
            "MF-20261206-0001",
            1,
            [],
            0m,
            SystemDefaults.CurrencyCode);

        var exEmpty = Assert.Throws<BusinessRuleException>(() => emptyRenderer.Render(emptyModel));
        Assert.Equal(ApiErrorCodes.PdfGenerationFailed, exEmpty.ErrorCode);
        Assert.Equal(500, exEmpty.StatusCode);

        var limitedRenderer = CreateRenderer(new RestaurantOrderPdfOptions { MaxPages = 1, MaxItemsCount = 500 });
        var manyItems = Enumerable.Range(1, 55)
            .Select(i => new ExportAggregatedItemDto(i, $"صنف عربي رقم {i} - وجبة غداء كاملة متكاملة", "نفر", 2500m, i, 2500m * i))
            .ToArray();

        var overflowModel = new RestaurantOrderPdfModel(
            SystemDefaults.CompanyName,
            "مطعم الحمراء",
            new DateOnly(2026, 12, 6),
            2,
            "MF-20261206-0002",
            55,
            manyItems,
            manyItems.Sum(x => x.LineTotal),
            SystemDefaults.CurrencyCode);

        var exPages = Assert.Throws<BusinessRuleException>(() => limitedRenderer.Render(overflowModel));
        Assert.Equal(ApiErrorCodes.PdfGenerationFailed, exPages.ErrorCode);
    }

    [Fact]
    public void Sample01_StandardDailyOrder_RendersCleanSinglePageDocument()
    {
        var items = new ExportAggregatedItemDto[]
        {
            new(1, "مندي دجاج بلدي مع الأرز", "نفر", 2500m, 8, 20000m),
            new(2, "زربيان لحم عدني", "صحن", 5400m, 3, 16200m),
            new(3, "فحسة لحم بالبرمة", "برمة", 3500m, 4, 14000m),
            new(4, "سلطة خضراء طازجة", "صحن", 700m, 6, 4200m),
            new(5, "عصير مانجو طبيعي", "كوب", 600m, 10, 6000m),
            new(6, "خبز ملوح ساخن", "قرص", 250m, 12, 3000m)
        };

        var model = new RestaurantOrderPdfModel(
            SystemDefaults.CompanyName,
            "مطعم الشيباني الملكي",
            new DateOnly(2026, 12, 6),
            101,
            "MF-20261206-0101",
            18,
            items,
            items.Sum(i => i.LineTotal), // 63,400
            SystemDefaults.CurrencyCode);

        var pdfBytes = CreateRenderer().Render(model);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));

        using var doc = PdfDocument.Open(pdfBytes);
        Assert.Equal(1, doc.NumberOfPages);

        var page = doc.GetPage(1);
        Assert.Single(doc.GetPages());
        Assert.Contains(page.Letters.Select(l => l.FontName), f => f!.Contains("ReadexPro", StringComparison.OrdinalIgnoreCase));

        var text = page.Text.Replace("\0", string.Empty);
        Assert.Contains("mosnad.net", text);
        Assert.Contains("MF-20261206-0101", text);
        Assert.Contains("2026-12-06", text);
        Assert.Contains("63,400", text);
        Assert.Contains("2,500", text);
        Assert.DoesNotContain("OperationId", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("EmployeeShare", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Sample02_ComplexArabicAndMixedContent_RendersWithoutClippingOrFractionLoss()
    {
        var items = new ExportAggregatedItemDto[]
        {
            new(1, "وجبة شاورما دجاج Grilled Chicken عربي خاص مع البطاطس والثومية والصلصة الحارة", "وجبة كبيرة", 3250.50m, 14, 45507m),
            new(2, "كبسة لحم حاشي ملكية VIP مع المكسرات المحمصة والزبيب والسلطة اليمنية الدقوس", "نفر عائلي", 5400m, 1250, 6750000m),
            new(3, "عصير أفوكادو بالحليب والعسل (Fresh Avocado Smoothie 500ml)", "عبوة", 1125.75m, 7, 7880.25m),
            new(4, "مشكل مشويات فحم Chicken & Kebab Combo مع الحمص والمتبل", "صحن", 4800m, 5, 24000m),
            new(5, "سلطة تبولة شامية بزيت الزيتون البكر", "علبة", 850.25m, 3, 2550.75m)
        };

        var total = items.Sum(i => i.LineTotal); // 6,829,938
        var model = new RestaurantOrderPdfModel(
            SystemDefaults.CompanyName,
            "مطعم الحمراء الدمشقي - فرع حدة (Al-Hamra Grill)",
            new DateOnly(2026, 12, 7),
            204,
            "MF-20261207-0204",
            1279,
            items,
            total,
            SystemDefaults.CurrencyCode);

        var pdfBytes = CreateRenderer().Render(model);
        using var doc = PdfDocument.Open(pdfBytes);
        Assert.Equal(1, doc.NumberOfPages);

        var text = doc.GetPage(1).Text.Replace("\0", string.Empty);
        Assert.Contains("mosnad.net", text);
        Assert.Contains("3,250.50", text);
        Assert.Contains("1,125.75", text);
        Assert.Contains("7,880.25", text);
        Assert.Contains("6,750,000", text);
        Assert.Contains("6,829,938", text);
        Assert.Contains("Grilled", text);
        Assert.Contains("VIP", text);
    }

    [Fact]
    public void Sample03_MultipageArabicRtlOrder_EmbedsReadexPro_RepeatsHeaders_AndRendersVisibly()
    {
        var items = new List<ExportAggregatedItemDto>
        {
            new(1, "مندي لحم بلدي فاخر مع الأرز البسمتي والمكسرات", "نفر", 5400m, 1250, 6_750_000m),
            new(2, "زربيان عدني باللحم (سعر تاريخي سابق)", "صحن", 4800m, 12, 57_600m),
            new(3, "زربيان عدني باللحم (السعر المحدث)", "صحن", 5200m, 8, 41_600m),
            new(4, "فحسة لحم صنعاني بالبرمة مع الملوح الحار والسلطة الخضراء والشطة اليمنية", "برمة", 3500m, 15, 52_500m)
        };

        for (var i = 5; i <= 38; i++)
        {
            items.Add(new ExportAggregatedItemDto(
                i,
                $"صنف إضافي مطوّل رقم {i} — وجبة خاصة متكاملة مع المشروبات والمقبلات",
                i % 2 == 0 ? "صحن" : "حبة",
                1250.50m,
                i,
                1250.50m * i));
        }

        var grandTotal = items.Sum(x => x.LineTotal); // 7,815,815.50
        var model = new RestaurantOrderPdfModel(
            SystemDefaults.CompanyName,
            "مطعم الشيباني الملكي",
            new DateOnly(2026, 12, 8),
            42,
            "MF-20261208-0042",
            1285,
            items,
            grandTotal,
            SystemDefaults.CurrencyCode);

        var pdfBytes = CreateRenderer().Render(model);

        Assert.True(pdfBytes.Length > 4096);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));

        using (var pdfDoc = PdfDocument.Open(pdfBytes))
        {
            Assert.True(pdfDoc.NumberOfPages >= 2);

            var allTextBuilder = new StringBuilder();
            var embeddedFontNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var page in pdfDoc.GetPages())
            {
                Assert.InRange(page.Width, 594.0, 596.0);
                Assert.InRange(page.Height, 840.0, 843.0);

                var pageText = page.Text.Replace("\0", string.Empty);
                allTextBuilder.AppendLine(pageText);
                Assert.Contains("MF-20261208-0042", pageText);
                Assert.Contains("mosnad.net", pageText);

                foreach (var fn in page.Letters.Select(l => l.FontName).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
                {
                    embeddedFontNames.Add(fn!);
                }
            }

            var fullText = allTextBuilder.ToString();
            Assert.Contains(embeddedFontNames, f => f.Contains("ReadexPro-Regular", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(embeddedFontNames, f => f.Contains("ReadexPro-Medium", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(embeddedFontNames, f => f.Contains("ReadexPro-SemiBold", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(embeddedFontNames, f => f.Contains("ReadexPro-Bold", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("2026-12-08", fullText);
            Assert.Contains("1,285", fullText);
            Assert.Contains("1,250", fullText);
            Assert.Contains("5,400", fullText);
            Assert.Contains("6,750,000", fullText);
            Assert.Contains("7,815,815.50", fullText);
            Assert.DoesNotContain("OperationId", fullText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("EmployeeShare", fullText, StringComparison.OrdinalIgnoreCase);
        }

#pragma warning disable CA1416
        var renderedBitmaps = PDFtoImage.Conversion.ToImages(pdfBytes).ToList();
#pragma warning restore CA1416
        Assert.True(renderedBitmaps.Count >= 2);
        foreach (var bmp in renderedBitmaps)
        {
            Assert.True(bmp.Width > 500);
            Assert.True(bmp.Height > 700);
            bmp.Dispose();
        }
    }
}
