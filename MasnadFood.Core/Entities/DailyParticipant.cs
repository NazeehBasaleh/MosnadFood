using MasnadFood.Core.Common;

namespace MasnadFood.Core.Entities;

/// <summary>
/// Records historical employee eligibility for a specific daily session,
/// independent of whether the employee placed an order.
/// </summary>
public class DailyParticipant : ICreatableEntity
{
    public int Id { get; set; }

    public int DailySessionId { get; set; }

    public Guid UserId { get; set; }

    public required string EmployeeFullNameSnapshot { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DailySession DailySession { get; set; } = null!;

    public ApplicationUser User { get; set; } = null!;

    public Order? Order { get; set; }
}
