namespace MasnadFood.Core.Contracts.Common;

/// <summary>
/// Standardized RFC 9457 error response contract returned for all HTTP 4xx/5xx API errors.
/// </summary>
public sealed record ApiProblemDetails(
    string Type,
    string Title,
    int Status,
    string? Detail,
    string? Instance,
    string ErrorCode,
    string TraceId,
    IDictionary<string, string[]>? Errors = null,
    object? Details = null);

public sealed record HealthStatusDto(
    string Status,
    DateTimeOffset CheckedAtUtc);
