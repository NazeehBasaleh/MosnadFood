using System.ComponentModel.DataAnnotations;
using MasnadFood.Core.Contracts.Validation;

namespace MasnadFood.Core.Contracts.Common;

/// <summary>
/// Optimistic concurrency command payload carrying a Base64-encoded 8-byte SQL Server rowversion token.
/// </summary>
public sealed record ConcurrencyCommandDto(
    [param: Required(AllowEmptyStrings = false), Base64RowVersion]
    string RowVersion);
