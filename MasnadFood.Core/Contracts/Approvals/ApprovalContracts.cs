using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Contracts.Approvals;

public sealed record PendingApprovalsQueryDto(
    [param: PositiveInt] int? DailySessionId = null,
    DateOnly? BusinessDate = null,
    bool? IsSelfApprovalOnly = null,
    [param: Range(1, int.MaxValue)] int Page = PaginationDefaults.DefaultPage,
    [param: Range(1, PaginationDefaults.MaxPageSize)] int PageSize = PaginationDefaults.DefaultPageSize);

public sealed record PendingApprovalOrderDto(
    int OrderId,
    int DailySessionId,
    DateOnly BusinessDate,
    DailySessionStatus SessionStatus,
    Guid EmployeeUserId,
    string EmployeeFullNameSnapshot,
    int OrderRevision,
    decimal OrderTotal,
    decimal BasicBudget,
    decimal AllowedBudgetExcess,
    decimal CompanyShare,
    decimal ProjectedEmployeeShare,
    bool IsSelfApproval,
    DateTimeOffset SubmittedAtUtc,
    IReadOnlyList<OrderItemDto> Items,
    string RowVersion);

/// <summary>
/// Administrator decision payload for approving or rejecting a pending excess order.
/// Rejection notes remain optional up to 500 characters per AD-02.
/// </summary>
public sealed record OrderApprovalDecisionRequestDto(
    [property: JsonRequired][param: PositiveInt] int OrderRevision,
    [param: StringLength(FieldLengths.DecisionNoteMaxLength)] string? DecisionNote,
    [param: Required(AllowEmptyStrings = false), Base64RowVersion] string RowVersion);

public sealed record ApprovalHistoryQueryDto(
    [param: PositiveInt] int? DailySessionId = null,
    DateOnly? BusinessDate = null,
    [param: DefinedEnum] ApprovalDecision? Decision = null,
    [param: NonEmptyGuid] Guid? ReviewedByUserId = null,
    bool? IsSelfApprovalOnly = null,
    [param: Range(1, int.MaxValue)] int Page = PaginationDefaults.DefaultPage,
    [param: Range(1, PaginationDefaults.MaxPageSize)] int PageSize = PaginationDefaults.DefaultPageSize);

public sealed record OrderApprovalHistoryDto(
    int Id,
    int OrderId,
    int DailySessionId,
    DateOnly BusinessDate,
    int OrderRevision,
    Guid EmployeeUserId,
    string EmployeeFullNameSnapshot,
    Guid ReviewedByUserId,
    string ReviewedByFullName,
    bool IsSelfApproval,
    ApprovalDecision Decision,
    string? DecisionNote,
    decimal OrderTotalSnapshot,
    decimal ExcessAmountSnapshot,
    DateTimeOffset DecisionAtUtc);
