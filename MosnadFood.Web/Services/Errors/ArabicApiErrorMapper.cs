using MasnadFood.Core.Contracts.Common;

namespace MosnadFood.Web.Services.Errors;

/// <summary>
/// Translates backend <see cref="ApiProblemDetails"/> responses, HTTP status codes,
/// and transport exceptions into user-friendly Arabic error models while preserving
/// <c>ErrorCode</c>, <c>TraceId</c>, and validation errors without leaking internals.
/// </summary>
public static class ArabicApiErrorMapper
{
    private static readonly IReadOnlyDictionary<string, (ApiErrorCategory Category, string MessageAr, bool Retryable)> ErrorCodeMap =
        new Dictionary<string, (ApiErrorCategory, string, bool)>(StringComparer.OrdinalIgnoreCase)
        {
            [ApiErrorCodeCatalog.ValidationError] = (
                ApiErrorCategory.Validation,
                "يرجى مراجعة البيانات المدخلة والتأكد من صحتها قبل إعادة المحاولة.",
                false),
            [ApiErrorCodeCatalog.ResourceNotFound] = (
                ApiErrorCategory.NotFound,
                "العنصر المطلوب غير موجود أو لم يعد متاحاً.",
                false),
            [ApiErrorCodeCatalog.MethodNotAllowed] = (
                ApiErrorCategory.Unexpected,
                "طريقة الطلب غير مدعومة لهذا الإجراء.",
                false),
            [ApiErrorCodeCatalog.UnsupportedMediaType] = (
                ApiErrorCategory.Validation,
                "صيغة البيانات المرسلة غير مدعومة.",
                false),
            [ApiErrorCodeCatalog.RequestTooLarge] = (
                ApiErrorCategory.Validation,
                "حجم الطلب يتجاوز الحد المسموح به.",
                false),
            [ApiErrorCodeCatalog.ConcurrencyConflict] = (
                ApiErrorCategory.Conflict,
                "تم تعديل السجل من مستخدم آخر أو عبر جلسة أخرى. يرجى تحديث البيانات والمحاولة مجدداً.",
                false),
            [ApiErrorCodeCatalog.AuthUnauthorized] = (
                ApiErrorCategory.Unauthorized,
                "انتهت صلاحية جلسة الدخول أو يتطلب هذا الإجراء تسجيل الدخول مجدداً.",
                false),
            [ApiErrorCodeCatalog.AuthInvalidCredentials] = (
                ApiErrorCategory.Unauthorized,
                "اسم المستخدم أو كلمة المرور غير صحيحة.",
                false),
            [ApiErrorCodeCatalog.AuthInvalidCurrentPassword] = (
                ApiErrorCategory.Validation,
                "كلمة المرور الحالية غير صحيحة.",
                false),
            [ApiErrorCodeCatalog.AuthTokenExpired] = (
                ApiErrorCategory.Unauthorized,
                "انتهت مدة صلاحية جلسة الدخول. يرجى تسجيل الدخول مرة أخرى.",
                false),
            [ApiErrorCodeCatalog.AuthTokenRevoked] = (
                ApiErrorCategory.Unauthorized,
                "تم إنهاء جلسة الدخول الحالية. يرجى تسجيل الدخول من جديد.",
                false),
            [ApiErrorCodeCatalog.AuthAccountDisabled] = (
                ApiErrorCategory.Forbidden,
                "تم إيقاف هذا الحساب. يرجى التواصل مع مسؤول النظام.",
                false),
            [ApiErrorCodeCatalog.AuthPasswordChangeRequired] = (
                ApiErrorCategory.Forbidden,
                "يجب تغيير كلمة المرور المؤقتة قبل المتابعة إلى بوابة النظام.",
                false),
            [ApiErrorCodeCatalog.AuthForbiddenRole] = (
                ApiErrorCategory.Forbidden,
                "ليس لديك الصلاحية اللازمة للوصول إلى هذا القسم.",
                false),
            [ApiErrorCodeCatalog.AuthResourceForbidden] = (
                ApiErrorCategory.Forbidden,
                "لا تملك صلاحية عرض أو تعديل هذا السجل.",
                false),
            [ApiErrorCodeCatalog.AuthLockedOut] = (
                ApiErrorCategory.Locked,
                "تم قفل الحساب مؤقتاً بسبب محاولات دخول متكررة غير ناجحة. يرجى المحاولة لاحقاً.",
                false),
            [ApiErrorCodeCatalog.AuthWeakPassword] = (
                ApiErrorCategory.Validation,
                "كلمة المرور الجديدة لا تستوفي الشروط المطلوبة (7 إلى 128 خانة، وبدون حروف أو أرقام عربية).",
                false),
            [ApiErrorCodeCatalog.RateLimitExceeded] = (
                ApiErrorCategory.RateLimited,
                "تم إرسال عدد كبير من الطلبات خلال وقت قصير. يرجى الانتظار قليلاً ثم المحاولة مرة أخرى.",
                true),
            [ApiErrorCodeCatalog.ServiceUnavailable] = (
                ApiErrorCategory.ServiceUnavailable,
                "الخدمة غير متاحة مؤقتاً أو تعذر الاتصال بقاعدة البيانات. يرجى المحاولة بعد قليل.",
                true),
            [ApiErrorCodeCatalog.InternalServerError] = (
                ApiErrorCategory.Unexpected,
                "حدث خطأ غير متوقع في الخادم. يرجى المحاولة لاحقاً وتزويد الدعم برقم التتبع عند الحاجة.",
                false),

            // Domain error codes
            [ApiErrorCodeCatalog.EmployeeUsernameExists] = (
                ApiErrorCategory.Conflict,
                "اسم المستخدم مسجل مسبقاً لموظف آخر.",
                false),
            [ApiErrorCodeCatalog.LastAdminProtection] = (
                ApiErrorCategory.DomainRule,
                "لا يمكن إيقاف أو تخفيض صلاحية آخر مسؤول نشط في النظام.",
                false),
            [ApiErrorCodeCatalog.SelfDeactivationForbidden] = (
                ApiErrorCategory.DomainRule,
                "لا يمكنك تعطيل حسابك الشخصي أثناء تسجيل الدخول.",
                false),
            [ApiErrorCodeCatalog.SelfPasswordResetForbidden] = (
                ApiErrorCategory.DomainRule,
                "استخدم شاشة تغيير كلمة المرور لتحديث كلمة مرور حسابك الشخصي.",
                false),
            [ApiErrorCodeCatalog.CategoryNameExists] = (
                ApiErrorCategory.Conflict,
                "يوجد تصنيف طعام آخر بنفس الاسم.",
                false),
            [ApiErrorCodeCatalog.FoodItemNameExists] = (
                ApiErrorCategory.Conflict,
                "يوجد صنف طعام آخر بنفس الاسم ضمن القائمة.",
                false),
            [ApiErrorCodeCatalog.FoodItemArchived] = (
                ApiErrorCategory.DomainRule,
                "هذا الصنف مؤرشف ولا يمكن استخدامه في الطلبات الجديدة.",
                false),
            [ApiErrorCodeCatalog.FoodItemAlreadyArchived] = (
                ApiErrorCategory.Conflict,
                "تمت أرشفة هذا الصنف مسبقاً.",
                false),
            [ApiErrorCodeCatalog.EmployeeNotEligible] = (
                ApiErrorCategory.Forbidden,
                "حسابك غير مؤهل للطلب ضمن جلسة الغداء اليومية الحالية.",
                false),
            [ApiErrorCodeCatalog.OrderingSessionClosed] = (
                ApiErrorCategory.DomainRule,
                "جلسة الطلبات اليومية مغلقة حالياً ولا تقبل تعديلات جديدة.",
                false),
            [ApiErrorCodeCatalog.OrderCutoffPassed] = (
                ApiErrorCategory.DomainRule,
                "انتهى وقت استقبال الطلبات المحدد لليوم.",
                false),
            [ApiErrorCodeCatalog.InvalidSessionStateTransition] = (
                ApiErrorCategory.DomainRule,
                "حالة الجلسة اليومية الحالية لا تسمح بتنفيذ هذا الإجراء.",
                false),
            [ApiErrorCodeCatalog.InvalidOrderStateTransition] = (
                ApiErrorCategory.DomainRule,
                "حالة الطلب الحالية لا تسمح بتنفيذ هذا الإجراء.",
                false),
            [ApiErrorCodeCatalog.FoodItemUnavailable] = (
                ApiErrorCategory.DomainRule,
                "أحد الأصناف المختارة غير متاح حالياً في القائمة.",
                false),
            [ApiErrorCodeCatalog.OrderEmptyItems] = (
                ApiErrorCategory.Validation,
                "يجب أن يحتوي الطلب على صنف واحد على الأقل قبل الإرسال.",
                false),
            [ApiErrorCodeCatalog.OrderExceedsMaxLimit] = (
                ApiErrorCategory.DomainRule,
                "تجاوز إجمالي الطلب الحد الأقصى المسموح به للغداء اليومي.",
                false),
            [ApiErrorCodeCatalog.MenuPriceChanged] = (
                ApiErrorCategory.Conflict,
                "تغيّر سعر أحد الأصناف في القائمة. يرجى مراجعة الأسعار المحدثة قبل تأكيد الطلب.",
                false),
            [ApiErrorCodeCatalog.OrderRevisionConflict] = (
                ApiErrorCategory.Conflict,
                "تغيّر إصدار الطلب نتيجة تعديل أحدث. يرجى تحديث تفاصيل الطلب والمحاولة مجدداً.",
                false),
            [ApiErrorCodeCatalog.OrderNotConfirmedForCollection] = (
                ApiErrorCategory.DomainRule,
                "لا يمكن تحصيل المبلغ إلا للطلبات المؤكدة فقط.",
                false),
            [ApiErrorCodeCatalog.OrderHasNoExcess] = (
                ApiErrorCategory.DomainRule,
                "لا يوجد مبلغ زيادة مستحق للتحصيل على هذا الطلب.",
                false),
            [ApiErrorCodeCatalog.CollectionWindowNotEnded] = (
                ApiErrorCategory.DomainRule,
                "لا يمكن تحصيل الزيادة النقدية قبل إغلاق نافذة استقبال الطلبات.",
                false),
            [ApiErrorCodeCatalog.ExcessAlreadyCollected] = (
                ApiErrorCategory.Conflict,
                "تم تحصيل مبلغ الزيادة لهذا الطلب مسبقاً.",
                false),
            [ApiErrorCodeCatalog.PaymentNotFound] = (
                ApiErrorCategory.NotFound,
                "حركة التحصيل المطلوبة غير موجودة.",
                false),
            [ApiErrorCodeCatalog.PaymentAlreadyReversed] = (
                ApiErrorCategory.Conflict,
                "تم عكس هذه العملية المالية مسبقاً.",
                false),
            [ApiErrorCodeCatalog.PaymentNotCollectionTransaction] = (
                ApiErrorCategory.DomainRule,
                "يمكن عكس حركات التحصيل النقدي الأصلية فقط.",
                false),
            [ApiErrorCodeCatalog.ReversalReasonRequired] = (
                ApiErrorCategory.Validation,
                "يرجى إدخال سبب واضح لعملية عكس الدفع.",
                false),
            [ApiErrorCodeCatalog.ReversalBlockedAfterCompletion] = (
                ApiErrorCategory.DomainRule,
                "لا يمكن عكس المدفوعات بعد إتمام وإقفال الجلسة اليومية.",
                false),
            [ApiErrorCodeCatalog.OperationIdConflict] = (
                ApiErrorCategory.Conflict,
                "تعارض في معرف العملية المالية. يرجى تحديث الحالة وإعادة إرسال العملية كعملية جديدة عند الحاجة.",
                false),
            [ApiErrorCodeCatalog.FinancialLedgerInconsistent] = (
                ApiErrorCategory.Conflict,
                "تعذر التحقق من توازن السجل المالي للطلب. يرجى تحديث الصفحة ومراجعة الدفتر المالي.",
                false),
            [ApiErrorCodeCatalog.SessionExportBlockedPendingApprovals] = (
                ApiErrorCategory.DomainRule,
                "لا يمكن تصدير طلب المطعم لوجود طلبات تتجاوز الميزانية بانتظار الاعتماد أو الرفض.",
                false),
            [ApiErrorCodeCatalog.ExportNoConfirmedOrders] = (
                ApiErrorCategory.DomainRule,
                "لا توجد طلبات مؤكدة لتصديرها في هذه الجلسة. يمكنك إكمال الجلسة كجلسة بلا طلبات.",
                false),
            [ApiErrorCodeCatalog.HistoricalExportUnavailable] = (
                ApiErrorCategory.NotFound,
                "ملف التصدير التاريخي غير متوفر لهذه الجلسة.",
                false),
            [ApiErrorCodeCatalog.ExportSnapshotChanged] = (
                ApiErrorCategory.Conflict,
                "تغيّرت بيانات الجلسة أثناء التصدير. يرجى إعادة معاينة الطلبات ثم التصدير مجدداً.",
                false),
            [ApiErrorCodeCatalog.PdfGenerationFailed] = (
                ApiErrorCategory.ServiceUnavailable,
                "تعذر إنشاء ملف PDF لطلب المطعم حالياً. يرجى المحاولة مرة أخرى.",
                true),
            [ApiErrorCodeCatalog.InvalidCompletionMode] = (
                ApiErrorCategory.DomainRule,
                "وضع إكمال الجلسة المختار غير متوافق مع حالة الطلبات المؤكدة الحالية.",
                false),
            [ApiErrorCodeCatalog.SessionCompletionBlockedUnpaidExcess] = (
                ApiErrorCategory.DomainRule,
                "لا يمكن إكمال الجلسة اليومية لوجود مبالغ زيادة غير محصّلة على الموظفين.",
                false),
            [ApiErrorCodeCatalog.ImageInvalidFormat] = (
                ApiErrorCategory.Validation,
                "صيغة الصورة غير صالحة أو الملف تالف. يُسمح فقط بصور JPEG وPNG وWebP.",
                false),
            [ApiErrorCodeCatalog.ImageTooLarge] = (
                ApiErrorCategory.Validation,
                "حجم الصورة يتجاوز الحد الأقصى المسموح به (5 ميجابايت).",
                false)
        };

    public static ApiError FromProblemDetails(ApiProblemDetails problem, int statusCode)
    {
        ArgumentNullException.ThrowIfNull(problem);

        var code = string.IsNullOrWhiteSpace(problem.ErrorCode)
            ? FallbackErrorCodeForStatus(statusCode)
            : problem.ErrorCode.Trim();

        IReadOnlyDictionary<string, string[]>? fieldErrors = null;
        if (problem.Errors is { Count: > 0 })
        {
            var normalized = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in problem.Errors)
            {
                if (entry.Value is { Length: > 0 })
                {
                    normalized[entry.Key] = entry.Value;
                }
            }

            if (normalized.Count > 0)
            {
                fieldErrors = normalized;
            }
        }

        if (ErrorCodeMap.TryGetValue(code, out var mapped))
        {
            return new ApiError(
                HttpStatusCode: statusCode,
                ErrorCode: code,
                Category: mapped.Category,
                UserMessageAr: mapped.MessageAr,
                TraceId: problem.TraceId,
                FieldErrors: fieldErrors,
                IsRetryable: mapped.Retryable);
        }

        return FromStatusCode(statusCode, code, problem.TraceId, fieldErrors);
    }

    public static ApiError FromStatusCode(
        int statusCode,
        string? errorCode = null,
        string? traceId = null,
        IReadOnlyDictionary<string, string[]>? fieldErrors = null)
    {
        var code = string.IsNullOrWhiteSpace(errorCode)
            ? FallbackErrorCodeForStatus(statusCode)
            : errorCode.Trim();

        var (category, messageAr, retryable) = statusCode switch
        {
            400 => (ApiErrorCategory.Validation, "الطلب يحتوي على بيانات غير صالحة. يرجى التحقق والمحاولة مجدداً.", false),
            401 => (ApiErrorCategory.Unauthorized, "يرجى تسجيل الدخول للمتابعة.", false),
            403 => (ApiErrorCategory.Forbidden, "ليست لديك صلاحية تنفيذ هذا الإجراء.", false),
            404 => (ApiErrorCategory.NotFound, "لم يتم العثور على المورد المطلوب.", false),
            409 => (ApiErrorCategory.Conflict, "تعارضت العملية مع تحديث أحدث. يرجى تحديث البيانات والمحاولة مرة أخرى.", false),
            422 => (ApiErrorCategory.DomainRule, "تعذر تنفيذ العملية لتعارضها مع قواعد العمل المعتمدة.", false),
            423 => (ApiErrorCategory.Locked, "الحساب مقفل مؤقتاً. يرجى المحاولة لاحقاً.", false),
            429 => (ApiErrorCategory.RateLimited, "تم تجاوز الحد المسموح من الطلبات. يرجى الانتظار قليلاً ثم المحاولة.", true),
            503 => (ApiErrorCategory.ServiceUnavailable, "الخدمة غير متاحة مؤقتاً. يرجى المحاولة بعد قليل.", true),
            >= 500 => (ApiErrorCategory.Unexpected, "حدث خطأ غير متوقع في الخادم. يرجى المحاولة لاحقاً.", false),
            _ => (ApiErrorCategory.Unexpected, "تعذر إتمام الطلب حالياً. يرجى المحاولة مرة أخرى.", false)
        };

        return new ApiError(
            HttpStatusCode: statusCode,
            ErrorCode: code,
            Category: category,
            UserMessageAr: messageAr,
            TraceId: traceId,
            FieldErrors: fieldErrors,
            IsRetryable: retryable);
    }

    public static ApiError FromNetworkException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return new ApiError(
            HttpStatusCode: null,
            ErrorCode: ApiErrorCodeCatalog.ClientNetworkError,
            Category: ApiErrorCategory.NetworkFailure,
            UserMessageAr: "تعذر الاتصال بخادم مسند فود. يرجى التحقق من الاتصال ثم المحاولة مجدداً.",
            IsRetryable: true);
    }

    public static ApiError FromTimeout() =>
        new(
            HttpStatusCode: null,
            ErrorCode: ApiErrorCodeCatalog.ClientRequestTimeout,
            Category: ApiErrorCategory.Timeout,
            UserMessageAr: "استغرق الخادم وقتاً أطول من المعتاد للرد. يرجى المحاولة مرة أخرى.",
            IsRetryable: true);

    public static ApiError FromCancellation() =>
        new(
            HttpStatusCode: null,
            ErrorCode: ApiErrorCodeCatalog.ClientRequestCancelled,
            Category: ApiErrorCategory.Cancelled,
            UserMessageAr: "تم إلغاء الطلب قبل اكتماله.",
            IsRetryable: false);

    public static ApiError FromInvalidPayload() =>
        new(
            HttpStatusCode: null,
            ErrorCode: ApiErrorCodeCatalog.ClientInvalidResponse,
            Category: ApiErrorCategory.InvalidPayload,
            UserMessageAr: "تم استلام استجابة غير متوقعة من الخادم.",
            IsRetryable: false);

    private static string FallbackErrorCodeForStatus(int statusCode) =>
        statusCode switch
        {
            400 => ApiErrorCodeCatalog.ValidationError,
            401 => ApiErrorCodeCatalog.AuthUnauthorized,
            403 => ApiErrorCodeCatalog.AuthResourceForbidden,
            404 => ApiErrorCodeCatalog.ResourceNotFound,
            409 => ApiErrorCodeCatalog.ConcurrencyConflict,
            422 => ApiErrorCodeCatalog.InvalidOrderStateTransition,
            423 => ApiErrorCodeCatalog.AuthLockedOut,
            429 => ApiErrorCodeCatalog.RateLimitExceeded,
            503 => ApiErrorCodeCatalog.ServiceUnavailable,
            >= 500 => ApiErrorCodeCatalog.InternalServerError,
            _ => "HTTP_ERROR"
        };
}
