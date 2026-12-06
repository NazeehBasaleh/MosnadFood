using System.ComponentModel.DataAnnotations;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Enums;
using MosnadFood.Web.Components.UI.Core;

namespace MosnadFood.Web.Services.Admin;

public static class AdminOrderFormatting
{
    public static (string LabelAr, BadgeVariant Badge) DescribeDailySessionStatus(DailySessionStatus status) =>
        status switch
        {
            DailySessionStatus.Scheduled => ("مجدولة", BadgeVariant.Neutral),
            DailySessionStatus.Open => ("مفتوحة", BadgeVariant.Open),
            DailySessionStatus.Closed => ("مغلقة", BadgeVariant.Closed),
            DailySessionStatus.Exported => ("تم التصدير", BadgeVariant.Delivering),
            DailySessionStatus.Completed => ("مكتملة", BadgeVariant.Primary),
            _ => ("غير محدد", BadgeVariant.Neutral)
        };

    public static (string LabelAr, BadgeVariant Badge) DescribeApprovalDecision(ApprovalDecision decision) =>
        decision switch
        {
            ApprovalDecision.Approved => ("معتمد", BadgeVariant.Open),
            ApprovalDecision.Rejected => ("مرفوض", BadgeVariant.Closed),
            _ => ("غير محدد", BadgeVariant.Neutral)
        };
}

public sealed class ApprovalDecisionFormModel : IValidatableObject
{
    public int OrderId { get; init; }
    public int OrderRevision { get; init; }
    public string RowVersion { get; init; } = string.Empty;
    public bool IsApprove { get; init; }
    public string EmployeeName { get; init; } = string.Empty;
    public bool IsSelfApproval { get; init; }
    public decimal OrderTotal { get; init; }
    public decimal CompanyShare { get; init; }
    public decimal ProjectedEmployeeShare { get; init; }
    public string? DecisionNote { get; set; }

    public static ApprovalDecisionFormModel FromPending(PendingApprovalOrderDto dto, bool isApprove)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return new ApprovalDecisionFormModel
        {
            OrderId = dto.OrderId,
            OrderRevision = dto.OrderRevision,
            RowVersion = dto.RowVersion,
            IsApprove = isApprove,
            EmployeeName = dto.EmployeeFullNameSnapshot,
            IsSelfApproval = dto.IsSelfApproval,
            OrderTotal = dto.OrderTotal,
            CompanyShare = dto.CompanyShare,
            ProjectedEmployeeShare = dto.ProjectedEmployeeShare
        };
    }

    public OrderApprovalDecisionRequestDto ToRequest() =>
        new(
            OrderRevision: OrderRevision,
            DecisionNote: string.IsNullOrWhiteSpace(DecisionNote) ? null : DecisionNote.Trim(),
            RowVersion: RowVersion);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!string.IsNullOrEmpty(DecisionNote) && DecisionNote.Trim().Length > FieldLengths.DecisionNoteMaxLength)
        {
            yield return new ValidationResult(
                $"الملاحظة يجب أن لا تتجاوز {FieldLengths.DecisionNoteMaxLength} حرفاً.",
                [nameof(DecisionNote)]);
        }
    }
}
