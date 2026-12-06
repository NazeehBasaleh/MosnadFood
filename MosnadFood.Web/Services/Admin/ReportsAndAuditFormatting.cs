using System.Globalization;
using System.Text.Json;
using MasnadFood.Core.Contracts.Reports;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.UI.Core;
using MosnadFood.Web.Services.Employee;

namespace MosnadFood.Web.Services.Admin;

public enum ReportPeriodPreset
{
    Daily = 0,
    Weekly = 1,
    Monthly = 2,
    Custom = 3
}

public sealed record AuditFieldDiffRow(
    string RawKey,
    string LabelAr,
    string OldValue,
    string NewValue);

public static class ReportsAndAuditFormatting
{
    public const int MaxReportRangeDays = 366;

    public static (DateOnly FromDate, DateOnly ToDate) ResolvePresetRange(
        ReportPeriodPreset preset,
        DateOnly referenceDate) =>
        preset switch
        {
            ReportPeriodPreset.Daily => (referenceDate, referenceDate),
            ReportPeriodPreset.Weekly => (referenceDate.AddDays(-6), referenceDate),
            ReportPeriodPreset.Monthly => (new DateOnly(referenceDate.Year, referenceDate.Month, 1), referenceDate),
            _ => (referenceDate.AddDays(-6), referenceDate)
        };

    public static string? ValidateDateRange(DateOnly? fromDate, DateOnly? toDate)
    {
        if (!fromDate.HasValue || !toDate.HasValue)
        {
            return "يرجى تحديد تاريخ البداية وتاريخ النهاية.";
        }

        if (fromDate.Value > toDate.Value)
        {
            return "يجب أن يكون تاريخ البداية أسبق من أو مساوياً لتاريخ النهاية.";
        }

        var spanDays = toDate.Value.DayNumber - fromDate.Value.DayNumber + 1;
        if (spanDays > MaxReportRangeDays)
        {
            return $"نطاق التقرير ({spanDays} يوماً) يتجاوز الحد الأقصى المسموح به ({MaxReportRangeDays} يوماً).";
        }

        return null;
    }

    public static string FormatNullableMoney(
        decimal? amount,
        string currencyCode,
        string unknownLabel = "غير محدد بعد") =>
        amount.HasValue
            ? EmployeeStatusFormatting.FormatMoney(amount.Value, currencyCode)
            : unknownLabel;

    public static (string LabelAr, string DescriptionAr, BadgeVariant Badge) DescribeCompletenessStatus(
        FinancialCompletenessStatus status) =>
        status switch
        {
            FinancialCompletenessStatus.Complete => (
                "مكتمل مالياً",
                "اكتملت جميع الاعتمادات والتحصيلات وأُدخلت رسوم التوصيل المعتمدة.",
                BadgeVariant.Open),
            FinancialCompletenessStatus.PendingApprovals => (
                "بانتظار الاعتمادات",
                "توجد طلبات متجاوزة للميزانية لم تُحسم بعد بالاعتماد أو الرفض.",
                BadgeVariant.Preparing),
            FinancialCompletenessStatus.AwaitingExcessCollection => (
                "بانتظار التحصيل النقدي",
                "لا تزال هناك مبالغ زيادة مستحقة على الموظفين لم تُحصّل بعد.",
                BadgeVariant.Preparing),
            FinancialCompletenessStatus.AwaitingDeliveryFee => (
                "بانتظار رسوم التوصيل",
                "رسوم التوصيل النهائية غير مسجلة بعد؛ الإجمالي الكلي غير مكتمل.",
                BadgeVariant.Delivering),
            FinancialCompletenessStatus.AwaitingCollectionAndDelivery => (
                "بانتظار التحصيل والتوصيل",
                "توجد زيادات غير محصّلة كما أن رسوم التوصيل لم تُسجّل بعد.",
                BadgeVariant.Preparing),
            FinancialCompletenessStatus.SessionNotClosed => (
                "جلسة قيد التشغيل",
                "الجلسة ما زالت مفتوحة أو لم تُغلق نافذة الطلبات الخاصة بها بعد.",
                BadgeVariant.Neutral),
            FinancialCompletenessStatus.ZeroOrderCompleted => (
                "مكتملة بلا طلبات",
                "أُقفلت الجلسة بصفر طلبات مؤكدة وصفر رسوم وتكاليف.",
                BadgeVariant.Primary),
            FinancialCompletenessStatus.MissingSession => (
                "جلسة مفقودة",
                "لم تُسجّل جلسة يومية لهذا التاريخ في النظام.",
                BadgeVariant.Closed),
            _ => ("غير محدد", "حالة مالية غير معروفة.", BadgeVariant.Neutral)
        };

    public static (string LabelAr, BadgeVariant Badge) DescribeActorType(AuditActorType actorType) =>
        actorType switch
        {
            AuditActorType.User => ("مستخدم", BadgeVariant.Primary),
            AuditActorType.System => ("النظام الآلي", BadgeVariant.Neutral),
            _ => ("غير محدد", BadgeVariant.Neutral)
        };
}

public static class AuditChangeFormatter
{
    private static readonly IReadOnlyDictionary<string, string> ActionLabels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["UserLogin"] = "تسجيل دخول",
            ["UserLogout"] = "تسجيل خروج",
            ["PasswordChanged"] = "تغيير كلمة المرور",
            ["EmployeeCreated"] = "إضافة موظف",
            ["EmployeeUpdated"] = "تعديل بيانات موظف",
            ["EmployeeStatusChanged"] = "تغيير حالة موظف",
            ["EmployeePasswordReset"] = "إعادة تعيين كلمة مرور موظف",
            ["SystemSettingsUpdated"] = "تحديث إعدادات النظام",
            ["FoodCategoryCreated"] = "إضافة تصنيف طعام",
            ["FoodCategoryUpdated"] = "تعديل تصنيف طعام",
            ["FoodItemCreated"] = "إضافة صنف طعام",
            ["FoodItemUpdated"] = "تعديل صنف طعام",
            ["FoodItemPriceUpdated"] = "تعديل سعر صنف",
            ["FoodItemAvailabilityChanged"] = "تغيير توفر صنف",
            ["FoodItemArchived"] = "أرشفة صنف طعام",
            ["DailySessionOpened"] = "فتح جلسة يومية",
            ["DailySessionClosed"] = "إغلاق جلسة يومية",
            ["DailySessionExported"] = "تصدير طلب المطعم",
            ["DailySessionCompleted"] = "إتمام جلسة يومية",
            ["DailySessionZeroOrderCompleted"] = "إتمام جلسة بلا طلبات",
            ["OrderSubmitted"] = "إرسال طلب موظف",
            ["OrderUpdated"] = "تحديث طلب موظف",
            ["OrderCancelled"] = "إلغاء طلب موظف",
            ["OrderApproved"] = "اعتماد طلب متجاوز",
            ["OrderRejected"] = "رفض طلب متجاوز",
            ["OrderExcessCollected"] = "تحصيل زيادة نقدية",
            ["OrderPaymentReversed"] = "عكس حركة تحصيل"
        };

    private static readonly IReadOnlyDictionary<string, string> EntityLabels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ApplicationUser"] = "مستخدم / موظف",
            ["SystemSetting"] = "إعدادات النظام",
            ["FoodCategory"] = "تصنيف طعام",
            ["FoodItem"] = "صنف طعام",
            ["DailySession"] = "جلسة يومية",
            ["Order"] = "طلب موظف",
            ["OrderApproval"] = "اعتماد طلب",
            ["OrderPayment"] = "حركة تحصيل"
        };

    private static readonly IReadOnlyDictionary<string, string> FieldLabels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["companyName"] = "اسم الشركة",
            ["restaurantName"] = "اسم المطعم",
            ["basicBudget"] = "الميزانية الأساسية",
            ["allowedBudgetExcess"] = "الحد الأقصى للزيادة",
            ["openingTime"] = "وقت الفتح",
            ["closingTime"] = "وقت الإغلاق",
            ["fullName"] = "الاسم الكامل",
            ["userName"] = "اسم المستخدم",
            ["phoneNumber"] = "رقم الهاتف",
            ["isActive"] = "الحالة النشطة",
            ["isAvailable"] = "التوفر",
            ["isArchived"] = "مؤرشف",
            ["price"] = "السعر",
            ["status"] = "الحالة",
            ["previousStatus"] = "الحالة السابقة",
            ["newStatus"] = "الحالة الجديدة",
            ["deliveryFee"] = "رسوم التوصيل",
            ["totalMealCost"] = "إجمالي الوجبات",
            ["totalCompanyFoodShare"] = "حصة الشركة للطعام",
            ["totalEmployeeExcess"] = "زيادة الموظفين",
            ["totalCollectedExcess"] = "المحصّل",
            ["totalOutstandingExcess"] = "المتبقي غير المحصّل",
            ["companyTotalCost"] = "إجمالي تكلفة الشركة",
            ["grandTotal"] = "الإجمالي الكلي",
            ["confirmedOrdersCount"] = "الطلبات المؤكدة",
            ["completionMode"] = "وضع الإتمام",
            ["receiptConfirmed"] = "تأكيد الاستلام",
            ["restaurantSettlementConfirmed"] = "تأكيد تسوية المطعم",
            ["decision"] = "القرار",
            ["decisionNote"] = "ملاحظة القرار",
            ["amount"] = "المبلغ",
            ["note"] = "الملاحظة",
            ["reason"] = "السبب",
            ["businessDate"] = "تاريخ الجلسة",
            ["dailySessionId"] = "رقم الجلسة",
            ["orderId"] = "رقم الطلب",
            ["orderRevision"] = "رقم المراجعة"
        };

    public static string FormatActionAr(string action) =>
        ActionLabels.TryGetValue(action, out var label) ? label : action;

    public static string FormatEntityTypeAr(string entityType) =>
        EntityLabels.TryGetValue(entityType, out var label) ? label : entityType;

    public static string BuildChangeSummary(string? oldJson, string? newJson)
    {
        var rows = BuildDiffRows(oldJson, newJson);
        if (rows.Count == 0)
        {
            return "لا توجد قيم مسجلة";
        }

        var preview = rows
            .Take(2)
            .Select(r => $"{r.LabelAr}: {(r.NewValue != "—" ? r.NewValue : r.OldValue)}");

        var joined = string.Join(" · ", preview);
        return rows.Count > 2 ? $"{joined} (+{rows.Count - 2})" : joined;
    }

    public static IReadOnlyList<AuditFieldDiffRow> BuildDiffRows(string? oldJson, string? newJson)
    {
        var oldMap = ParseFlatMap(oldJson);
        var newMap = ParseFlatMap(newJson);

        if (oldMap.Count == 0 && newMap.Count == 0)
        {
            return [];
        }

        var orderedKeys = oldMap.Keys
            .Concat(newMap.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var rows = new List<AuditFieldDiffRow>(orderedKeys.Count);
        foreach (var key in orderedKeys)
        {
            var oldVal = oldMap.TryGetValue(key, out var o) ? o : "—";
            var newVal = newMap.TryGetValue(key, out var n) ? n : "—";
            rows.Add(new AuditFieldDiffRow(key, ResolveFieldLabel(key), oldVal, newVal));
        }

        return rows;
    }

    private static string ResolveFieldLabel(string key)
    {
        var leaf = key.Split('.').LastOrDefault() ?? key;
        return FieldLabels.TryGetValue(key, out var exact)
            ? exact
            : FieldLabels.TryGetValue(leaf, out var leafLabel)
                ? leafLabel
                : key;
    }

    private static Dictionary<string, string> ParseFlatMap(string? json)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json))
        {
            return map;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            FlattenElement(doc.RootElement, string.Empty, map);
        }
        catch (JsonException)
        {
            map["raw"] = json.Trim();
        }

        return map;
    }

    private static void FlattenElement(JsonElement element, string prefix, Dictionary<string, string> target)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    var key = string.IsNullOrEmpty(prefix) ? prop.Name : $"{prefix}.{prop.Name}";
                    FlattenElement(prop.Value, key, target);
                }
                break;

            case JsonValueKind.Array:
                target[string.IsNullOrEmpty(prefix) ? "items" : prefix] = $"{element.GetArrayLength()} عنصر";
                break;

            default:
                target[string.IsNullOrEmpty(prefix) ? "value" : prefix] = FormatScalar(element);
                break;
        }
    }

    private static string FormatScalar(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.True => "نعم",
            JsonValueKind.False => "لا",
            JsonValueKind.Null or JsonValueKind.Undefined => "—",
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.String => element.GetString() ?? "—",
            _ => element.GetRawText()
        };
}
