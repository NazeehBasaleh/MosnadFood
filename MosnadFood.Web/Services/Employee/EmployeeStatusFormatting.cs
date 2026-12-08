using System.Globalization;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.UI.Core;

namespace MosnadFood.Web.Services.Employee;

public static class EmployeeStatusFormatting
{
    public static string FormatMoney(decimal amount, string currency = "YER")
    {
        var displayCurrency = string.IsNullOrWhiteSpace(currency) ||
                              string.Equals(currency, "YER", StringComparison.OrdinalIgnoreCase)
            ? "ر.ي"
            : currency.Trim();

        return string.Format(CultureInfo.InvariantCulture, "{0:N0} {1}", amount, displayCurrency);
    }

    public static string FormatCountdown(int remainingSeconds)
    {
        if (remainingSeconds <= 0)
        {
            return "00:00:00";
        }

        var span = TimeSpan.FromSeconds(remainingSeconds);
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0:D2}:{1:D2}:{2:D2}",
            (int)span.TotalHours,
            span.Minutes,
            span.Seconds);
    }

    public static (string LabelAr, BadgeVariant Badge, string HintAr) DescribeSession(CurrentDailySessionDto session)
    {
        ArgumentNullException.ThrowIfNull(session);

        return session.OperationalStatus switch
        {
            SessionOperationalStatus.Open when session.CanOrder => (
                "مفتوحة للطلب",
                BadgeVariant.Open,
                "يمكنك اختيار وجبتك وتأكيد الطلب قبل موعد الإغلاق."),
            SessionOperationalStatus.Open => (
                "مفتوحة (غير مؤهل)",
                BadgeVariant.Neutral,
                "حسابك غير مؤهل للطلب ضمن جلسة اليوم الحالية."),
            SessionOperationalStatus.NotStarted => (
                "لم تبدأ بعد",
                BadgeVariant.Preparing,
                "ستُفتح جلسة الغداء تلقائياً عند وقت الفتح المحدد."),
            SessionOperationalStatus.Closed => (
                "مغلقة",
                BadgeVariant.Closed,
                "انتهى وقت استقبال طلبات اليوم وتم إغلاق الجلسة."),
            SessionOperationalStatus.Exported => (
                "تم التصدير للمطعم",
                BadgeVariant.Delivering,
                "تم تصدير الطلبات المجمعة إلى المطعم."),
            SessionOperationalStatus.Completed => (
                "مكتملة",
                BadgeVariant.Open,
                "تم إتمام جلسة الغداء اليومية."),
            SessionOperationalStatus.EmployeeNotEligible => (
                "غير مؤهل اليوم",
                BadgeVariant.Closed,
                "حسابك غير مشمول في جلسة الغداء اليومية."),
            SessionOperationalStatus.SystemNotConfigured => (
                "النظام غير مهيأ",
                BadgeVariant.Preparing,
                "لم يتم استكمال إعدادات المطعم والميزانية بعد."),
            SessionOperationalStatus.MissingSessionInsideWindow => (
                "بانتظار فتح الجلسة",
                BadgeVariant.Preparing,
                "الجلسة اليومية لم تُفتح بعد داخل نافذة العمل."),
            SessionOperationalStatus.MissedSession => (
                "لا توجد جلسة اليوم",
                BadgeVariant.Neutral,
                "لم تُنشأ جلسة غداء لهذا اليوم."),
            _ => ("غير محدد", BadgeVariant.Neutral, string.Empty)
        };
    }

    public static (string LabelAr, BadgeVariant Badge) DescribeOrderStatus(OrderStatus? status) =>
        status switch
        {
            OrderStatus.Draft => ("مسودة", BadgeVariant.Neutral),
            OrderStatus.PendingApproval => ("بانتظار الموافقة", BadgeVariant.Preparing),
            OrderStatus.Confirmed => ("مؤكد", BadgeVariant.Open),
            OrderStatus.Rejected => ("مرفوض", BadgeVariant.Closed),
            OrderStatus.Cancelled => ("ملغي", BadgeVariant.Neutral),
            _ => ("لا يوجد طلب", BadgeVariant.Neutral)
        };

    public static (string LabelAr, BadgeVariant Badge) DescribeExcessPayment(ExcessPaymentStatus? status) =>
        status switch
        {
            ExcessPaymentStatus.NotRequired => ("بدون زيادة", BadgeVariant.Neutral),
            ExcessPaymentStatus.Unpaid => ("بانتظار التحصيل", BadgeVariant.Preparing),
            ExcessPaymentStatus.Paid => ("تم التحصيل", BadgeVariant.Open),
            _ => ("غير محدد", BadgeVariant.Neutral)
        };
}
