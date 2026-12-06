using System.ComponentModel.DataAnnotations;
using System.Globalization;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MosnadFood.Web.Services.Admin;

public sealed class NormalSessionCompletionFormModel : IValidatableObject
{
    public int DailySessionId { get; init; }
    public string RowVersion { get; init; } = string.Empty;
    public decimal TotalMealCost { get; init; }
    public decimal TotalCompanyFoodShare { get; init; }
    public string CurrencyCode { get; init; } = SystemDefaults.CurrencyCode;

    public string? DeliveryFeeText { get; set; } = "0";
    public bool ReceiptConfirmed { get; set; }
    public bool RestaurantSettlementConfirmed { get; set; }

    public static NormalSessionCompletionFormModel FromSession(
        DailySessionDetailDto session,
        string currencyCode = SystemDefaults.CurrencyCode)
    {
        ArgumentNullException.ThrowIfNull(session);

        return new NormalSessionCompletionFormModel
        {
            DailySessionId = session.Id,
            RowVersion = session.RowVersion,
            TotalMealCost = session.TotalMealCost,
            TotalCompanyFoodShare = session.TotalCompanyFoodShare,
            CurrencyCode = currencyCode,
            DeliveryFeeText = session.DeliveryFee.HasValue
                ? session.DeliveryFee.Value.ToString("0.##", CultureInfo.InvariantCulture)
                : "0"
        };
    }

    public bool TryParseDeliveryFee(out decimal deliveryFee)
    {
        deliveryFee = 0m;
        if (string.IsNullOrWhiteSpace(DeliveryFeeText))
        {
            return false;
        }

        var normalized = DeliveryFeeText.Trim();
        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        if (parsed < 0m
            || parsed > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2
            || decimal.Round(parsed, 2, MidpointRounding.ToZero) != parsed)
        {
            return false;
        }

        try
        {
            checked
            {
                _ = TotalCompanyFoodShare + parsed;
                _ = TotalMealCost + parsed;
            }
        }
        catch (OverflowException)
        {
            return false;
        }

        if (TotalCompanyFoodShare + parsed > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2
            || TotalMealCost + parsed > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2)
        {
            return false;
        }

        deliveryFee = parsed;
        return true;
    }

    public decimal? PreviewCompanyTotalCost =>
        TryParseDeliveryFee(out var fee) ? TotalCompanyFoodShare + fee : null;

    public decimal? PreviewGrandTotal =>
        TryParseDeliveryFee(out var fee) ? TotalMealCost + fee : null;

    public CompleteDailySessionRequestDto ToRequest()
    {
        if (!TryParseDeliveryFee(out var deliveryFee))
        {
            throw new InvalidOperationException("Cannot build completion request with an invalid delivery fee.");
        }

        return new CompleteDailySessionRequestDto(
            CompletionMode: DailySessionCompletionMode.Normal,
            ReceiptConfirmed: ReceiptConfirmed,
            RestaurantSettlementConfirmed: RestaurantSettlementConfirmed,
            DeliveryFee: deliveryFee,
            RowVersion: RowVersion);
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrWhiteSpace(RowVersion))
        {
            yield return new ValidationResult(
                "رمز تزامن الجلسة مفقود. يرجى تحديث بيانات الجلسة.",
                [nameof(RowVersion)]);
        }

        if (!TryParseDeliveryFee(out _))
        {
            yield return new ValidationResult(
                "أدخل رسوم توصيل صحيحة غير سالبة وبحد أقصى منزلتين عشريتين.",
                [nameof(DeliveryFeeText)]);
        }

        if (!ReceiptConfirmed)
        {
            yield return new ValidationResult(
                "يجب تأكيد استلام الطلب كاملاً من المطعم.",
                [nameof(ReceiptConfirmed)]);
        }

        if (!RestaurantSettlementConfirmed)
        {
            yield return new ValidationResult(
                "يجب تأكيد إتمام التسوية المالية مع المطعم.",
                [nameof(RestaurantSettlementConfirmed)]);
        }
    }
}

public static class DailySessionSettlementRules
{
    public static ConcurrencyCommandDto CreateExportCommand(string rowVersion) =>
        new(rowVersion);

    public static CompleteDailySessionRequestDto CreateZeroOrderRequest(string rowVersion) =>
        new(
            CompletionMode: DailySessionCompletionMode.ZeroOrder,
            ReceiptConfirmed: null,
            RestaurantSettlementConfirmed: null,
            DeliveryFee: 0m,
            RowVersion: rowVersion);

    public static bool CanDownloadHistoricalPdf(DailySessionDetailDto session) =>
        session.Status is DailySessionStatus.Exported or DailySessionStatus.Completed
        && session.ExportedAtUtc.HasValue
        && session.ConfirmedOrdersCount > 0;

    public static (string TitleAr, string DescriptionAr)? DescribeExportBlockAr(
        DailySessionDetailDto session,
        DailySessionExportPreviewDto? preview)
    {
        ArgumentNullException.ThrowIfNull(session);

        var pending = Math.Max(session.PendingApprovalOrdersCount, preview?.PendingApprovalsCount ?? 0);
        if (pending > 0)
        {
            return (
                "التصدير محظور بانتظار الاعتمادات",
                $"يوجد حالياً {pending} طلب/طلبات تتجاوز الميزانية بانتظار الاعتماد أو الرفض. يجب حسم جميع طلبات الاعتماد أولاً قبل تصدير طلب المطعم.");
        }

        if (session.Status == DailySessionStatus.Scheduled)
        {
            return ("الجلسة لم تفتح بعد", "هذه الجلسة مجدولة ولم تبدأ نافذة الطلبات الخاصة بها بعد.");
        }

        if (session.Status == DailySessionStatus.Open)
        {
            return ("نافذة الطلبات ما زالت مفتوحة", "يتاح تصدير طلب المطعم تلقائياً بعد إغلاق نافذة استقبال الطلبات اليومية.");
        }

        if (session.Status == DailySessionStatus.Closed && session.ConfirmedOrdersCount == 0)
        {
            return (
                "لا توجد طلبات مؤكدة للتصدير",
                "تحتوي الجلسة على صفر طلبات مؤكدة؛ يمكنك إتمامها مباشرة عبر خيار «إتمام جلسة بلا طلبات» أدناه.");
        }

        if (session.Status == DailySessionStatus.Closed && !session.CanExport)
        {
            return (
                "نافذة الطلبات لم تنتهِ بعد",
                "لا يمكن تصدير طلب المطعم قبل انتهاء وقت الإغلاق المحدد للجلسة.");
        }

        return null;
    }
}
