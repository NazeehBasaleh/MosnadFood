namespace MosnadFood.Web.Services.Errors;

/// <summary>
/// Authoritative frontend catalog of backend <c>errorCode</c> values returned in RFC 9457
/// <c>ApiProblemDetails</c> responses.
/// </summary>
public static class ApiErrorCodeCatalog
{
    public const string ValidationError = "VALIDATION_ERROR";
    public const string ResourceNotFound = "RESOURCE_NOT_FOUND";
    public const string MethodNotAllowed = "METHOD_NOT_ALLOWED";
    public const string UnsupportedMediaType = "UNSUPPORTED_MEDIA_TYPE";
    public const string RequestTooLarge = "REQUEST_TOO_LARGE";
    public const string ConcurrencyConflict = "CONCURRENCY_CONFLICT";
    public const string AuthUnauthorized = "AUTH_UNAUTHORIZED";
    public const string AuthInvalidCredentials = "AUTH_INVALID_CREDENTIALS";
    public const string AuthInvalidCurrentPassword = "AUTH_INVALID_CURRENT_PASSWORD";
    public const string AuthTokenExpired = "AUTH_TOKEN_EXPIRED";
    public const string AuthTokenRevoked = "AUTH_TOKEN_REVOKED";
    public const string AuthAccountDisabled = "AUTH_ACCOUNT_DISABLED";
    public const string AuthPasswordChangeRequired = "AUTH_PASSWORD_CHANGE_REQUIRED";
    public const string AuthForbiddenRole = "AUTH_FORBIDDEN_ROLE";
    public const string AuthResourceForbidden = "AUTH_RESOURCE_FORBIDDEN";
    public const string AuthLockedOut = "AUTH_LOCKED_OUT";
    public const string AuthWeakPassword = "AUTH_WEAK_PASSWORD";
    public const string RateLimitExceeded = "RATE_LIMIT_EXCEEDED";
    public const string ServiceUnavailable = "SERVICE_UNAVAILABLE";
    public const string InternalServerError = "INTERNAL_SERVER_ERROR";

    public const string EmployeeUsernameExists = "EMPLOYEE_USERNAME_EXISTS";
    public const string LastAdminProtection = "LAST_ADMIN_PROTECTION";
    public const string SelfDeactivationForbidden = "SELF_DEACTIVATION_FORBIDDEN";
    public const string SelfPasswordResetForbidden = "SELF_PASSWORD_RESET_FORBIDDEN";
    public const string CategoryNameExists = "CATEGORY_NAME_EXISTS";
    public const string FoodItemNameExists = "FOOD_ITEM_NAME_EXISTS";
    public const string FoodItemArchived = "FOOD_ITEM_ARCHIVED";
    public const string FoodItemAlreadyArchived = "FOOD_ITEM_ALREADY_ARCHIVED";
    public const string EmployeeNotEligible = "EMPLOYEE_NOT_ELIGIBLE";
    public const string OrderingSessionClosed = "ORDERING_SESSION_CLOSED";
    public const string OrderCutoffPassed = "ORDER_CUTOFF_PASSED";
    public const string InvalidSessionStateTransition = "INVALID_SESSION_STATE_TRANSITION";
    public const string InvalidOrderStateTransition = "INVALID_ORDER_STATE_TRANSITION";
    public const string FoodItemUnavailable = "FOOD_ITEM_UNAVAILABLE";
    public const string OrderEmptyItems = "ORDER_EMPTY_ITEMS";
    public const string OrderExceedsMaxLimit = "ORDER_EXCEEDS_MAX_LIMIT";
    public const string MenuPriceChanged = "MENU_PRICE_CHANGED";
    public const string OrderRevisionConflict = "ORDER_REVISION_CONFLICT";
    public const string OrderNotConfirmedForCollection = "ORDER_NOT_CONFIRMED_FOR_COLLECTION";
    public const string OrderHasNoExcess = "ORDER_HAS_NO_EXCESS";
    public const string CollectionWindowNotEnded = "COLLECTION_WINDOW_NOT_ENDED";
    public const string ExcessAlreadyCollected = "EXCESS_ALREADY_COLLECTED";
    public const string PaymentNotFound = "PAYMENT_NOT_FOUND";
    public const string PaymentAlreadyReversed = "PAYMENT_ALREADY_REVERSED";
    public const string PaymentNotCollectionTransaction = "PAYMENT_NOT_COLLECTION_TRANSACTION";
    public const string ReversalReasonRequired = "REVERSAL_REASON_REQUIRED";
    public const string ReversalBlockedAfterCompletion = "REVERSAL_BLOCKED_AFTER_COMPLETION";
    public const string OperationIdConflict = "OPERATION_ID_CONFLICT";
    public const string FinancialLedgerInconsistent = "FINANCIAL_LEDGER_INCONSISTENT";
    public const string SessionExportBlockedPendingApprovals = "SESSION_EXPORT_BLOCKED_PENDING_APPROVALS";
    public const string ExportNoConfirmedOrders = "SESSION_EXPORT_NO_CONFIRMED_ORDERS";
    public const string HistoricalExportUnavailable = "HISTORICAL_EXPORT_UNAVAILABLE";
    public const string ExportSnapshotChanged = "SESSION_EXPORT_DATA_CHANGED";
    public const string PdfGenerationFailed = "PDF_GENERATION_FAILED";
    public const string InvalidCompletionMode = "INVALID_COMPLETION_MODE";
    public const string SessionCompletionBlockedUnpaidExcess = "SESSION_COMPLETION_BLOCKED_UNPAID_EXCESS";
    public const string ImageInvalidFormat = "IMAGE_INVALID_FORMAT";
    public const string ImageTooLarge = "IMAGE_TOO_LARGE";

    // Frontend transport / contract failure codes
    public const string ClientNetworkError = "CLIENT_NETWORK_ERROR";
    public const string ClientRequestTimeout = "CLIENT_REQUEST_TIMEOUT";
    public const string ClientRequestCancelled = "CLIENT_REQUEST_CANCELLED";
    public const string ClientInvalidResponse = "CLIENT_INVALID_RESPONSE";
}
