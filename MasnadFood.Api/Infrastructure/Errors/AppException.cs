namespace MasnadFood.Api.Infrastructure.Errors;

/// <summary>
/// Minimal base exception hierarchy mapping domain/application errors to standardized RFC 9457 responses.
/// </summary>
public abstract class AppException : Exception
{
    protected AppException(
        int statusCode,
        string errorCode,
        string title,
        string message,
        object? details = null,
        IDictionary<string, string[]>? errors = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
        Title = title;
        Details = details;
        Errors = errors;
    }

    public int StatusCode { get; }

    public string ErrorCode { get; }

    public string Title { get; }

    public object? Details { get; }

    public IDictionary<string, string[]>? Errors { get; }
}

public sealed class AppValidationException : AppException
{
    public AppValidationException(
        string message = "One or more validation errors occurred.",
        IDictionary<string, string[]>? errors = null,
        string errorCode = ApiErrorCodes.ValidationError)
        : base(StatusCodes.Status400BadRequest, errorCode, "Validation failed", message, errors: errors)
    {
    }
}

public sealed class ResourceNotFoundException : AppException
{
    public ResourceNotFoundException(
        string message = "The requested resource was not found.",
        string errorCode = ApiErrorCodes.ResourceNotFound,
        object? details = null)
        : base(StatusCodes.Status404NotFound, errorCode, "Resource not found", message, details)
    {
    }
}

public sealed class ConflictException : AppException
{
    public ConflictException(
        string errorCode,
        string message,
        string title = "Operation conflict",
        object? details = null)
        : base(StatusCodes.Status409Conflict, errorCode, title, message, details)
    {
    }
}

public sealed class BusinessRuleException : AppException
{
    public BusinessRuleException(
        string errorCode,
        string message,
        int statusCode = StatusCodes.Status422UnprocessableEntity,
        string title = "Business rule violation",
        object? details = null)
        : base(statusCode, errorCode, title, message, details)
    {
    }
}

public sealed class ForbiddenOperationException : AppException
{
    public ForbiddenOperationException(
        string errorCode = ApiErrorCodes.AuthForbiddenRole,
        string message = "You do not have permission to perform this operation.",
        object? details = null)
        : base(StatusCodes.Status403Forbidden, errorCode, "Forbidden", message, details)
    {
    }
}

public sealed class UnauthorizedOperationException : AppException
{
    public UnauthorizedOperationException(
        string errorCode = ApiErrorCodes.AuthUnauthorized,
        string message = "Authentication failed.",
        string title = "Unauthorized",
        object? details = null)
        : base(StatusCodes.Status401Unauthorized, errorCode, title, message, details)
    {
    }
}

public sealed class LockedOutException : AppException
{
    public LockedOutException(
        string message = "Account is temporarily locked due to repeated failed login attempts. Please try again later.",
        object? details = null)
        : base(StatusCodes.Status423Locked, ApiErrorCodes.AuthLockedOut, "Account locked", message, details)
    {
    }
}

public sealed class ServiceUnavailableException : AppException
{
    public ServiceUnavailableException(
        string message = "A required dependency is currently unavailable.",
        string errorCode = ApiErrorCodes.ServiceUnavailable)
        : base(StatusCodes.Status503ServiceUnavailable, errorCode, "Service unavailable", message)
    {
    }
}
