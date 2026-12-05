using MasnadFood.Core.Common;
using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Entities;

/// <summary>
/// Represents an independent daily lunch ordering session with immutable historical budget,
/// schedule, restaurant, and company-paid delivery fee records.
/// </summary>
public class DailySession : IAuditableEntity
{
    public int Id { get; set; }

    public required DateOnly BusinessDate { get; set; }

    public DailySessionStatus Status { get; set; } = DailySessionStatus.Scheduled;

    public required decimal BasicBudget { get; set; }

    public required decimal AllowedBudgetExcess { get; set; }

    public required TimeOnly OpeningTime { get; set; }

    public required TimeOnly ClosingTime { get; set; }

    public required string RestaurantName { get; set; }

    public decimal? DeliveryFee { get; set; }

    public DateTime? OpenedAtUtc { get; set; }

    public DateTime? ClosedAtUtc { get; set; }

    public DateTime? ExportedAtUtc { get; set; }

    public Guid? ExportedByUserId { get; set; }

    public DateTime? CompletedAtUtc { get; set; }

    public Guid? CompletedByUserId { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public byte[] RowVersion { get; set; } = [];

    public ICollection<DailyParticipant> Participants { get; set; } = new List<DailyParticipant>();

    public ApplicationUser? ExportedByUser { get; set; }

    public ApplicationUser? CompletedByUser { get; set; }
}
