using MosnadFood.Web.Services.Errors;

namespace MosnadFood.Web.Services.Api;

/// <summary>
/// Standardized outcome envelope returned by all frontend API calls instead of leaking raw
/// HTTP exceptions into Blazor components.
/// </summary>
public sealed record ApiResult
{
    private ApiResult(bool isSuccess, int? statusCode, ApiError? error)
    {
        IsSuccess = isSuccess;
        StatusCode = statusCode;
        Error = error;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public int? StatusCode { get; }

    public ApiError? Error { get; }

    public static ApiResult Success(int statusCode = 200) => new(true, statusCode, null);

    public static ApiResult Failure(ApiError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(false, error.HttpStatusCode, error);
    }
}

/// <summary>
/// Standardized typed outcome envelope carrying either a strongly-typed backend DTO or a
/// localized <see cref="ApiError"/>.
/// </summary>
public sealed record ApiResult<T>
{
    private ApiResult(bool isSuccess, int? statusCode, T? value, ApiError? error)
    {
        IsSuccess = isSuccess;
        StatusCode = statusCode;
        Value = value;
        Error = error;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public int? StatusCode { get; }

    public T? Value { get; }

    public ApiError? Error { get; }

    public static ApiResult<T> Success(T value, int statusCode = 200) => new(true, statusCode, value, null);

    public static ApiResult<T> Failure(ApiError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(false, error.HttpStatusCode, default, error);
    }
}

/// <summary>
/// Verified binary response payload used for corporate restaurant PDF downloads.
/// </summary>
public sealed record BinaryFileResponse(
    string FileName,
    string ContentType,
    byte[] Content)
{
    public long ContentLength => Content.LongLength;
}
