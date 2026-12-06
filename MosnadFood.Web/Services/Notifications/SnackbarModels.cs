using MosnadFood.Web.Services.Errors;

namespace MosnadFood.Web.Services.Notifications;

public enum SnackbarSeverity
{
    Success = 0,
    Error = 1,
    Warning = 2,
    Info = 3
}

public sealed record SnackbarOptions(
    TimeSpan? Duration = null,
    bool Dismissible = true,
    string? ActionText = null,
    Func<Task>? OnActionAsync = null,
    string? DeduplicationKey = null);

public sealed record SnackbarItem(
    Guid Id,
    SnackbarSeverity Severity,
    string Message,
    string? Title,
    DateTimeOffset CreatedAtUtc,
    TimeSpan Duration,
    bool Dismissible,
    string? ActionText,
    Func<Task>? OnActionAsync,
    string DeduplicationKey,
    bool IsClosing = false);

public interface ISnackbarService
{
    IReadOnlyList<SnackbarItem> Items { get; }

    int QueuedCount { get; }

    event Action? Changed;

    Guid Show(SnackbarSeverity severity, string message, string? title = null, SnackbarOptions? options = null);

    Guid ShowSuccess(string message, string? title = null, SnackbarOptions? options = null);

    Guid ShowError(string message, string? title = null, SnackbarOptions? options = null);

    Guid ShowWarning(string message, string? title = null, SnackbarOptions? options = null);

    Guid ShowInfo(string message, string? title = null, SnackbarOptions? options = null);

    Guid ShowError(ApiError error, SnackbarOptions? options = null);

    void BeginDismiss(Guid id);

    void Dismiss(Guid id);

    void Clear();
}
