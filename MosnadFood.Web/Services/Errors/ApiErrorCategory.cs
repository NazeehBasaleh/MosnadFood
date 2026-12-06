namespace MosnadFood.Web.Services.Errors;

/// <summary>
/// High-level failure classification used by UI components and error banners.
/// </summary>
public enum ApiErrorCategory
{
    Validation = 1,
    Unauthorized = 2,
    Forbidden = 3,
    NotFound = 4,
    Conflict = 5,
    DomainRule = 6,
    Locked = 7,
    RateLimited = 8,
    ServiceUnavailable = 9,
    NetworkFailure = 10,
    Timeout = 11,
    Cancelled = 12,
    InvalidPayload = 13,
    Unexpected = 14
}
