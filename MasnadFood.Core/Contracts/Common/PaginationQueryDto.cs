using System.ComponentModel.DataAnnotations;

namespace MasnadFood.Core.Contracts.Common;

/// <summary>
/// Standard pagination bounds enforced on list query contracts.
/// </summary>
public sealed record PaginationQueryDto(
    [param: Range(1, int.MaxValue)] int Page = PaginationDefaults.DefaultPage,
    [param: Range(1, PaginationDefaults.MaxPageSize)] int PageSize = PaginationDefaults.DefaultPageSize);

public static class PaginationDefaults
{
    public const int DefaultPage = 1;
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
}

public enum SortDirection
{
    Asc = 1,
    Desc = 2
}
