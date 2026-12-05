using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Entities;

/// <summary>
/// Append-only historical record of an administrator's approval or rejection decision
/// for a specific order revision. Never modified or deleted.
/// </summary>
public class OrderApproval
{
    private OrderApproval()
    {
    }

    public OrderApproval(
        int orderId,
        int orderRevision,
        Guid reviewedByUserId,
        ApprovalDecision decision,
        decimal orderTotalSnapshot,
        decimal excessAmountSnapshot,
        DateTime decisionAtUtc,
        string? decisionNote = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(orderId, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(orderRevision, 1);
        if (reviewedByUserId == Guid.Empty)
        {
            throw new ArgumentException("Reviewer user id cannot be empty.", nameof(reviewedByUserId));
        }

        if (!Enum.IsDefined(decision))
        {
            throw new ArgumentOutOfRangeException(nameof(decision), decision, "Invalid approval decision.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(orderTotalSnapshot, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(excessAmountSnapshot, 0m);
        if (excessAmountSnapshot >= orderTotalSnapshot)
        {
            throw new ArgumentOutOfRangeException(
                nameof(excessAmountSnapshot),
                excessAmountSnapshot,
                "Excess amount must be strictly less than order total.");
        }

        OrderId = orderId;
        OrderRevision = orderRevision;
        ReviewedByUserId = reviewedByUserId;
        Decision = decision;
        OrderTotalSnapshot = orderTotalSnapshot;
        ExcessAmountSnapshot = excessAmountSnapshot;
        DecisionAtUtc = decisionAtUtc;
        DecisionNote = string.IsNullOrWhiteSpace(decisionNote) ? null : decisionNote.Trim();
    }

    public int Id { get; private set; }

    public int OrderId { get; private set; }

    public int OrderRevision { get; private set; }

    public Guid ReviewedByUserId { get; private set; }

    public ApprovalDecision Decision { get; private set; }

    public string? DecisionNote { get; private set; }

    public decimal OrderTotalSnapshot { get; private set; }

    public decimal ExcessAmountSnapshot { get; private set; }

    public DateTime DecisionAtUtc { get; private set; }

    public Order Order { get; private set; } = null!;

    public ApplicationUser ReviewedByUser { get; private set; } = null!;
}
