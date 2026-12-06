using System.Collections.ObjectModel;

namespace MosnadFood.Web.Services.Errors;

/// <summary>
/// Normalized frontend error representation derived from backend <c>ApiProblemDetails</c>
/// or transport-level failures, safe for direct rendering in Blazor UI.
/// </summary>
public sealed record ApiError(
    int? HttpStatusCode,
    string ErrorCode,
    ApiErrorCategory Category,
    string UserMessageAr,
    string? TraceId = null,
    IReadOnlyDictionary<string, string[]>? FieldErrors = null,
    bool IsRetryable = false)
{
    public static readonly IReadOnlyDictionary<string, string[]> EmptyFieldErrors =
        new ReadOnlyDictionary<string, string[]>(new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase));

    public IReadOnlyDictionary<string, string[]> SafeFieldErrors => FieldErrors ?? EmptyFieldErrors;

    public bool RequiresReauthentication =>
        Category == ApiErrorCategory.Unauthorized &&
        !string.Equals(ErrorCode, ApiErrorCodeCatalog.AuthInvalidCredentials, StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(ErrorCode, ApiErrorCodeCatalog.AuthInvalidCurrentPassword, StringComparison.OrdinalIgnoreCase);

    public bool RequiresPasswordChange =>
        string.Equals(ErrorCode, ApiErrorCodeCatalog.AuthPasswordChangeRequired, StringComparison.OrdinalIgnoreCase);

    public bool IsConcurrencyConflict =>
        string.Equals(ErrorCode, ApiErrorCodeCatalog.ConcurrencyConflict, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ErrorCode, ApiErrorCodeCatalog.OrderRevisionConflict, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(ErrorCode, ApiErrorCodeCatalog.ExportSnapshotChanged, StringComparison.OrdinalIgnoreCase);

    public bool IsMenuPriceChanged =>
        string.Equals(ErrorCode, ApiErrorCodeCatalog.MenuPriceChanged, StringComparison.OrdinalIgnoreCase);
}
